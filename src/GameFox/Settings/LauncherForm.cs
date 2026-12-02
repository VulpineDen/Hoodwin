using System.Windows.Forms.Integration;
using GameFox.Desktop;

internal sealed class LauncherForm : GameFoxForm
{
    static readonly Size MinimumClientSizeDip = new(554, 600);
    readonly LauncherView view;
    readonly SetupController controller;
    GameFoxForm? codexLogin;
    MainSettingsForm? preferences;
    bool minimumUpdateQueued;

    internal LauncherForm(SetupController controller, Action exit, Func<IWin32Window, string?>? chooseFolder = null)
    {
        this.controller = controller;
        Text = "GameFox";
        AutoScaleDimensions = new SizeF(DesignDpi, DesignDpi);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = MinimumClientSizeDip;
        BackColor = LauncherBackground;
        view = new LauncherView(controller, () =>
        {
            if (preferences == null || preferences.IsDisposed) preferences = new MainSettingsForm(controller, preferencesOnly: true);
            preferences.Show(this);
            preferences.Activate();
        }, exit, () => (chooseFolder ?? ChatPickerForm.ChooseCodexFolder)(this),
            () => MainSettingsForm.BrowseCodexAsync(this, controller, inPicker: true));
        Controls.Add(new ElementHost { Dock = DockStyle.Fill, Child = view });
        view.Page.SizeChanged += (_, _) => QueueMinimumSizeUpdate();
        controller.Changed += ShowCodexLogin;
    }

    internal async Task StartAsync()
    {
        OpenLauncher();
        var failure = await view.StartAsync();
        if (failure == null || IsDisposed || controller.EndingApplication) return;
        OpenLauncher();
        using var dialog = new StartupErrorForm(failure);
        dialog.ShowDialog(this);
    }

    internal void OpenLauncher() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    internal bool RestoringConnection => view.RestoringConnection;

    internal void ConnectTray(Action notifyReady)
    {
        controller.ConnectionVerified += OnReady;
        Disposed += (_, _) => controller.ConnectionVerified -= OnReady;
        void OnReady()
        {
            notifyReady();
            if (controller.Settings.MinimizeToTrayWhenReady) Hide();
        }
    }

    void QueueMinimumSizeUpdate()
    {
        if (minimumUpdateQueued || !IsHandleCreated || Disposing || IsDisposed || view == null) return;
        minimumUpdateQueued = true;
        BeginInvoke(UpdateMinimumSize);
    }

    void UpdateMinimumSize()
    {
        minimumUpdateQueued = false;
        if (Disposing || IsDisposed || WindowState == FormWindowState.Minimized) return;

        var workArea = Screen.FromHandle(Handle).WorkingArea;
        // The WPF page reports its full height, including wrapped status text and recovery actions.
        var pageHeightDip = Math.Max(MinimumClientSizeDip.Height, view.Page.ActualHeight);
        var minimumClient = new Size(LogicalToDeviceUnits(MinimumClientSizeDip.Width),
            (int)Math.Ceiling(pageHeightDip * DeviceDpi / DesignDpi));
        var natural = SizeFromClientSize(minimumClient);
        var minimum = new Size(Math.Min(natural.Width, workArea.Width), Math.Min(natural.Height, workArea.Height));
        if (MinimumSize == minimum) return;
        bool wasOnScreen = workArea.Contains(Bounds);
        MinimumSize = minimum;
        if (WindowState != FormWindowState.Normal) return;
        var bounds = Bounds;
        if (natural.Width > workArea.Width) { bounds.X = workArea.Left; bounds.Width = workArea.Width; }
        if (natural.Height > workArea.Height) { bounds.Y = workArea.Top; bounds.Height = workArea.Height; }
        if (wasOnScreen)
            bounds.Location = new Point(Math.Min(bounds.X, workArea.Right - bounds.Width), Math.Min(bounds.Y, workArea.Bottom - bounds.Height));
        if (Bounds != bounds) Bounds = bounds;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        QueueMinimumSizeUpdate();
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        QueueMinimumSizeUpdate();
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
        UseDarkTitleBar();
        QueueMinimumSizeUpdate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { controller.Changed -= ShowCodexLogin; codexLogin?.Dispose(); view.Release(); preferences?.Dispose(); }
        base.Dispose(disposing);
    }
}
