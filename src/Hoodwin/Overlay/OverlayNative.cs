using System.Runtime.InteropServices;

internal sealed record HotkeySpec(int Modifiers, int Key)
{
    internal const int Alt = 1;
    const int Control = 2, Shift = 4, Windows = 8;
    const int AllModifiers = Alt | Control | Shift | Windows;
    internal const int LegacyFunctionKeyModifiers = Control | Alt;
    internal const Keys LastFunctionKey = Keys.F24;

    public bool Valid => Modifiers is > 0 and <= AllModifiers &&
        (Key is >= (int)Keys.A and <= (int)Keys.Z || Key is >= (int)Keys.D0 and <= (int)Keys.D9 || Key is >= (int)Keys.F1 and <= (int)LastFunctionKey);
    internal static string ModifierPrefix(int modifiers) => ((modifiers & Control) != 0 ? "Ctrl+" : "") + ((modifiers & Alt) != 0 ? "Alt+" : "") +
        ((modifiers & Shift) != 0 ? "Shift+" : "") + ((modifiers & Windows) != 0 ? "Win+" : "");
    public override string ToString() => ModifierPrefix(Modifiers) + (Keys)Key;
    internal string DisplayName => ModifierPrefix(Modifiers) + (Key is >= (int)Keys.D0 and <= (int)Keys.D9 ? ((char)Key).ToString() : ((Keys)Key).ToString());
    public static HotkeySpec Parse(string value)
    {
        int modifiers = 0, key = 0;
        foreach (var part in value.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
            switch (part.ToLowerInvariant()) {
                case "ctrl": modifiers |= Control; break;
                case "alt": modifiers |= Alt; break;
                case "shift": modifiers |= Shift; break;
                case "win": modifiers |= Windows; break;
                default:
                    if (key != 0 || !Enum.TryParse<Keys>(part, true, out var parsed)) throw new ArgumentException(UiLanguage.Format("HotkeyInvalid", value));
                    key = (int)parsed; break;
            }
        }
        var result = new HotkeySpec(modifiers, key);
        if (!result.Valid) throw UiMessage.Resource("KeyModifiers").AsException(text => new ArgumentException(text));
        return result;
    }
}

internal sealed class OverlayHotkeys : NativeWindow, IDisposable
{
    internal const int AttachId = 1, ChatId = 2, ScreenshotId = 3, RegionId = 4;
    static readonly IntPtr MessageOnlyWindow = new(-3);
    sealed record Bindings(HotkeySpec Attach, HotkeySpec Chat, HotkeySpec? Screenshot, HotkeySpec? Region);
    Bindings? desired, registered;
    bool recording;

    public event Action<int, IntPtr>? Pressed;
    public OverlayHotkeys() => CreateHandle(new CreateParams { Parent = MessageOnlyWindow });
    public string? Configure(bool enabled, HotkeySpec attach, HotkeySpec chat, HotkeySpec? screenshot = null, HotkeySpec? region = null)
    {
        desired = enabled ? new(attach, chat, screenshot, region) : null;
        return recording ? null : Register(desired);
    }

    internal void BeginRecording()
    {
        recording = true;
        Register(null);
    }

    // Reserve the entire proposed set until the settings write and its change notification finish.
    internal string? Reserve(HoodwinSettings next) =>
        Register(new(next.AttachHotkey, next.ChatHotkey, next.ScreenshotHotkey, next.RegionHotkey));

    internal string? EndRecording()
    {
        recording = false;
        return Register(desired);
    }

    string? Register(Bindings? next)
    {
        if (next == registered) return null;
        const uint noRepeat = 0x4000;
        UnregisterAll();
        registered = null;
        if (next == null) return null;
        (int Id, string Name, HotkeySpec? Binding)[] bindings =
            [(AttachId, "HotkeyAttach", next.Attach), (ChatId, "HotkeyChat", next.Chat),
             (ScreenshotId, "HotkeyScreenshot", next.Screenshot), (RegionId, "HotkeyRegion", next.Region)];
        foreach (var (id, name, binding) in bindings)
        {
            if (binding is null || Native.RegisterHotKey(Handle, id, (uint)binding.Modifiers | noRepeat, (uint)binding.Key)) continue;
            var error = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            UnregisterAll();
            return UiLanguage.Format("RegisterKey", UiLanguage.Get(name), binding.DisplayName, error.Message);
        }
        registered = next;
        return null;
    }
    protected override void WndProc(ref Message m)
    {
        const int wmHotkey = 0x0312;
        if (m.Msg == wmHotkey && !recording) Pressed?.Invoke(m.WParam.ToInt32(), Native.GetForegroundWindow());
        base.WndProc(ref m);
    }
    void UnregisterAll()
    {
        Native.UnregisterHotKey(Handle, AttachId);
        Native.UnregisterHotKey(Handle, ChatId);
        Native.UnregisterHotKey(Handle, ScreenshotId);
        Native.UnregisterHotKey(Handle, RegionId);
    }

    public void Dispose()
    {
        UnregisterAll();
        DestroyHandle();
    }
}

internal sealed record AttachedWindow(IntPtr Handle, GameProcess Process)
{
    public bool Valid(IGameProcesses processes) => Native.IsWindow(Handle) &&
        Native.ProcessId(Handle) == Process.Pid && processes.Find(Process.Pid)?.Key == Process.Key;
    public static AttachedWindow Capture(IntPtr window, IGameProcesses processes)
    {
        if (window == IntPtr.Zero || !Native.IsWindowVisible(window) || window == Native.GetShellWindow() || window == Native.GetDesktopWindow())
            throw UiMessage.Resource("FocusTarget").AsException(text => new InvalidOperationException(text));
        var pid = Native.ProcessId(window);
        if (pid == Environment.ProcessId) throw UiMessage.Resource("FocusGame").AsException(text => new InvalidOperationException(text));
        var process = processes.Find(pid) ?? throw UiMessage.Resource("ProcessUnknown").AsException(text => new InvalidOperationException(text));
        return new(window, process);
    }
}

internal static class Native
{
    internal const int ExtendedStyleIndex = -20;
    internal const int NoActivateStyle = 0x08000000, TransparentStyle = 0x20;
    internal const uint NoActivate = 0x10, NoZOrder = 0x04, NoMove = 0x02, NoSize = 0x01;
    internal const int MouseActivate = 0x21, MouseNoActivate = 3;
    internal static readonly IntPtr Topmost = new(-1);
    internal const int DipsPerInch = 96;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    public static int ProcessId(IntPtr window) { GetWindowThreadProcessId(window, out var pid); return (int)pid; }
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out uint value, int bytes);
    internal static bool IsCloaked(IntPtr window)
    {
        const int cloakedAttribute = 14;
        return DwmGetWindowAttribute(window, cloakedAttribute, out uint cloaked, sizeof(uint)) >= 0 && cloaked != 0;
    }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);
    public static Rectangle? WindowBounds(IntPtr window) => GetWindowRect(window, out var rect)
        ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) : null;
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out RECT rect);
    public static bool HasClientArea(IntPtr window) => GetClientRect(window, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top;
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Point point);
    public static Rectangle? ClientBounds(IntPtr window)
    {
        return GetClientRect(window, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top
            ? ClientRectangleOnScreen(window, rect) : null;
    }
    internal static Rectangle? ClientRectangleOnScreen(IntPtr window, RECT rect)
    {
        var origin = new Point(rect.Left, rect.Top);
        return ClientToScreen(window, ref origin)
            ? new Rectangle(origin, new Size(rect.Right - rect.Left, rect.Bottom - rect.Top)) : null;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);

    internal static void ClipUntilPresented(IntPtr window, UiMessage description)
    {
        var empty = CreateRectRgn(0, 0, 0, 0);
        // Windows takes ownership of the region only when SetWindowRgn succeeds.
        if (empty != IntPtr.Zero && SetWindowRgn(window, empty, false) != 0) return;
        if (empty != IntPtr.Zero) DeleteObject(empty);
        throw UiMessage.Resource("DisplayWindowError", description).AsException(text => new InvalidOperationException(text));
    }

    internal static void RemovePresentationClip(IntPtr window, bool redraw) => SetWindowRgn(window, IntPtr.Zero, redraw);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr window, int index, int value);
    public static void ExcludeFromTaskSwitcher(IntPtr window)
    {
        // Hide the overlay from Alt+Tab without disabling activation or keyboard input.
        const int toolWindow = 0x80, appWindow = 0x40000;
        SetWindowLong(window, ExtendedStyleIndex, (GetWindowLong(window, ExtendedStyleIndex) | toolWindow) & ~appWindow);
    }
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    public static bool HotkeyModifiersDown()
    {
        const int keyDownMask = 0x8000;
        return new[] { (int)Keys.ShiftKey, (int)Keys.ControlKey, (int)Keys.Menu, (int)Keys.LWin, (int)Keys.RWin }
            .Any(key => (GetAsyncKeyState(key) & keyDownMask) != 0);
    }
    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION data; }
    [StructLayout(LayoutKind.Explicit)] struct INPUTUNION {
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public MOUSEINPUT mouse;
    }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort key, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int x, y; public uint mouseData, flags, time; public UIntPtr extra; }
    public static bool SendEscape(IntPtr target)
    {
        const uint keyboardInput = 1;
        const uint keyUp = 2;
        const uint keyPressEventCount = 2;
        if (GetForegroundWindow() != target) return false;
        return SendInput(keyPressEventCount, [new() { type = keyboardInput, data = new() { keyboard = new() { key = (ushort)Keys.Escape } } },
            new() { type = keyboardInput, data = new() { keyboard = new() { key = (ushort)Keys.Escape, flags = keyUp } } }], Marshal.SizeOf<INPUT>()) == keyPressEventCount;
    }
}
