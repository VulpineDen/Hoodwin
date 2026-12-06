using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;

internal sealed class ProbeObserver
{
    private readonly ProbeSession session;
    private readonly nint game, peer, child;
    private readonly uint childThread;
    private readonly Process gameProcess;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private string? lastForeground, lastFocus, lastSurface;
    private int? lastSequence;
    private bool mouseWasDown;
    private long nextSample;
    private long nextConfirmation;

    private ProbeObserver(ProbeSession session, Process gameProcess)
    {
        this.session = session;
        this.gameProcess = gameProcess;
        session.TryReadHandle("game", out game);
        session.TryReadHandle("peer", out peer);
        session.TryReadHandle("child", out child);
        childThread = GetWindowThreadProcessId(child, out _);
    }

    internal static void Run(ProbeSession session, Process game, Process peer)
    {
        var observer = new ProbeObserver(session, game);
        if (session.Automatic) observer.Automatic(peer);
        else while (!game.HasExited) { observer.Observe(); Thread.Sleep(25); }
    }

    private void Observe()
    {
        LogChange("foreground", Role(GetForegroundWindow()), ref lastForeground);
        LogChange("focus", Role(ChatQueueFocus()), ref lastFocus);
        bool down = (GetAsyncKeyState(1) & 0x8000) != 0;
        if (!session.Automatic && down && !mouseWasDown && GetCursorPos(out var cursor) &&
            Local(child, 14, 173, out var first) && Local(child, 466, 225, out var last) &&
            cursor.X >= first.X && cursor.X < last.X && cursor.Y >= first.Y && cursor.Y < last.Y)
            session.Log("editor-click-attempt", "sampled; hit=" + Role(WindowFromPoint(cursor)));
        mouseWasDown = down;
        if (clock.ElapsedMilliseconds < nextSample) return;
        nextSample = clock.ElapsedMilliseconds + 120;
        SampleMarker();
    }

    private void SampleMarker()
    {
        const int cells = 2 + 2 * ChildChat.MarkerBitCount;
        var centers = new Point[cells];
        for (int i = 0; i < cells; i++)
        {
            if (!Local(child, ChildChat.MarkerFirstCenterX + i * ChildChat.MarkerStep, ChildChat.MarkerCenterY, out centers[i]))
            {
                Surface("unavailable"); return;
            }
            if (WindowFromPoint(centers[i]) != child) { Surface("covered-or-ghost"); return; }
        }

        // Read only the probe's marker row. No images, text or pixels from the surrounding desktop are saved.
        // Copy the row in a single action so partially updated bits cannot become a plausible sequence.
        using var bitmap = new Bitmap(centers[^1].X - centers[0].X + 1, 1);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(centers[0], Point.Empty, bitmap.Size, CopyPixelOperation.SourceCopy);
        }
        catch (System.ComponentModel.Win32Exception) { Surface("unavailable"); return; }
        Color Cell(int i) => bitmap.GetPixel(centers[i].X - centers[0].X, 0);
        Color magenta = Cell(0), cyan = Cell(1);
        if (magenta.R < 190 || magenta.B < 190 || magenta.G > 60 || cyan.R > 60 || cyan.G < 190 || cyan.B < 190)
        {
            Surface("marker-unreadable"); return;
        }
        int sequence = 0;
        for (int bit = 0; bit < ChildChat.MarkerBitCount; bit++)
        {
            int value = BlackOrWhite(Cell(2 + bit)), inverse = BlackOrWhite(Cell(2 + ChildChat.MarkerBitCount + bit));
            if (value < 0 || inverse != 1 - value) { Surface("marker-unreadable"); return; }
            sequence |= value << bit;
        }
        Surface("visible");
        if (lastSequence != sequence) session.Log("visible-seq", sequence.ToString(CultureInfo.InvariantCulture));
        if (clock.ElapsedMilliseconds >= nextConfirmation)
        {
            session.Log("visible-sample", sequence.ToString(CultureInfo.InvariantCulture));
            nextConfirmation = clock.ElapsedMilliseconds + 500;
        }
        lastSequence = sequence;
    }

    private static int BlackOrWhite(Color color)
    {
        if (color.R < 55 && color.G < 55 && color.B < 55) return 0;
        if (color.R > 200 && color.G > 200 && color.B > 200) return 1;
        return -1;
    }

    private void Surface(string state)
    {
        if (state != "visible") lastSequence = null;
        LogChange("surface", state, ref lastSurface);
    }

    private void LogChange(string name, string value, ref string? previous)
    {
        if (previous != value) session.Log(name, value);
        previous = value;
    }

    private string Role(nint window)
    {
        if (window == 0) return "none";
        if (window == child || IsChild(child, window)) return "child";
        if (window == game || IsChild(game, window)) return "game";
        if (window == peer || IsChild(peer, window)) return "peer";
        return "other";
    }

    private nint ChatQueueFocus()
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return childThread != 0 && GetGUIThreadInfo(childThread, ref info) ? info.Focus : 0;
    }

    private void Automatic(Process peerProcess)
    {
        Wait(1200);
        if (!OwnForeground()) BringFixtureForward(game, 550, 265);
        string destination = peerProcess.HasExited ? "inconclusive: companion closed" : TestAltTab();
        session.Log("alt-tab-outcome", destination);
        if (GetForegroundWindow() == peer) ClickEditor("return to fixture");
        Wait(400);

        // Only this synthetic game handles the posted command. It also recovers on its own.
        bool posted = !gameProcess.HasExited && PostMessage(game, GameHost.FreezeMessage, 0, 0);
        session.Log("auto-freeze", posted ? "posted" : "post failed");
        bool started = posted && Wait(2300, () => HasEvent("game", "freeze.start"));
        if (started)
        {
            Wait(2100);
            if (session.ControlOnly) session.Log("auto-click-outcome", "withheld for no-click control");
            else
            {
                bool clicked = GetForegroundWindow() == game && ClickEditor("during freeze");
                session.Log("auto-click-outcome", clicked ? "sent" : "inconclusive: live owned editor not safely reachable");
            }
            Wait((int)GameHost.FreezeDuration.TotalMilliseconds + 500, () => HasEvent("game", "freeze.end"));
            Wait(1100);
        }
        else session.Log("auto-click-outcome", "inconclusive: freeze not observed");
        session.Log("auto-done");
    }

    private void BringFixtureForward(nint fixture, int clickX, int clickY)
    {
        // Establish the starting task on desktops which open both fixture windows in the background.
        // Restore ordinary Z order before the first measured interaction.
        const uint keepGeometry = 0x0001 | 0x0002 | 0x0010;
        if (!SetWindowPos(fixture, (nint)(-1), 0, 0, 0, 0, keepGeometry)) return;
        try
        {
            if (SetForegroundWindow(fixture) && Wait(400, () => GetForegroundWindow() == fixture)) return;
            if (ClickClient(fixture, clickX, clickY, bootstrap: true)) Wait(800, () => GetForegroundWindow() == fixture);
        }
        finally
        {
            SetWindowPos(fixture, (nint)(-2), 0, 0, 0, 0, keepGeometry);
            session.Log("foreground-setup", Role(GetForegroundWindow()));
        }
    }

    private string TestAltTab()
    {
        if (!OwnForeground()) return "inconclusive: foreground outside probe";
        if (GetForegroundWindow() != peer)
        {
            // Click a visible part of the test companion to establish the immediately preceding task.
            if (!ClickClient(peer, 24, 30) && !ClickClient(peer, 310, 120)) BringFixtureForward(peer, 24, 30);
            if (!Wait(1200, () => GetForegroundWindow() == peer)) return "inconclusive: companion not active";
        }
        if (!ClickEditor("before Alt+Tab") || !Wait(1300, () => GetForegroundWindow() == game && ChatQueueFocus() == child))
            return "inconclusive: game/editor did not acquire focus";
        if (!HasEvent("child", "editor-focus")) return "inconclusive: WPF editor focus not confirmed";
        if (!CanSendKeys()) return "inconclusive: focus or modifiers changed";

        // Type only into the verified test editor. No user text or key values are recorded.
        if (!Send([Key(0, 4, 'x'), Key(0, 6, 'x')]) || !Wait(800, () => HasEvent("child", "draft-length")))
            return "inconclusive: test draft did not reach editor";
        if (!CanSendKeys()) return "inconclusive: focus or modifiers changed before Alt+Tab";
        session.Log("alt-tab-sent");
        Input[] keys = [Key(0x12, 0), Key(0x09, 0), Key(0x09, 2), Key(0x12, 2)];
        uint count = SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>());
        if (count != keys.Length)
        {
            if (count > 0) Send([Key(0x09, 2), Key(0x12, 2)]);
            return "inconclusive: desktop did not accept Alt+Tab";
        }
        if (Wait(1400, () => GetForegroundWindow() == peer)) return "peer";
        return "inconclusive: observed " + Role(GetForegroundWindow());
    }

    private bool CanSendKeys() => GetForegroundWindow() == game && ChatQueueFocus() == child && ModifiersUp();
    private bool OwnForeground() => Role(GetForegroundWindow()) is "game" or "peer" or "child";
    private static bool ModifiersUp() => new[] { 1, 2, 0x10, 0x11, 0x12, 0x5B, 0x5C }.All(key => (GetAsyncKeyState(key) & 0x8000) == 0);

    private bool ClickEditor(string purpose)
    {
        if (!ClickClient(child, ChildChat.EditorTestX, ChildChat.EditorTestY)) return false;
        session.Log("editor-click-attempt", "injected; " + purpose);
        return true;
    }

    private bool ClickClient(nint target, int x, int y, bool bootstrap = false)
    {
        if ((!bootstrap && !OwnForeground()) || !ModifiersUp() || !Local(target, x, y, out var point)) return false;
        bool Hit() => Role(WindowFromPoint(point)) == Role(target);
        if (!Hit() || !SetCursorPos(point.X, point.Y)) return false;
        if (!GetCursorPos(out var cursor) || cursor != point || !Hit() || (!bootstrap && !OwnForeground()) || !ModifiersUp()) return false;
        return Send([Mouse(2), Mouse(4)]);
    }

    private bool Wait(int durationMs, Func<bool>? condition = null)
    {
        long stop = clock.ElapsedMilliseconds + durationMs;
        do
        {
            if (gameProcess.HasExited) return false;
            Observe();
            if (condition?.Invoke() == true) return true;
            Thread.Sleep(25);
        } while (clock.ElapsedMilliseconds < stop);
        return condition?.Invoke() == true;
    }

    private bool HasEvent(string role, string name)
    {
        string path = Path.Combine(session.DirectoryPath, role + ".tsv");
        if (!File.Exists(path)) return false;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } line)
            if (line.Split('\t') is [_, var evt, ..] && evt == name) return true;
        return false;
    }

    private static bool Local(nint hwnd, int x, int y, out Point point)
    {
        uint dpi = GetDpiForWindow(hwnd);
        point = new Point((int)Math.Round(x * dpi / 96.0), (int)Math.Round(y * dpi / 96.0));
        return dpi != 0 && ClientToScreen(hwnd, ref point);
    }

    private static Input Key(ushort vk, uint flags, ushort scan = 0) =>
        new() { Type = 1, Data = new() { Keyboard = new() { Virtual = vk, Scan = scan, Flags = flags } } };
    private static Input Mouse(uint flags) => new() { Data = new() { Mouse = new() { Flags = flags } } };
    private static bool Send(Input[] input) => SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) == input.Length;

    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput
    {
        public ushort Virtual, Scan; public uint Flags, Time; public nuint Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    {
        public int X, Y; public uint Data, Flags, Time; public nuint Extra;
    }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, int message, nint wparam, nint lparam);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] input, int size);
}
