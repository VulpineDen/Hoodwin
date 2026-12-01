using System.Runtime.InteropServices;
using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal sealed class LauncherForm : GameFoxForm
{
    static readonly Size DefaultClientSize = new(554, 588);
    static readonly Size MinimumWindowSize = new(390, 400);
    const int DesignDpi = 96;
    readonly LauncherView view;
    MainSettingsForm? preferences;

    internal LauncherForm(SetupController controller, Action exit)
    {
        Text = "GameFox";
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = DefaultClientSize;
        MinimumSize = MinimumWindowSize;
        BackColor = Color.FromArgb(33, 35, 41);
        view = new LauncherView(controller, () =>
        {
            if (preferences == null || preferences.IsDisposed) preferences = new MainSettingsForm(controller, preferencesOnly: true);
            preferences.Show(this);
            preferences.Activate();
        }, exit);
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int ImmersiveDarkMode = 20;
        int enabled = 1;
        DwmSetWindowAttribute(Handle, ImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { view.Release(); preferences?.Dispose(); }
        base.Dispose(disposing);
    }
}
