using System.Runtime.InteropServices;
using System.Windows.Documents;
using System.Windows.Input;

internal class HoodwinForm : Form
{
    internal static Icon ApplicationIcon { get; } = new(typeof(HoodwinForm), "Hoodwin.Assets.Hoodwin.ico");
    protected const int DesignDpi = 96;
    protected static readonly Color LauncherBackground = Color.FromArgb(0x21, 0x23, 0x29);

    public HoodwinForm() => Icon = ApplicationIcon;

    internal void Localize(Action update)
    {
        update();
        UiLanguage.Current.Changed += update;
        Disposed += (_, _) => UiLanguage.Current.Changed -= update;
    }

    protected void PositionOver(Form? owner, Size preferredSizeDip, Size minimumSizeDip)
    {
        var work = Screen.FromControl(owner ?? this).WorkingArea;
        var dpi = owner?.DeviceDpi ?? DeviceDpi;
        Size Fit(Size dip) => new(Math.Min(work.Width, (int)Math.Round((double)dip.Width * dpi / DesignDpi)),
            Math.Min(work.Height, (int)Math.Round((double)dip.Height * dpi / DesignDpi)));
        StartPosition = FormStartPosition.Manual;
        WindowState = FormWindowState.Normal;
        MinimumSize = Fit(minimumSizeDip);
        var size = Fit(preferredSizeDip);
        var anchor = owner?.Bounds ?? work;
        Bounds = new Rectangle(Math.Clamp(anchor.Left + (anchor.Width - size.Width) / 2, work.Left, work.Right - size.Width),
            Math.Clamp(anchor.Top + (anchor.Height - size.Height) / 2, work.Top, work.Bottom - size.Height), size.Width, size.Height);
    }

    protected void UseDarkTitleBar()
    {
        const int ImmersiveDarkMode = 20;
        int enabled = 1;
        DwmSetWindowAttribute(Handle, ImmersiveDarkMode, ref enabled, sizeof(int));
    }

    protected static void ClearLinkFocusAfterMouseClick(Hyperlink link, System.Windows.UIElement surface)
    {
        if (link.IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is MouseDevice)
            surface.Focus();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
