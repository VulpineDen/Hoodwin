using System.Runtime.InteropServices;

// Own the shell icon so balloons can use Hoodwin's large HICON independently of the small tray icon.
internal sealed class HoodwinTray : NativeWindow, IDisposable
{
    const uint AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2, SetIconVersion = 4;
    const uint WithMessage = 1, WithIcon = 2, WithTip = 4, WithInfo = 0x10, ShowStandardTip = 0x80;
    const uint UserIcon = 4, WarningIcon = 2, LargeIcon = 0x20, RespectQuietTime = 0x80;
    const int CallbackMessage = 0x8001, ContextMenu = 0x007B, LeftDoubleClick = 0x0203, RightButtonUp = 0x0205;
    const int KeyboardSelect = 0x0401, BalloonClicked = 0x0405;
    const uint IconId = 1, ShellIconVersion = 4;
    const int TipCapacity = 128, TextCapacity = 256, TitleCapacity = 64;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TipCapacity)] public string? Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextCapacity)] public string? Text;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TitleCapacity)] public string? Title;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    readonly Icon small = new(HoodwinForm.ApplicationIcon, SystemInformation.SmallIconSize);
    readonly Icon large = new(HoodwinForm.ApplicationIcon, SystemInformation.IconSize);
    readonly int taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    readonly int maintenanceExit = RegisterWindowMessageW("Hoodwin.RequestMaintenanceExit");
    readonly ContextMenuStrip menu;
    readonly Action openLauncher;
    string tip = UiLanguage.Get("TrayStarting");
    bool registered, versionFour, disposed;

    internal event Action? MaintenanceExitRequested;

    internal HoodwinTray(ContextMenuStrip menu, Action openLauncher)
    {
        this.menu = menu;
        this.openLauncher = openLauncher;
        // The installer addresses this hidden window even when every application window is in the tray.
        CreateHandle(new CreateParams { Caption = HoodwinProfile.SessionMutexName + "|" + Environment.ProcessPath });
        Register();
    }

    IconData Data(uint flags) => new() { Size = (uint)Marshal.SizeOf<IconData>(), Window = Handle, Id = IconId, Flags = flags };

    void Register()
    {
        var data = Data(WithMessage | WithIcon | WithTip | ShowStandardTip);
        data.Callback = CallbackMessage;
        data.Icon = small.Handle;
        data.Tip = tip;
        // Explorer can broadcast TaskbarCreated when the display changes as well as after a restart.
        registered = Shell_NotifyIconW(AddIcon, ref data) || Shell_NotifyIconW(ModifyIcon, ref data);
        if (!registered) return;
        data = Data(0);
        data.TimeoutOrVersion = ShellIconVersion;
        versionFour = Shell_NotifyIconW(SetIconVersion, ref data);
    }

    internal void UpdateTip(string value)
    {
        if (disposed || registered && tip == value) return;
        tip = Fit(value, TipCapacity);
        if (!registered) { Register(); return; }
        var data = Data(WithTip | ShowStandardTip);
        data.Tip = tip;
        if (!Shell_NotifyIconW(ModifyIcon, ref data)) Register();
    }

    internal bool Notify(string title, string message, bool warning = false)
    {
        if (disposed) return false;
        if (!registered) Register();
        if (!registered) return false;
        var data = Data(WithInfo);
        data.Title = Fit(title, TitleCapacity);
        data.Text = Fit(message, TextCapacity);
        data.InfoFlags = RespectQuietTime | (warning ? WarningIcon : UserIcon | LargeIcon);
        if (!warning) data.BalloonIcon = large.Handle;
        if (Shell_NotifyIconW(ModifyIcon, ref data)) return true;
        Register();
        return registered && Shell_NotifyIconW(ModifyIcon, ref data);
    }

    static string Fit(string value, int capacity)
    {
        if (value.Length < capacity) return value;
        int length = capacity - 1; // The shell's fixed-size buffers include the terminating null.
        return value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];
    }

    protected override void WndProc(ref Message message)
    {
        if (!disposed && maintenanceExit != 0 && message.Msg == maintenanceExit) { MaintenanceExitRequested?.Invoke(); return; }
        if (!disposed && taskbarCreated != 0 && message.Msg == taskbarCreated) { Register(); return; }
        if (!disposed && message.Msg == CallbackMessage)
        {
            int action = unchecked((ushort)(long)message.LParam);
            if (action is LeftDoubleClick or KeyboardSelect or BalloonClicked) openLauncher();
            else if (action == ContextMenu || !versionFour && action == RightButtonUp)
            {
                var location = versionFour ? PointFromMessage(message.WParam) : Cursor.Position;
                if (location == new Point(-1, -1)) location = Cursor.Position;
                Native.SetForegroundWindow(Handle);
                menu.Show(location);
            }
            return;
        }
        base.WndProc(ref message);
    }

    static Point PointFromMessage(nint value) => new(unchecked((short)(long)value), unchecked((short)((long)value >> 16)));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var data = Data(0);
        if (registered) Shell_NotifyIconW(DeleteIcon, ref data);
        DestroyHandle();
        menu.Dispose();
        small.Dispose();
        large.Dispose();
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern bool Shell_NotifyIconW(uint command, ref IconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int RegisterWindowMessageW(string message);
}
