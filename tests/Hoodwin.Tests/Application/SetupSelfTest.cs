using Hoodwin.Desktop;

// Isolated settings and provider catalogs exercised through the production launcher.
internal static class SetupSelfTest
{
    const string ChatId = "12345678-1234-1234-1234-123456789abc";
    const string OtherChatId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var file = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(file);
        check("first run has no personal chat", !store.Load().HasSelection);
        check("only ordinary HTTPS conversation URLs or IDs accepted",
            HoodwinSettings.ParseConversation("https://chatgpt.com/c/" + ChatId) == ChatId &&
            HoodwinSettings.ParseConversation(ChatId.ToUpperInvariant()) == ChatId &&
            new[] { "http://chatgpt.com/c/" + ChatId, "https://chatgpt.com.evil/c/" + ChatId,
                "https://user@chatgpt.com/c/" + ChatId, "https://chatgpt.com/c/" + ChatId + "?x=1", "garbage" }
                .All(x => HoodwinSettings.ParseConversation(x) == null));
        await CheckSidebarRecoveryAsync(store, check);
        await CheckRetiredPickerLoginAsync(Path.Combine(directory, "retired-login"), check);

        File.WriteAllText(file, "{broken");
        using (var invalid = ControllerFixture.Create(new FakeBrowser(), store)) {
            await invalid.StartAsync(browseOnly: true);
            check("corrupt settings are reported and preserved", invalid.State == ConnectionState.Error && File.ReadAllText(file) == "{broken");
        }
        File.Delete(file);
        var closingBrowser = new FakeBrowser();
        var closingPicker = new FakeBrowser();
        var closing = ControllerFixture.Create(closingBrowser, store, picker: () => closingPicker);
        var active = closing.StartAsync(browseOnly: true);
        bool pickerWasBusy = closing.PickerBusy && !active.IsCompleted;
        closing.Dispose();
        await active;
        check("Exit cancels active browsing and disposes the picker and connection hosts",
            pickerWasBusy && closingPicker.Disposed && closingBrowser.Disposed);

        await LauncherChecks.CheckCodexLauncherAsync(directory, check);
        await LauncherChecks.CheckHermesLauncherAsync(directory, check);
        await LauncherChecks.CheckClawLauncherAsync(directory, check);
        await LauncherChecks.CheckProviderChoicesAsync(directory, check);
        await CheckGatewayUrlsAsync(Path.Combine(directory, "gateway-urls"), check);
        await LauncherChecks.RunAsync(directory, check);
    }

    static async Task CheckRetiredPickerLoginAsync(string directory, Action<string, bool> check)
    {
        using var gateway = new OpenClawFixture();
        var login = new FakeBrowser { State = "signIn", SignInGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var web = new LifecycleSelfTest.FakeBrowser();
        var catalog = new ProviderCatalog(new ChatGptProvider(web, web, () => login, TimeSpan.Zero),
            new OpenClawProvider(new(directory)));
        using var controller = new SetupController(catalog, new SettingsStore(Path.Combine(directory, "settings.json")));
        await controller.StartAsync(browseOnly: true);
        var signingIn = controller.SignInToPickerAsync();
        await OpenClawChecks.Until(() => login.Visible);
        var closing = controller.CloseChatPickerAsync();
        var target = new ProviderScope(OpenClawProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var switching = controller.BrowseAsync(target);
        login.SignInGate.SetResult();
        await Task.WhenAll(signingIn, closing, switching);
        check("late sign-in completion on a retired picker cannot authorize or overwrite the newly selected endpoint",
            login.Disposed && !controller.SigningIn && !controller.PickerSignInCancelled && controller.PickerReady &&
            controller.PickerScope == target && controller.PickerChats.Any(row => row.BackingSessionId == "physical-b") &&
            gateway.Count("chat.send") == 0);
    }

    static async Task CheckSidebarRecoveryAsync(SettingsStore store, Action<string, bool> check)
    {
        var connection = new LifecycleSelfTest.FakeBrowser();
        FakeBrowser? picker = null;
        using var controller = ControllerFixture.Create(connection, store, TimeSpan.Zero,
            picker: () => picker = new FakeBrowser());
        using var launcherShortcuts = new OverlayHotkeys();
        using var launcher = new LauncherForm(controller, () => { }, hotkeys: launcherShortcuts);
        var view = LauncherChecks.Content(launcher);
        await launcher.StartAsync();
        check("An unrecognized initial page offers manual sign-in with conversation selection locked",
            launcher.Visible && controller.PickerFailed && picker is { Visible: false } &&
            Equals(view.Primary.Content, "Sign in") && view.Primary.IsEnabled && !view.Conversation.IsEnabled);
        LauncherChecks.Invoke(view.Primary);
        await OpenClawChecks.Until(() => picker is { Visible: true } && controller.SigningIn);
        var browser = picker!;
        browser.State = "verification";
        await controller.MonitorAsync();
        check("Verification keeps the explicitly opened sign-in window and the conversation selector locked",
            browser.Visible && !view.Conversation.IsEnabled && !view.NewChat.IsEnabled);
        browser.State = "signedIn";
        browser.Chats = [new(ChatId, "Same title"), new(OtherChatId, "Same title")];
        await controller.MonitorAsync();
        check("Manual recovery closes sign-in and enables the launcher conversation selector",
            !browser.Visible && view.Conversation.IsEnabled && controller.PickerReady);
        view.Conversation.SelectedItem = controller.PickerChats.Single(chat => chat.Id == ChatId);
        var originalList = controller.PickerChats;
        browser.Chats = [.. browser.Chats];
        await controller.MonitorAsync();
        check("unchanged polling preserves list identity", ReferenceEquals(originalList, controller.PickerChats));
        browser.Chats = [];
        await controller.MonitorAsync();
        check("An empty sidebar preserves sign-in and the staged conversation ID without connecting",
            controller.PickerReady && view.NewChat.IsEnabled && controller.PickerChats.Count == 0 &&
            store.Load().LauncherChoice(ChatGptProvider.SignedInAccount.ProviderId)?.ChatId == ChatId && connection.Requests.Count == 0);
        browser.Chats = [new(OtherChatId, "Same title"), new(ChatId, "Updated title")];
        await controller.MonitorAsync();
        check("The reordered launcher sidebar restores the selected ID with its refreshed title",
            view.Conversation.SelectedItem is ChatChoice { Id: ChatId, Title: "Updated title" } && view.Primary.IsEnabled);
        view.Conversation.SelectedItem = controller.PickerChats.Single(chat => chat.Id == OtherChatId);
        check("Highlighting a different chat stages its ID without committing or sending",
            store.Load().LauncherChoice(ChatGptProvider.SignedInAccount.ProviderId)?.ChatId == OtherChatId &&
            !store.Load().HasSelection && connection.Requests.Count == 0);
        await controller.PrepareExitAsync();
    }

    static async Task CheckGatewayUrlsAsync(string root, Action<string, bool> check)
    {
        using var original = new OpenClawFixture();
        using var alternate = new OpenClawFixture();
        using var unpaired = new OpenClawFixture { Mode = "needs-pair" };
        using var hermes = new HermesFixture(false);
        var confirmed = new ProviderScope(OpenClawProvider.Id, original.Url.AbsoluteUri, "beta");
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { Scope = confirmed, ConversationId = "global", OpenClawSessionId = "physical-b",
            LastHermesUrl = hermes.Url.AbsoluteUri, SaveHistoryEnabled = false });
        SetupController CreateController()
        {
            var catalog = new ProviderCatalog(new OpenClawProvider(new(root)), new HermesProvider(new HermesAccess(root, hermes.Handler())));
            return new(catalog, store, new ServiceCoordinator(catalog, Path.Combine(root, "service.json")));
        }
        static void Switch(LauncherView view, string id) => view.Provider.SelectedItem =
            view.Provider.Items.Cast<ProviderRow>().Single(row => row.Transport.DefaultScope.ProviderId == id);
        static void TestAddress(LauncherView view, string url)
        {
            view.GatewayUrl.Text = url;
            LauncherChecks.Invoke(view.TestGateway);
        }
        using (var first = CreateController())
        using (var launcherShortcuts = new OverlayHotkeys())
        using (var launcher = new LauncherForm(first, () => { }, hotkeys: launcherShortcuts))
        {
            await launcher.StartAsync();
            var view = LauncherChecks.Content(launcher);
            check("A launcher with no previous OpenClaw URL restores the confirmed Gateway and agent",
                first.PickerReady && first.PickerScope == confirmed && view.GatewayUrl.Text == original.Url.AbsoluteUri &&
                store.Load().LastOpenClawUrl == original.Url.AbsoluteUri);
            TestAddress(view, alternate.Url.AbsoluteUri);
            await OpenClawChecks.Until(() => first.PickerReady && first.PickerScope.AccountOrEndpoint == alternate.Url.AbsoluteUri);
            TestAddress(view, unpaired.Url.AbsoluteUri);
            await OpenClawChecks.Until(() => first.PickerSignInRequired && first.PickerScope.AccountOrEndpoint == unpaired.Url.AbsoluteUri);
            check("A Gateway requiring pairing leaves the last successful OpenClaw URL available",
                store.Load().LastOpenClawUrl == alternate.Url.AbsoluteUri && !view.Conversation.IsEnabled);
            Switch(view, HermesProvider.Id);
            await OpenClawChecks.Until(() => first.PickerReady && first.PickerUsesHermes);
            check("Hermes remembers its URL and opens the first available profile",
                first.PickerAgents.Count == 2 && view.GatewayAgents.SelectedItem is ProviderAgent { Id: "alpha" } &&
                view.GatewayUrl.Text == hermes.Url.AbsoluteUri);
            TestAddress(view, "http://127.0.0.1:1/");
            await OpenClawChecks.Until(() => first.PickerFailed && !first.PickerBusy);
            var saved = store.Load();
            check("An unsuccessful Hermes test retains both last successful URLs and the confirmed OpenClaw chat",
                saved.LastHermesUrl == hermes.Url.AbsoluteUri && saved.LastOpenClawUrl == alternate.Url.AbsoluteUri &&
                saved.Scope == confirmed && saved.OpenClawSessionId == "physical-b" && saved.LastLauncherProvider == HermesProvider.Id);
            await first.PrepareExitAsync();
        }
        using var restarted = CreateController();
        using var windowShortcuts = new OverlayHotkeys();
        using var window = new LauncherForm(restarted, () => { }, hotkeys: windowShortcuts);
        await window.StartAsync();
        var restored = LauncherChecks.Content(window);
        check("Restart restores the last visible provider with its working URL and awaits an explicit chat choice",
            restarted.PickerReady && restarted.PickerUsesHermes && restored.GatewayUrl.Text == hermes.Url.AbsoluteUri &&
            restored.GatewayAgents.SelectedItem is ProviderAgent { Id: "alpha" } && restarted.PickerChats.Count > 0 &&
            restored.Conversation.SelectedItem == null && !restored.Primary.IsEnabled);
        Switch(restored, OpenClawProvider.Id);
        await OpenClawChecks.Until(() => restarted.PickerReady && restarted.PickerClaw != null);
        check("Switching back restores the alternate OpenClaw Gateway without selecting its namesake or sending",
            restored.GatewayUrl.Text == alternate.Url.AbsoluteUri && restarted.PickerScope.AgentId == "alpha" &&
            restored.Conversation.SelectedItem == null && store.Load().Scope == confirmed && store.Load().OpenClawSessionId == "physical-b" &&
            original.Count("chat.send") == 0 && alternate.Count("chat.send") == 0 && unpaired.Count("chat.send") == 0 && hermes.Count("prompt.submit") == 0);
        await restarted.PrepareExitAsync();
    }

    internal static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

    sealed class FakeBrowser : ISetupBrowser
    {
        public string State = "loading";
        public bool Visible, Disposed;
        public ChatChoice[] Chats = [];
        public bool SignInVisible => Visible;
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task NavigateAsync(string url, CancellationToken token) => Task.CompletedTask;
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot(State, Chats, "/"));
        public TaskCompletionSource? SignInGate;
        public Task ShowSignInFormAsync() { ShowSignIn(); return SignInGate?.Task ?? Task.CompletedTask; }
        public void ShowSignIn() => Visible = true;
        public void HideSignIn() => Visible = false;
        public void Dispose() { Visible = false; Disposed = true; }
    }
}
