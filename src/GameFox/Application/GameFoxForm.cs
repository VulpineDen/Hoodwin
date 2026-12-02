using System.Runtime.InteropServices;

internal class GameFoxForm : Form
{
    internal static Icon ApplicationIcon { get; } = new(typeof(GameFoxForm), "GameFox.Assets.GameFox.ico");
    protected const int DesignDpi = 96;
    protected static readonly Color LauncherBackground = Color.FromArgb(0x21, 0x23, 0x29);

    public GameFoxForm() => Icon = ApplicationIcon;

    protected void UseDarkTitleBar()
    {
        const int ImmersiveDarkMode = 20;
        int enabled = 1;
        DwmSetWindowAttribute(Handle, ImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
