internal sealed class HoodwinApplication : ApplicationContext
{
    readonly SetupController controller;
    readonly LauncherForm settings;
    readonly HoodwinTray tray;
    readonly ToolStripMenuItem overlayItem;
    readonly OverlayController overlay;
    const int MonitorIntervalMs = 5_000;
    readonly System.Windows.Forms.Timer monitor = new() { Interval = MonitorIntervalMs };
    bool exiting;
    bool exitRequested;

    public HoodwinApplication(HoodwinProfile storage, ReleaseUpdates? updates = null)
    {
        var timing = new StartupTiming();
        var handshakeTrace = new ChatGptHandshakeTrace();
        var profile = new BrowserProfile(storage);
        var browser = new SetupBrowser(profile, startupTiming: timing, handshakeTrace: handshakeTrace);
        var provider = new ChatGptProvider(browser, browser.CreateSibling(), browser.CreateSibling);
        var providers = new ProviderCatalog(provider, new CodexProvider(new CodexCli(), storage.Root, storage.Temporary),
            new HermesProvider(new HermesAccess(storage.Providers)), new OpenClawProvider(new OpenClawAccess(storage.Providers)));
        var processes = new WindowsGameProcesses();
        controller = new(providers, new SettingsStore(storage.Settings),
            services: new ServiceCoordinator(providers, Path.Combine(storage.Recovery, "service-journal.json")),
            games: new GameSessions(processes, Path.Combine(storage.Recovery, "game-sessions.json")),
            conversation: new UserConversation(providers, storage),
            startupTiming: timing, profile: storage, handshakeTrace: handshakeTrace);
        var menu = new ContextMenuStrip();
        var openItem = menu.Items.Add(UiLanguage.Get("OpenHoodwin"), null, (_, _) => ShowSettings());
        overlayItem = new ToolStripMenuItem(UiLanguage.Get("OverlayOn")) { CheckOnClick = false };
        overlayItem.Click += (_, _) => controller.SetOverlay(!controller.Settings.OverlayEnabled);
        menu.Items.Add(overlayItem);
        var exitItem = menu.Items.Add(UiLanguage.Get("Exit"), null, (_, _) => ExitThread());
        void LocalizeMenu()
        {
            openItem.Text = UiLanguage.Get("OpenHoodwin");
            exitItem.Text = UiLanguage.Get("Exit");
        }
        UiLanguage.Current.Changed += LocalizeMenu;
        menu.Disposed += (_, _) => UiLanguage.Current.Changed -= LocalizeMenu;
        tray = new HoodwinTray(menu, ShowSettings);
        tray.MaintenanceExitRequested += ExitThread;
        overlay = new OverlayController(controller, processes, message => tray.Notify("Hoodwin", message, warning: true));
        settings = new LauncherForm(controller, ExitThread, hotkeys: overlay.Shortcuts,
            createChatGptLanguageTestBrowser: browser.CreateSibling);
        settings.ConnectUpdates(updates ?? new ReleaseUpdates(storage.Root));
        settings.FormClosing += (_, e) => {
            if (!exiting && e.CloseReason != CloseReason.UserClosing) ExitThread();
        };
        controller.Changed += StateChanged;
        settings.ConnectTray(() => tray.Notify("Hoodwin", UiLanguage.Get("HoodwinReady")),
            reason => tray.Notify(UiLanguage.Get("NeedsAttention"), reason, warning: true),
            () => tray.Notify("Hoodwin", UiLanguage.Get("TrayRunning")),
            warning => tray.Notify("Hoodwin", warning, warning: true));
        monitor.Tick += async (_, _) => {
            settings.CheckForUpdatesIfDue();
            await controller.MonitorAsync();
        };
        // Start on the UI dispatcher so WebView initialization can yield to hotkeys.
        _ = settings.Handle;
        settings.BeginInvoke(async () => {
            monitor.Start();
            settings.CheckForUpdatesIfDue();
            await settings.StartAsync();
        });
    }

    void ShowSettings() => settings.OpenLauncher();
    void StateChanged()
    {
        if (exiting) return;
        overlayItem.Checked = controller.Settings.OverlayEnabled;
        overlayItem.Text = controller.Settings.OverlayEnabled ? UiLanguage.Get("OverlayOn") : UiLanguage.Get("OverlayOff");
        overlayItem.Enabled = true;
        tray.UpdateTip(controller.ConnectionNeedsAttention || controller.State == ConnectionState.Disconnected
            ? "Hoodwin — " + UiLanguage.Get(controller.State switch
            {
                ConnectionState.SignInRequired => "NeedSignIn", ConnectionState.SessionUnknown => "SessionUnknownShort",
                ConnectionState.ServiceError => "ServiceErrorShort", ConnectionState.Unavailable => "Unavailable",
                ConnectionState.Disconnected => "Disconnected", _ => "NoticeError"
            }) : "Hoodwin");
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
            MessageBox.Show(settings, UiLanguage.Get("ExitHistoryFailed") + "\n\n" + UiMessage.From(ex),
                "Hoodwin — " + UiLanguage.Get("ExitAttention"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
