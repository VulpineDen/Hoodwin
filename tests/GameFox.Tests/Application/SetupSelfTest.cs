// Local controller and Settings windows driven by a synthetic browser.
internal static class SetupSelfTest
{
    const string ChatId = "12345678-1234-1234-1234-123456789abc";

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var file = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(file);
        check("first run has no personal chat", !store.Load().HasSelection);
        check("only ordinary HTTPS conversation URLs or IDs accepted",
            GameFoxSettings.ParseConversation("https://chatgpt.com/c/" + ChatId) == ChatId &&
            GameFoxSettings.ParseConversation(ChatId.ToUpperInvariant()) == ChatId &&
            new[] { "http://chatgpt.com/c/" + ChatId, "https://chatgpt.com.evil/c/" + ChatId,
                "https://user@chatgpt.com/c/" + ChatId, "https://chatgpt.com/c/" + ChatId + "?x=1", "garbage" }
                .All(x => GameFoxSettings.ParseConversation(x) == null));
        var browser = new FakeBrowser();
        using var controller = ControllerFixture.Create(browser, store);
        await controller.StartAsync();
        check("signed out startup does not open authentication automatically", controller.State == ConnectionState.SignInRequired && !browser.Visible);
        controller.SignIn();
        check("explicit sign in opens the browser", browser.Visible);
        browser.State = "signedIn";
        await controller.MonitorAsync();
        check("sign in completion hides browser and offers chat selection", !browser.Visible && controller.State == ConnectionState.ChooseChat);
        browser.Chats = [];
        await controller.MonitorAsync();
        check("empty sidebar does not invalidate a signed-in session", controller.State == ConnectionState.ChooseChat && controller.CanSelectChat && controller.Chats.Count == 0);
        browser.Chats = [new(ChatId, "Loaded later")];
        await controller.MonitorAsync();
        check("sidebar loaded after session detection reaches setup", controller.Chats.Count == 1 && controller.Chats[0].Title == "Loaded later");
        var sameChats = controller.Chats;
        browser.Chats = [new(ChatId, "Loaded later")];
        await controller.MonitorAsync();
        check("unchanged polling preserves list identity", ReferenceEquals(sameChats, controller.Chats));
        await controller.SelectAsync(ChatId);
        check("selection saved only after target validation", controller.State == ConnectionState.Connected && store.Load().ConversationId == ChatId);
        controller.SetOverlay(false);
        check("overlay off retains selected conversation and browser", !store.Load().OverlayEnabled && store.Load().ConversationId == ChatId && !browser.Disposed);
        using (var restart = ControllerFixture.Create(new FakeBrowser { State = "signedIn" }, store)) {
            await restart.StartAsync();
            check("restart restores saved conversation without setup", restart.State == ConnectionState.Connected && restart.Settings.ConversationId == ChatId && !restart.Settings.OverlayEnabled);
        }
        browser.State = "unavailable";
        await controller.SelectAsync("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        check("unavailable selection preserves previous saved chat and permits another choice", controller.State == ConnectionState.Unavailable && controller.CanSelectChat && store.Load().ConversationId == ChatId);
        browser.State = "signedIn"; browser.Redirect = "/";
        await controller.SelectAsync(ChatId);
        check("redirected conversation cannot be connected", controller.State == ConnectionState.Unavailable);
        browser.Redirect = null; browser.State = "loading";
        var refresh = controller.RefreshAsync();
        controller.Cancel(); await refresh;
        check("cancel releases operation gate without changing selection", !controller.Busy && controller.State == ConnectionState.Error && store.Load().ConversationId == ChatId);
        check("cancelled check permits manual sign in and blocks unverified selection", controller.CanSignIn && !controller.CanSelectChat);
        browser.State = "signedIn"; browser.Draft = true;
        await controller.NewChatAsync();
        check("new chat does not overwrite an existing draft", controller.State == ConnectionState.Unavailable && store.Load().ConversationId == ChatId);
        browser.Draft = false;
        await controller.NewChatAsync();
        check("new chat remains pending until first real message", controller.State == ConnectionState.Connected && store.Load().NewChatPending && store.Load().ConversationId == null);
        browser.State = "signIn";
        await controller.MonitorAsync();
        check("session expiry has explicit recovery and retains settings", controller.State == ConnectionState.SignInRequired && !browser.Visible && store.Load().NewChatPending);
        var unknownBrowser = new FakeBrowser { State = "loading" };
        using (var unknown = ControllerFixture.Create(unknownBrowser, store, TimeSpan.Zero)) {
            await unknown.StartAsync();
            check("unknown page exits recognition wait with manual recovery", unknown.State == ConnectionState.SessionUnknown && unknown.CanSignIn && !unknown.CanSelectChat && !unknownBrowser.Visible);
            using (var recoveryForm = new PreviewForm(unknown)) {
                recoveryForm.Opacity = 0; recoveryForm.ShowInTaskbar = false; recoveryForm.Show();
                check("unknown page enables the actual sign in button", Descendants(recoveryForm).OfType<Button>().Single(b => b.Text == "Sign in").Enabled);
            }
            unknown.SignIn();
            check("unknown page can be opened explicitly", unknownBrowser.Visible);
            unknownBrowser.State = "signedIn";
            await unknown.MonitorAsync();
            check("manual recovery hides browser and enables chat selection", !unknownBrowser.Visible && unknown.CanSelectChat && unknown.State == ConnectionState.ChooseChat);
        }
        using (var verification = ControllerFixture.Create(new FakeBrowser { State = "verification" }, store)) {
            await verification.StartAsync();
            check("website verification requires explicit user action", verification.State == ConnectionState.SignInRequired && verification.CanSignIn && !verification.CanSelectChat);
        }
        using (var form = new PreviewForm(controller)) {
            form.Opacity = 0; form.ShowInTaskbar = false; form.Show();
            var list = Descendants(form).OfType<ListBox>().Single();
            list.SelectedIndex = 0;
            browser.State = "signedIn";
            browser.Chats = [new(ChatId, "Updated title"), new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "Another chat")];
            await controller.MonitorAsync();
            check("sidebar refresh retains the selected row", (list.SelectedItem as ChatChoice)?.Id == ChatId && list.Items.Count == 2);
            browser.Chats = [];
            await controller.SelectAsync(ChatId);
            check("selection result remains clear while navigation empties sidebar", controller.State == ConnectionState.Connected &&
                Descendants(form).OfType<Label>().Any(label => label.Text.Contains("Selected chat: Updated title") && label.Text.Contains("not been verified")) &&
                Descendants(form).OfType<Button>().Any(button => button.Text == "Selected" && !button.Enabled));
            browser.Chats = [new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "Another chat"), new(ChatId, "Updated title")];
            await controller.MonitorAsync();
            check("empty then reordered sidebar restores the selected conversation", (list.SelectedItem as ChatChoice)?.Id == ChatId);
            list.SelectedIndex = 0;
            check("another highlighted chat is pending until explicitly applied", controller.Settings.ConversationId == ChatId &&
                Descendants(form).OfType<Button>().Any(button => button.Text == "Use this chat" && button.Enabled));
            await controller.NewChatAsync();
            check("new chat clears the previous conversation highlight and input", list.SelectedIndex == -1 &&
                Descendants(form).OfType<TextBox>().Single().Text == "" && controller.Settings.NewChatPending);
            list.SelectedIndex = 1;
            await controller.SelectAsync(ChatId);
            foreach (var size in new[] { form.MinimumSize, new Size(780, 650), new Size(1200, 850) }) {
                form.Size = size; form.PerformLayout();
                await Task.Delay(100);
                check("setup layout at " + size.Width + "x" + size.Height,
                    Descendants(form).OfType<Button>().Where(x => x.Parent is FlowLayoutPanel).All(x => x.Parent!.ClientRectangle.Contains(x.Bounds)));
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(directory, "setup-layout-" + size.Width + ".png"));
            }
        }
        File.WriteAllText(file, "{broken");
        using (var invalid = ControllerFixture.Create(new FakeBrowser(), store)) {
            await invalid.StartAsync();
            check("corrupt settings are reported and preserved", invalid.State == ConnectionState.Error && File.ReadAllText(file) == "{broken");
        }
        File.Delete(file);
        var closingBrowser = new FakeBrowser { State = "loading" };
        var closing = ControllerFixture.Create(closingBrowser, store);
        var active = closing.StartAsync(); closing.Dispose(); await active;
        check("exit cancels pending work and disposes browser", closingBrowser.Disposed);
        await CodexChecks.CheckWindowsAsync(Path.Combine(directory, "codex-windows"), check);
        await LauncherChecks.CheckCodexLauncherAsync(directory, check);
        await OpenClawChecks.CheckWindowsAsync(Path.Combine(directory, "openclaw-windows"), check);
        await HermesChecks.CheckWindowsAsync(Path.Combine(directory, "hermes-windows"), check);
        await LauncherChecks.CheckHermesLauncherAsync(directory, check);
        await LauncherChecks.CheckClawLauncherAsync(directory, check);
        await LauncherChecks.CheckProviderChoicesAsync(directory, check);
        await CheckGatewayPickerUrlsAsync(Path.Combine(directory, "picker-urls"), check);
        await LauncherChecks.RunAsync(directory, check);
    }

    static async Task CheckGatewayPickerUrlsAsync(string root, Action<string, bool> check)
    {
        using var original = new OpenClawFixture();
        using var alternate = new OpenClawFixture();
        using var unpaired = new OpenClawFixture { Mode = "needs-pair" };
        using var hermes = new HermesFixture(false);
        var confirmed = new ProviderScope(OpenClawProvider.Id, original.Url.AbsoluteUri, "beta");
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { Scope = confirmed, ConversationId = "global", OpenClawSessionId = "physical-b", SaveHistoryEnabled = false });
        SetupController StartController()
        {
            var web = new LifecycleSelfTest.FakeBrowser();
            var catalog = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()),
                new OpenClawProvider(new(root)), new HermesProvider(new HermesAccess(root, hermes.Handler())));
            return new(catalog, store, new ServiceCoordinator(catalog, Path.Combine(root, "service.json")), manageLifecycle: true);
        }
        using (var first = StartController())
        {
            await first.StartAsync();
            await first.OpenChatPickerAsync();
            check("Settings with no previous picker URLs restore the confirmed Gateway and agent", first.PickerScope == confirmed &&
                first.PickerReady && first.Settings.LastOpenClawUrl == original.Url.AbsoluteUri);
            await first.BrowseClawAsync(alternate.Url.AbsoluteUri);
            await first.BrowseClawAsync(unpaired.Url.AbsoluteUri);
            check("A Gateway requiring pairing leaves the last successful OpenClaw URL available", first.PickerSignInRequired &&
                first.Settings.LastOpenClawUrl == alternate.Url.AbsoluteUri);
            await first.BrowseAsync(new(HermesProvider.Id, hermes.Url.AbsoluteUri));
            check("Hermes remembers its URL and opens the first available profile", first.PickerAgents.Count == 2 &&
                first.PickerReady && first.PickerScope.AgentId == first.PickerAgents[0].Id && first.Settings.LastHermesUrl == hermes.Url.AbsoluteUri);
            await first.BrowseHermesAsync("http://127.0.0.1:1/");
            await first.CloseChatPickerAsync();
            var saved = store.Load();
            check("After a failed Hermes load and Cancel both URLs survive independently of the confirmed chat",
                saved.LastHermesUrl == hermes.Url.AbsoluteUri && saved.LastOpenClawUrl == alternate.Url.AbsoluteUri &&
                saved.Scope == confirmed && saved.OpenClawSessionId == "physical-b");
            await first.PrepareExitAsync();
        }
        using var restarted = StartController();
        await restarted.StartAsync();
        using var picker = new ChatPickerForm(restarted) { Opacity = 0, ShowInTaskbar = false };
        picker.Show();
        await OpenClawChecks.Until(() => restarted.PickerReady);
        var controls = Descendants(picker).ToArray();
        var providerBox = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Provider");
        var url = controls.OfType<TextBox>().Single(c => c.AccessibleName == "OpenClaw Gateway WebSocket URL");
        check("After restarting, opening Choose chat displays the latest OpenClaw URL and awaits a chat choice",
            url.Text == alternate.Url.AbsoluteUri && restarted.PickerScope.AgentId == "alpha" &&
            controls.OfType<ListBox>().Single().SelectedIndex == -1 && restarted.Settings.Scope == confirmed);
        providerBox.SelectedItem = restarted.Providers.OfType<HermesProvider>().Single();
        await OpenClawChecks.Until(() => restarted.PickerUsesHermes && !restarted.PickerBusy);
        var profiles = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Agent or profile");
        var chats = controls.OfType<ListBox>().Single();
        check("Switching to Hermes restores its URL and shows the first profile's chats awaiting explicit selection",
            url.Text == hermes.Url.AbsoluteUri && restarted.PickerReady && profiles.Items.Count == 2 && profiles.SelectedIndex == 0 &&
            profiles.SelectedItem is ProviderAgent { Id: "alpha" } && chats.Items.Count > 0 && chats.SelectedIndex == -1 &&
            !controls.OfType<Button>().Single(b => b.Text == "Save selected chat").Enabled && restarted.Settings.Scope == confirmed);
        providerBox.SelectedItem = restarted.Providers.OfType<OpenClawProvider>().Single();
        await OpenClawChecks.Until(() => restarted.PickerClaw != null && restarted.PickerReady);
        check("Switching back to OpenClaw restores its own URL", url.Text == alternate.Url.AbsoluteUri &&
            alternate.Count("chat.send") == 0 && hermes.Count("prompt.submit") == 0);
        picker.Close();
        await restarted.PrepareExitAsync();
    }

    internal static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

    sealed class PreviewForm(SetupController controller) : SetupForm(controller)
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
    }

    sealed class FakeBrowser : ISetupBrowser
    {
        public string State = "signIn", Path = "/";
        public string? Redirect;
        public bool Visible, Disposed, Draft;
        public ChatChoice[] Chats = [new(ChatId, "Test conversation")];
        public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
        public Task NavigateAsync(string url, CancellationToken token) { Path = Redirect ?? new Uri(url).AbsolutePath; return Task.CompletedTask; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot(State, Chats, Path, Draft));
        public void ShowSignIn() => Visible = true;
        public void HideSignIn() => Visible = false;
        public void Dispose() => Disposed = true;
    }
}
