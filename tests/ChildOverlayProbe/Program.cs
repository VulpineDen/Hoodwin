using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ProbeSession? session = null;
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            if (args.Length == 0 || args.SequenceEqual(["--auto"]) || args.SequenceEqual(["--control"]))
            {
                string run = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff'Z'", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N")[..8];
                string directory = Path.Combine(AppContext.BaseDirectory, "runs", run);
                Directory.CreateDirectory(directory);
                session = new(directory, "launcher", args.Length != 0) { ControlOnly = args.SequenceEqual(["--control"]) };
                session.Log("session", session.ControlOnly ? "automatic no-click control" : session.Automatic ? "automatic" : "manual");
                RunExperiment(session);
                return 0;
            }

            if (args.Length != 4 || args[0] != "--worker" ||
                args[1] is not ("game" or "peer" or "child") || args[3] is not ("manual" or "auto"))
                throw new ArgumentException("Start ChildOverlayProbe.exe on its own or with --auto.");
            session = new(Path.GetFullPath(args[2]), args[1], args[3] == "auto");
            session.Log("started", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            switch (session.Role)
            {
                case "peer": Peer.Run(session); break;
                case "game": GameHost.Run(session); break;
                case "child": ChildChat.Run(session, session.ReadGameParent()); break;
            }
            session.Log("stopped");
            return 0;
        }
        catch (Exception ex)
        {
            session?.Log("error", ex.ToString());
            if (session?.Automatic != true && (session == null || session.Role == "launcher"))
                MessageBox.Show(ex.Message, "Child overlay probe", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void RunExperiment(ProbeSession session)
    {
        using var peer = session.StartWorker("peer");
        Process? game = null;
        try
        {
            WaitForWindow(session, "peer", peer);
            game = session.StartWorker("game");
            WaitForWindow(session, "game", game);
            WaitForWindow(session, "child", game);
            CheckWindowRelationship(session, game);
            ProbeObserver.Run(session, game, peer);
        }
        finally
        {
            // These are the processes launched for this run, including the game's child helper.
            if (game != null)
            {
                ProbeSession.StopWorker(game);
                game.Dispose();
            }
            ProbeSession.StopWorker(peer);
            session.Log("finished");
            session.WriteTimeline();
        }
    }

    private static void CheckWindowRelationship(ProbeSession session, Process game)
    {
        session.TryReadHandle("game", out nint parent);
        session.TryReadHandle("child", out nint child);
        GetWindowThreadProcessId(child, out uint childPid);
        GetWindowThreadProcessId(parent, out uint gamePid);
        const int windowStyle = -16, childStyle = 0x40000000;
        bool directChild = GetParent(child) == parent && (GetWindowLong(child, windowStyle) & childStyle) != 0;
        bool sameDpiContext = AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(child), GetWindowDpiAwarenessContext(parent));
        session.Log("window.relationship", $"gamePid={gamePid} childPid={childPid} directChild={directChild} sameDpiContext={sameDpiContext}");
        if (!directChild || !sameDpiContext || childPid == 0 || childPid == gamePid || gamePid != game.Id)
            throw new InvalidOperationException("The experiment did not establish the required cross-process child window.");
    }

    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetWindowDpiAwarenessContext(nint window);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(nint first, nint second);

    private static void WaitForWindow(ProbeSession session, string role, Process worker)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10) && !worker.HasExited)
        {
            if (session.TryReadHandle(role, out _)) return;
            Thread.Sleep(40);
        }
        throw new InvalidOperationException($"The {role} window did not open. See {session.DirectoryPath}.");
    }
}
