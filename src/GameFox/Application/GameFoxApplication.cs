internal sealed class GameFoxApplication : ApplicationContext
{
    readonly SetupController controller;
    readonly LauncherForm settings;
    readonly GameFoxTray tray;
    readonly ToolStripMenuItem overlayItem;
    readonly OverlayController overlay;
    const int MonitorIntervalMs = 5_000;
    readonly System.Windows.Forms.Timer monitor = new() { Interval = MonitorIntervalMs };
    bool exiting;
    bool exitRequested;

    internal static string PrivateDirectory => Path.Combine(AppContext.BaseDirectory, "private");

    public GameFoxApplication()
    {
        var privateDir = PrivateDirectory;
        var timing = new StartupTiming();
        var profile = new BrowserProfile(Path.Combine(privateDir, "browser-profile"));
        var browser = new SetupBrowser(profile, startupTiming: timing);
        var provider = new ChatGptProvider(browser, browser.CreateSibling(), browser.CreateSibling);
        var providers = new ProviderCatalog(provider, new CodexProvider(new CodexCli(), privateDir), new HermesProvider(new HermesAccess(privateDir)),
            new OpenClawProvider(new OpenClawAccess(privateDir)));
        var processes = new WindowsGameProcesses();
        controller = new(providers, new SettingsStore(Path.Combine(privateDir, "settings.json")),
            services: new ServiceCoordinator(providers, Path.Combine(privateDir, "service-journal.json")),
            games: new GameSessions(processes, Path.Combine(privateDir, "game-sessions.json")),
            conversation: new UserConversation(providers, Path.Combine(privateDir, "user-journal.json")), manageLifecycle: true, startupTiming: timing);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open GameFox", null, (_, _) => ShowSettings());
        overlayItem = new ToolStripMenuItem("Overlay On") { CheckOnClick = false };
        overlayItem.Click += (_, _) => controller.SetOverlay(!controller.Settings.OverlayEnabled);
        menu.Items.Add(overlayItem);
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        tray = new GameFoxTray(menu, ShowSettings);
        overlay = new OverlayController(controller, processes, message => tray.Notify("GameFox", message, warning: true));
        settings = new LauncherForm(controller, ExitThread, hotkeys: overlay.Shortcuts);
        settings.FormClosing += (_, e) => {
            if (!exiting && e.CloseReason != CloseReason.UserClosing) ExitThread();
        };
        controller.Changed += StateChanged;
        settings.ConnectTray(() => tray.Notify("GameFox", "GameFox is ready."),
            reason => tray.Notify("GameFox needs your attention", reason, warning: true),
            () => tray.Notify("GameFox", "GameFox is still running in the system tray."));
        monitor.Tick += async (_, _) => await controller.MonitorAsync();
        // Start on the UI dispatcher so WebView initialization can yield to hotkeys.
        _ = settings.Handle;
        settings.BeginInvoke(async () => {
            monitor.Start();
            await settings.StartAsync();
        });
    }

    void ShowSettings() => settings.OpenLauncher();
    void StateChanged()
    {
        if (exiting) return;
        overlayItem.Checked = controller.Settings.OverlayEnabled;
        overlayItem.Text = controller.Settings.OverlayEnabled ? "Overlay On" : "Overlay Off";
        overlayItem.Enabled = true;
        tray.UpdateTip(controller.ConnectionNeedsAttention || controller.State == ConnectionState.Disconnected
            ? "GameFox — " + controller.State : "GameFox");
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
        settings.Dispose();
        overlay.Dispose();
        tray.Dispose();
        controller.Dispose();
        base.ExitThreadCore();
    }
}
