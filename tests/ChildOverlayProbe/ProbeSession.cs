using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

internal sealed class ProbeSession(string directoryPath, string role, bool automatic)
{
    private readonly object logLock = new();
    public string DirectoryPath { get; } = directoryPath;
    public string Role { get; } = role;
    public bool Automatic { get; } = automatic;
    public bool ControlOnly { get; init; }

    public void Log(string eventName, string detail = "")
    {
        lock (logLock)
        {
            string line = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\t" + eventName
                + "\t" + detail.Replace('\t', ' ').ReplaceLineEndings(" ") + Environment.NewLine;
            File.AppendAllText(Path.Combine(DirectoryPath, Role + ".tsv"), line);
        }
    }

    public void WriteHandle(string name, nint handle)
    {
        string path = Path.Combine(DirectoryPath, name + ".hwnd");
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, handle.ToInt64().ToString(CultureInfo.InvariantCulture));
        File.Move(tmp, path, overwrite: true);
    }

    public bool TryReadHandle(string name, out nint handle)
    {
        handle = 0;
        string path = Path.Combine(DirectoryPath, name + ".hwnd");
        if (!File.Exists(path)) return false;
        if (!long.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture, out long value)) return false;
        handle = (nint)value;
        return handle != 0;
    }

    public void WriteTimeline()
    {
        var records = new List<string>();
        foreach (string source in new[] { "launcher", "peer", "game", "child" })
        {
            string path = Path.Combine(DirectoryPath, source + ".tsv");
            if (!File.Exists(path)) continue;
            foreach (string entry in File.ReadLines(path))
            {
                int column = entry.IndexOf('\t');
                if (column > 0) records.Add(entry.Insert(column, "\t" + source));
            }
        }
        records.Sort(StringComparer.Ordinal);
        File.WriteAllLines(Path.Combine(DirectoryPath, "timeline.tsv"),
            new[] { "UTC\tProcess\tEvent\tDetail" }.Concat(records));
        ProbeReport.Write(DirectoryPath, records);
    }

    public Process StartWorker(string name)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (string arg in new[] { "--worker", name, DirectoryPath, Automatic ? "auto" : "manual" })
            info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start " + name);
    }

    private Process? chat;

    public void StartChild(nint parent)
    {
        if (chat != null) return;
        if (!TryReadHandle("game", out nint game) || game != parent)
            throw new InvalidOperationException("The child can only attach to this probe's game.");
        File.WriteAllText(Path.Combine(DirectoryPath, "game.pid"), Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        chat = StartWorker("child");
    }

    public nint ReadGameParent()
    {
        if (!TryReadHandle("game", out nint game)) throw new InvalidOperationException("Missing game window.");
        GetWindowThreadProcessId(game, out uint pid);
        int expected = int.Parse(File.ReadAllText(Path.Combine(DirectoryPath, "game.pid")), CultureInfo.InvariantCulture);
        if (pid != expected) throw new InvalidOperationException("Game window identity changed.");
        using var process = Process.GetProcessById(expected);
        if (!string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The target is not the synthetic game.");
        return game;
    }

    public void StopChild()
    {
        if (chat == null) return;
        StopWorker(chat);
        chat.Dispose();
        chat = null;
    }

    public static void StopWorker(Process worker)
    {
        if (worker.HasExited) return;
        worker.CloseMainWindow();
        if (worker.WaitForExit(1200)) return;
        try { worker.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (worker.HasExited) { }
        worker.WaitForExit(2000);
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
