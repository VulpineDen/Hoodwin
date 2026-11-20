internal sealed class GameFoxApplication : ApplicationContext
{
    readonly SetupController controller;
    readonly MainSettingsForm settings;
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem overlayItem;
    readonly OverlayController overlay;
    const int MonitorIntervalMs = 5_000;
    readonly System.Windows.Forms.Timer monitor = new() { Interval = MonitorIntervalMs };
    bool exiting;
    bool exitRequested;
    bool starting = true;
    ConnectionState lastState;

    internal static string PrivateDirectory => Path.Combine(AppContext.BaseDirectory, "private");

    public GameFoxApplication()
    {
        var privateDir = PrivateDirectory;
        var timing = new StartupTiming();
        var browser = new SetupBrowser(Path.Combine(privateDir, "browser-profile"), startupTiming: timing);
        var processes = new WindowsGameProcesses();
        controller = new(browser, new SettingsStore(Path.Combine(privateDir, "settings.json")),
            services: new ServiceCoordinator(browser, Path.Combine(privateDir, "service-journal.json")),
            games: new GameSessions(processes, Path.Combine(privateDir, "game-sessions.json")),
            conversation: new UserConversation(browser, Path.Combine(privateDir, "user-journal.json")), manageLifecycle: true, startupTiming: timing);
        settings = new MainSettingsForm(controller);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Settings", null, (_, _) => ShowSettings());
        overlayItem = new ToolStripMenuItem("Overlay On") { CheckOnClick = false };
        overlayItem.Click += (_, _) => controller.SetOverlay(!controller.Settings.OverlayEnabled);
        menu.Items.Add(overlayItem);
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "GameFox — starting", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowSettings();
        tray.BalloonTipClicked += (_, _) => ShowSettings();
        const int overlayWarningDurationMs = 6_000;
        overlay = new OverlayController(controller, processes, message => tray.ShowBalloonTip(overlayWarningDurationMs, "GameFox", message, ToolTipIcon.Warning));
        settings.TrayRequested += () => { if (!starting) settings.Hide(); };
        settings.FormClosing += (_, e) => {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; if (!starting) settings.Hide(); }
            else if (!exiting) ExitThread();
        };
        controller.Changed += StateChanged;
        monitor.Tick += async (_, _) => await controller.MonitorAsync();
        // Create the UI context, then show startup progress before browser initialization.
        _ = settings.Handle;
        settings.BeginInvoke(async () => {
            ShowSettings();
            await controller.StartAsync();
            starting = false;
            if (exiting) return;
            if (controller.CanContinue && !controller.Busy) {
                settings.Hide();
                const int readyNotificationDurationMs = 5_000;
                tray.ShowBalloonTip(readyNotificationDurationMs, "GameFox ready", "Saved sign-in and chat checked. Use the attachment hotkey in your game.", ToolTipIcon.Info);
            } else ShowSettings();
            monitor.Start();
        });
    }

    void ShowSettings() { settings.Show(); settings.WindowState = FormWindowState.Normal; settings.Activate(); }
    void StateChanged()
    {
        if (exiting) return;
        overlayItem.Checked = controller.Settings.OverlayEnabled;
        overlayItem.Text = controller.Settings.OverlayEnabled ? "Overlay On" : "Overlay Off";
        overlayItem.Enabled = true;
        tray.Text = "GameFox — " + controller.State;
        const int connectionWarningDurationMs = 7_000;
        if (!starting && controller.State != lastState &&
            controller.State is ConnectionState.SignInRequired or ConnectionState.SessionUnknown or ConnectionState.Error or ConnectionState.Unavailable or ConnectionState.ServiceError)
            tray.ShowBalloonTip(connectionWarningDurationMs, "GameFox — connection needs attention", controller.Message, ToolTipIcon.Warning);
        lastState = controller.State;
    }

    protected override void ExitThreadCore()
    {
        if (exiting || exitRequested) return;
        _ = ExitAsync();
    }
    async Task ExitAsync()
    {
        exitRequested = true; monitor.Stop();
        try { await controller.PrepareExitAsync(); }
        catch (Exception ex) {
            exitRequested = false; monitor.Start(); ShowSettings();
            MessageBox.Show(settings, "GameFox stayed open because history could not be saved. Retry Exit after fixing the problem, or disable saved history explicitly.\n\n" + ex.Message,
                "GameFox — Exit needs attention", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        exiting = true; monitor.Stop(); monitor.Dispose();
        controller.Changed -= StateChanged;
        overlay.Dispose();
        tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose();
        controller.Dispose(); settings.Dispose();
        base.ExitThreadCore();
    }
}
