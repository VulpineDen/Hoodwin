using System.Runtime.InteropServices;
using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal sealed class LauncherForm : GameFoxForm
{
    static readonly Size DefaultClientSize = new(554, 588);
    static readonly Size MinimumWindowSize = new(390, 400);
    const int DesignDpi = 96;
    readonly LauncherView view;
    readonly SetupController controller;
    GameFoxForm? codexLogin;
    MainSettingsForm? preferences;

    internal LauncherForm(SetupController controller, Action exit, Func<IWin32Window, string?>? chooseFolder = null)
    {
        this.controller = controller;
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
        }, exit, () => (chooseFolder ?? ChatPickerForm.ChooseCodexFolder)(this),
            () => MainSettingsForm.BrowseCodexAsync(this, controller, inPicker: true));
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
        controller.Changed += ShowCodexLogin;
    }

    void ShowCodexLogin()
    {
        if (!controller.SigningIn || !controller.PickerUsesCodex)
        {
            codexLogin?.Close();
            return;
        }
        if (codexLogin != null) return;
        const int MessagePaddingPixels = 20;
        codexLogin = new GameFoxForm { Text = "Sign in to local Codex", StartPosition = FormStartPosition.CenterParent,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, BackColor = BackColor, ForeColor = Color.White };
        codexLogin.Controls.Add(new Label { AutoSize = true, Padding = new Padding(MessagePaddingPixels),
            Text = "Complete sign-in in the browser opened by local Codex.\nThis window closes when Codex reports the result." });
        codexLogin.FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || !controller.SigningIn) return;
            e.Cancel = true;
            controller.CancelCodexLogin();
        };
        codexLogin.FormClosed += (_, _) => codexLogin = null;
        codexLogin.Show(this);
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
        if (disposing) { controller.Changed -= ShowCodexLogin; codexLogin?.Dispose(); view.Release(); preferences?.Dispose(); }
        base.Dispose(disposing);
    }
}
