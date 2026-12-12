using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;
using MenuItem = System.Windows.Controls.MenuItem;

internal static partial class LauncherChecks
{
    internal static async Task CheckHermesLauncherAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "hermes-launcher")).FullName;
        using var gateway = new HermesFixture(false, emptyAlpha: true) { RequireGrant = true, ProfileDefault = "high" };
        using var other = new HermesFixture(false) { RequireGrant = true };
        var access = new HermesAccess(root);
        string Link(HermesFixture server) => new Uri(server.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri;
        await access.RedeemAsync(other.Url, Link(other), default);
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        const string claw = "ws://localhost:9009/";
        store.Save(new() { LastHermesUrl = gateway.Url.AbsoluteUri, LastOpenClawUrl = claw, SaveHistoryEnabled = false });
        var browser = new LoginBrowser();
        var providers = new ProviderCatalog(new ChatGptProvider(browser, browser, () => browser), new HermesProvider(access));
        using var controller = new SetupController(providers, store, new ServiceCoordinator(providers, Path.Combine(root, "service.json")),
            new GameSessions(new Stage3SelfTest.FakeProcesses(), Path.Combine(root, "games.json")),
            new UserConversation(providers, TestProfile.Create(root)));
        using var windowShortcuts = new OverlayHotkeys();
        using var window = new LauncherForm(controller, () => { }, hotkeys: windowShortcuts);
        window.Show();
        var host = window.Controls.OfType<ElementHost>().Single();
        var view = (LauncherView)host.Child;
        var signOut = view.Gear.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Sign Out"));
        Task Ready() => Until(() => controller.PickerReady && view.NewChat.IsEnabled && Equals(view.Primary.Content, "FOX IT!"));
        Task SignedOut() => Until(() => controller.PickerSignInRequired && Equals(view.Primary.Content, "Sign in") && view.Primary.IsEnabled);
        Task Connected() => Until(() => Equals(view.Primary.Content, "Disconnect"));
        bool Locked() => !view.Provider.IsEnabled && !view.GatewayUrl.IsEnabled && !view.TestGateway.IsEnabled &&
            !view.GatewayAgents.IsEnabled && !view.GatewayLevels.IsEnabled && !view.Conversation.IsEnabled && !view.NewChat.IsEnabled;
        int logoutUpdates = 0;
        bool stayedLocked = true;
        controller.Changed += () =>
        {
            if (!controller.SigningOut) return;
            logoutUpdates++;
            stayedLocked &= Locked() && !signOut.IsEnabled && !view.GatewayUrl.Focus() && !view.GatewayAgents.Focus();
        };
        void SetUrl(Uri url) { view.GatewayUrl.Text = url.AbsoluteUri; Invoke(view.TestGateway); }
        void Logout() => signOut.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
        void Profile(string id) => view.GatewayAgents.SelectedItem = controller.PickerAgents.Single(a => a.Id == id);
        void Select(string id) => view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == id);
        async Task Login(Func<Form, CancellationToken, Task>? interact = null)
        {
            Invoke(view.Primary);
            await Until(() => Application.OpenForms.Cast<Form>().Any(f => f.Text.StartsWith("Sign in to Hermes")));
            var dialog = Application.OpenForms.Cast<Form>().Single(f => f.Text.StartsWith("Sign in to Hermes"));
            try
            {
                check("Hermes sign-in locks the launcher and retains Sign in", Locked() && Equals(view.Primary.Content, "Sign in") && !view.Primary.IsEnabled);
                check("Hermes card follows dashboard sign-in", view.CardState.Text == "Signing in…");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                if (gateway.Mode != "login-error")
                {
                    var dashboard = await HermesSignInDriver.WaitForDashboardAsync(dialog, gateway.Url, timeout.Token);
                    var headerHost = dialog.Controls.OfType<ElementHost>().Single(host => host.Child is ProviderSignInHeader);
                    var footerHost = dialog.Controls.OfType<ElementHost>().Single(host => host.Child is HermesLaunchLink);
                    var header = (ProviderSignInHeader)headerHost.Child;
                    check("One launcher click opens the scoped dashboard below the Hoodwin header",
                        dashboard.Visible && header.Fox.Source != null && header.ProviderTitle.Text == "Hermes sign in" &&
                        header.Site.Text == gateway.Url.AbsoluteUri.TrimEnd('/') &&
                        dashboard.Top == headerHost.Bottom && dashboard.Bottom == footerHost.Top);
                    if (interact == null) await HermesSignInDriver.SubmitFixtureFormAsync(dashboard);
                }
                if (interact != null) await interact(dialog, timeout.Token);
                while (dialog.Visible) await Task.Delay(20, timeout.Token);
            }
            finally { if (dialog.Visible) dialog.Close(); }
        }
        async Task Disconnect()
        {
            Invoke(view.Primary);
            await Ready();
            await Until(() => view.Primary.IsEnabled || view.Conversation.SelectedItem == null);
        }
        async Task Retest()
        {
            var previous = controller.HermesPicker;
            Invoke(view.TestGateway);
            await Until(() => controller.HermesPicker != previous && controller.PickerReady);
        }
        (Task entered, Action release) Hold(HermesFixture server, string method)
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.BeforeReply = name =>
            {
                if (name != method) return Task.CompletedTask;
                entered.TrySetResult();
                return release.Task;
            };
            return (entered.Task.WaitAsync(TimeSpan.FromSeconds(8)), () => { server.BeforeReply = null; release.TrySetResult(); });
        }

        using (var remote = new HermesSignInForm(new Uri("https://example.invalid/team/"), new(), access))
            check("A remote Hermes Webapp has no launch-link field",
                !remote.Controls.OfType<ElementHost>().Any(host => host.Child is HermesLaunchLink));

        await controller.StartAsync(browseOnly: true);
        view.Provider.SelectedIndex = 1;
        await SignedOut();
        check("Selecting Hermes tests the remembered address and distinguishes reachable signed-out Webapp",
            view.GatewayCard.IsVisible && view.GatewayUrl.Text == gateway.Url.AbsoluteUri && view.Status.Text.Contains("reachable") &&
            view.TestGateway.IsEnabled && !view.GatewayAgents.IsEnabled && !view.NewChat.IsEnabled && !signOut.IsEnabled);
        view.GatewayUrl.Text = "http://remote.invalid/";
        check("An edited Hermes address has no access result", view.CardState.Text == "Access not checked");
        Invoke(view.TestGateway);
        await Until(() => view.Status.Text.Contains("require HTTPS"));
        check("An invalid URL has its own recovery with no login or old selection", !view.Primary.IsEnabled && !view.Conversation.IsEnabled);
        SetUrl(new Uri("http://127.0.0.1:1/"));
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("Could not reach"));
        check("Hermes card reports an unreachable address", view.CardState.Text == "Access check failed");
        check("An unreachable gateway keeps Test and URL editable", view.TestGateway.IsEnabled && view.GatewayUrl.IsEnabled && !view.Primary.IsEnabled);

        var old = Hold(other, "profiles.list");
        SetUrl(other.Url);
        await old.entered;
        check("Hermes Test shows a pending access check", view.CardState.Text == "Checking access…");
        SetUrl(gateway.Url);
        old.release();
        await SignedOut();
        check("A delayed authorized address cannot restore its rows, login or saved URL over the new address",
            !view.NewChat.IsEnabled && !signOut.IsEnabled && controller.PickerScope.AccountOrEndpoint == gateway.Url.AbsoluteUri &&
            store.Load().LastHermesUrl == gateway.Url.AbsoluteUri && store.Load().LastOpenClawUrl == claw);

        await Login(async (dialog, token) =>
        {
            var dashboard = await HermesSignInDriver.WaitForDashboardAsync(dialog, gateway.Url, token);
            await HermesSignInDriver.CaptureAsync(dialog, dashboard, Path.Combine(root, "hermes-sign-in.png"));
            var feedback = HermesSignInDriver.Feedback(dialog);
            gateway.Mode = "wrong-password";
            await dashboard.CoreWebView2.ExecuteScriptAsync("document.getElementById('fixture-login').dataset.editing = 'yes'");
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                await dashboard.CoreWebView2.ExecuteScriptAsync("void fetch('/lab/auth/fixture-login', {method:'POST'})");
                await Until(() => gateway.RejectedLogins == attempt && feedback.IsVisible && feedback.Message.Text.Contains("username and password"));
                check("A rejected credential POST leaves the same editable form open",
                    dialog.Visible && dashboard.Enabled && controller.SigningIn && gateway.BrowserLogins == 0 &&
                    await dashboard.CoreWebView2.ExecuteScriptAsync("document.getElementById('fixture-login').dataset.editing === 'yes'") == "true");
            }
            await HermesSignInDriver.CaptureAsync(dialog, dashboard, Path.Combine(root, "hermes-sign-in-retry.png"));
            var header = dialog.Controls.OfType<ElementHost>().Select(host => host.Child).OfType<ProviderSignInHeader>().Single();
            header.CloseButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        });
        await SignedOut();
        check("Dismissing the dashboard allows retry without granting access",
            gateway.BrowserLogins == 0 && !controller.PickerReady && view.GatewayUrl.IsEnabled);
        gateway.Mode = "normal";
        var listsBeforeLogin = gateway.Count("profiles.list");
        await Login(async (dialog, token) =>
        {
            HermesSignInDriver.UseLink(dialog, "invalid link");
            var feedback = HermesSignInDriver.Feedback(dialog);
            await Until(() => feedback.IsVisible && feedback.Message.Text.Contains("Could not redeem"));
            check("A rejected link keeps the selected Webapp available for another link", dialog.Visible && controller.SigningIn);
            HermesSignInDriver.UseLink(dialog, Link(gateway));
        });
        await Ready();
        check("First accessible empty profile can stage creation with its reported default",
            view.GatewayAgents.SelectedItem is ProviderAgent { Id: "alpha" } && view.Conversation.Items.Count == 0 &&
            Equals(view.GatewayLevels.SelectedItem, "Profile default (high)") && !view.Primary.IsEnabled && signOut.IsEnabled &&
            gateway.Launches == 1 && gateway.Count("profiles.list") == listsBeforeLogin + 1 && gateway.Count("prompt.submit") == 0);
#if HOODWIN_LOCALIZATION
        await CheckGatewayCardLanguagesAsync(window, view, root, () => gateway.Requests.Count, check);
#endif
        Logout();
        await SignedOut();
        check("Sign Out before FOX IT! clears only the selected grant", !signOut.IsEnabled && gateway.Count("prompt.submit") == 0);
        SetUrl(other.Url);
        await Ready();
        check("A separately authorized gateway retains its sign-in after the other endpoint signs out", view.Conversation.Items.Count > 0 && other.Launches == 1);
        SetUrl(gateway.Url);
        await SignedOut();
        gateway.Mode = "login-error";
        listsBeforeLogin = gateway.Count("profiles.list");
        await Login(async (dialog, token) =>
        {
            var feedback = HermesSignInDriver.Feedback(dialog);
            await Until(() => feedback.IsVisible && feedback.Message.Text.Contains("503"));
            check("A dashboard load failure offers a reload in the same window", dialog.Visible && feedback.Retry.IsEnabled);
            Task RetryDashboard()
            {
                Invoke(feedback.Retry);
                return Task.CompletedTask;
            }
            gateway.Mode = "access-denied";
            var dashboard = await HermesSignInDriver.WaitForDashboardNavigationAsync(dialog, gateway.Url, RetryDashboard, token);
            await HermesSignInDriver.WaitForDashboardNavigationAsync(dialog, gateway.Url,
                () => HermesSignInDriver.SubmitFixtureFormAsync(dashboard), token);
            await Until(() => feedback.Message.Text.Contains("denied access"));
            dashboard.CoreWebView2.Navigate(new Uri(gateway.Url, "hoodwin-signin-complete").AbsoluteUri);
            await Until(() => feedback.Message.Text.Contains("could not confirm") && dashboard.Enabled);
            check("A return to the callback without a session stays in the same sign-in window",
                dialog.Visible && controller.SigningIn && gateway.BrowserLogins == 0);
            gateway.Mode = "normal";
            dashboard = await HermesSignInDriver.WaitForDashboardNavigationAsync(dialog, gateway.Url, RetryDashboard, token);
            await HermesSignInDriver.SubmitFixtureFormAsync(dashboard);
        });
        await Ready();
        check("The dashboard login refreshes the endpoint once with its rotated cookie", gateway.BrowserLogins == 1 &&
            gateway.CookieRotations > 0 && gateway.Count("profiles.list") == listsBeforeLogin + 1 && gateway.Count("prompt.submit") == 0);

        using (var bitmap = new Bitmap(12, 9))
        using (var encoded = new MemoryStream())
        using (var mediaAccess = new HermesAccess(root, gateway.Handler()))
        {
            bitmap.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
            gateway.MediaPng = encoded.ToArray();
            ResponseContent? final = null;
            await HermesResponseImages.PublishAsync("MEDIA:" + HermesFixture.MediaPath, mediaAccess, gateway.Url, content => final = content, default);
            check("the saved WebView login reads protected gateway media without another sign-in",
                gateway.MediaReads.SequenceEqual([HermesFixture.MediaPath]) && gateway.BrowserLogins == 1 &&
                final is { Text: "", GenerationComplete: true, Images: [{ State: "ready", Width: 12, Height: 9 }] });
            await HermesResponseImages.PublishAsync("MEDIA:/profile.png\nMEDIA:/expired.png\nMEDIA:/large-error.png",
                mediaAccess, gateway.Url, content => final = content, default);
            check("the signed-in WebView delivers the server detail or the status if the error body exceeds its limit",
                final?.Images.Select(i => i.UnavailableReason).SequenceEqual(["Image unavailable · Hermes HTTP 403 · Path outside media roots",
                    "Image unavailable · Hermes HTTP 404 · This attachment has expired", "Image unavailable · Hermes HTTP 403"]) == true &&
                gateway.BrowserLogins == 1);
            var failed = final!.Images[0];
            var images = new ResponseImagesView(300);
            var unavailable = new ResponseImage(failed.Id, failed.State) { UnavailableReason = failed.UnavailableReason };
            using var imageBuffer = new HistoryBuffer(Path.Combine(root, "unavailable-slot"));
            imageBuffer.Add(new("failed-image", "fixture", "") { ResponseImages = [unavailable], Complete = true });
            images.Present([unavailable], imageBuffer.Images, "Hermes");
            images.Measure(new System.Windows.Size(120, double.PositiveInfinity));
            images.Arrange(new System.Windows.Rect(images.DesiredSize));
            var slot = images.Children.OfType<HistoryImageSlot>().Single();
            var panel = ((System.Windows.Controls.Grid)slot.Child).Children.OfType<System.Windows.Controls.StackPanel>().Single();
            var caption = panel.Children.OfType<System.Windows.Controls.TextBlock>().Single();
            check("a narrow chat slot wraps and displays the full server detail",
                caption.Text == "Image unavailable · Hermes HTTP 403 · Path outside media roots" &&
                caption.ActualHeight > 34 && slot.ActualHeight >= caption.ActualHeight);
            images.Clear();
        }

        check("Hermes reads public model capabilities without sending the dashboard credentials",
            gateway.PublicModelReads > 0 && gateway.SignedInModelReads == 0);
        gateway.Mode = "missing-model-info";
        await Retest();
        Toggle(view.NewChat);
        check("An unknown profile capability allows creation with the inherited reasoning",
            Equals(view.GatewayLevels.SelectedItem, "Support unknown") && !view.GatewayLevels.IsEnabled && view.Primary.IsEnabled);
        gateway.Mode = "protected-model-info";
        await Retest();
        check("Testing the same Webapp recovers protected model metadata without a second dashboard login",
            gateway.SignedInModelReads > 0 && gateway.BrowserLogins == 1 && view.GatewayLevels.IsEnabled &&
            Equals(view.GatewayLevels.SelectedItem, "Profile default (high)") && gateway.Count("config.set") == 0);
        gateway.Mode = "normal";
        var early = Hold(gateway, "runtime.describe");
        if (view.NewChat.IsChecked != true) Toggle(view.NewChat);
        Invoke(view.Primary);
        await early.entered;
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection || !controller.ConnectingFromLauncher);
        early.release();
        await Ready();
        check("Cancel before dispatch creates no Hermes session", gateway.Count("session.create") == 0 && gateway.Count("prompt.submit") == 0);
        if (view.NewChat.IsChecked != true) Toggle(view.NewChat);
        var creation = Hold(gateway, "session.create");
        view.GatewayLevels.SelectedItem = "low";
        Invoke(view.Primary);
        await creation.entered;
        check("In-flight creation locks endpoint, profile, effort and chat and offers Cancel", Locked() && Equals(view.Primary.Content, "Cancel"));
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection);
        check("Cancellation waits for the single dispatched creation", Locked() && !view.Primary.IsEnabled && gateway.Count("session.create") == 1);
        creation.release();
        await Ready();
        await Until(() => view.Primary.IsEnabled);
        var created = store.Load().ConversationId!;
        check("Confirmed cancellation selects the persistent ID and finishes ready without a prompt",
            view.Conversation.SelectedItem is ChatChoice choice && choice.Id == created && view.NewChat.IsChecked == false &&
            gateway.Level("alpha", created) == "low" && gateway.Count("prompt.submit") == 0 &&
            view.Status.Text == "Ready to connect" && view.Signal.Fill == Brushes.LightGreen);
        var handshake = Hold(gateway, "prompt.submit");
        Invoke(view.Primary);
        await handshake.entered;
        check("Hermes card waits for the handshake identity", view.CardState.Text == "Connecting");
        check("Retry handshakes the created chat and permits Attach after verified access", Locked() && controller.CanAttach && gateway.Count("session.create") == 1);
        handshake.release();
        await Connected();
        check("Connected Hermes shows its endpoint, profile, chat, reasoning and shared orange Disconnect",
            Locked() && signOut.IsEnabled && view.Status.Text == "Connected to Hermes" && view.GatewayUrl.Text == gateway.Url.AbsoluteUri &&
            view.GatewayAgents.SelectedItem is ProviderAgent { Id: "alpha" } && Equals(view.GatewayLevels.SelectedItem, "low") &&
            view.Conversation.SelectedItem is ChatChoice c && c.Id == created && view.Primary.Background is LinearGradientBrush && LauncherFits(view, view));
        Capture(view, root, "connected");
        check("Hermes card shows the selected chat's verified name", view.CardState.Text == "Assistant · Fixture Hermes");
        await Disconnect();
        check("Hermes Disconnect clears the assistant name", view.CardState.Text == "Signed in");
        check("Disconnect retains login, selection and editing with green Ready to connect", view.TestGateway.IsEnabled && view.GatewayAgents.IsEnabled &&
            view.Primary.IsEnabled && signOut.IsEnabled && view.Signal.Fill == Brushes.LightGreen && view.Status.Text == "Ready to connect");
        view.GatewayUrl.Focus();
        check("Keyboard focus moves from the URL to Test", view.GatewayUrl.IsKeyboardFocused &&
            view.GatewayUrl.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next)) &&
            view.TestGateway.IsKeyboardFocused);
        Logout();
        await SignedOut();
        check("Sign Out after Disconnect clears the WebView login and retains the destination", store.Load().ConversationId == created && !view.NewChat.IsEnabled);
        check("Hermes Sign Out returns the card to authentication", view.CardState.Text == "Authentication required");
        await Login();
        await Ready();
        Profile("beta");
        await Until(() => controller.PickerReady && controller.PickerScope.AgentId == "beta");
        var resumesBeforeBrowsing = gateway.Count("session.resume");
        var promptsBeforeBrowsing = gateway.Count("prompt.submit");
        gateway.SetLevel("beta", "cli", "low");
        Select("cli");
        await Until(() => Equals(view.GatewayLevels.SelectedItem, "low"));
        view.GatewayLevels.SelectedItem = "high";
        gateway.Mode = "missing-row-info";
        Select("bot");
        await Until(() => view.Primary.IsEnabled && Equals(view.GatewayLevels.SelectedItem, "Unavailable"));
        check("An inaccessible Hermes row level permits the chat and keeps new-chat reasoning available",
            !view.GatewayLevels.IsEnabled && view.NewChat.IsEnabled);
        Toggle(view.NewChat);
        check("A new Hermes chat can still use the profile default when the selected row has no metadata",
            view.GatewayLevels.IsEnabled && Equals(view.GatewayLevels.SelectedItem, "Profile default (high)") && view.Primary.IsEnabled);
        Toggle(view.NewChat);
        gateway.Mode = "missing-level";
        Select("gui");
        await Until(() => view.Primary.IsEnabled && Equals(view.GatewayLevels.SelectedItem, "Unavailable"));
        check("A session with no native reasoning value keeps an unavailable row field", !view.GatewayLevels.IsEnabled);
        gateway.Mode = "normal";
        Select("cli");
        await Until(() => Equals(view.GatewayLevels.SelectedItem, "low"));
        check("Browsing Hermes sessions discards the previous row edit and only reads metadata",
            gateway.Count("session.resume") == resumesBeforeBrowsing && gateway.Count("prompt.submit") == promptsBeforeBrowsing &&
            gateway.Count("config.set") == 0);
        Select("gui");
        await Until(() => view.GatewayLevels.IsEnabled && Equals(view.GatewayLevels.SelectedItem, "medium"));
        view.GatewayLevels.SelectedItem = "high";
        Toggle(view.NewChat);
        check("Staging a new chat shows its profile default independently of the selected chat", Equals(view.GatewayLevels.SelectedItem, "Profile default (high)"));
        Toggle(view.NewChat);
        check("Leaving new-chat mode restores the existing chat's staged effort", Equals(view.GatewayLevels.SelectedItem, "high") && gateway.Count("config.set") == 0);
        check("Selecting a different Hermes profile and chat shows only its access state", view.CardState.Text == "Signed in");
        gateway.AssistantNames[("beta", "gui")] = "Nova";
        var secondHandshake = Hold(gateway, "prompt.submit");
        Invoke(view.Primary);
        await secondHandshake.entered;
        check("The new Hermes chat hides the previous name during its handshake", view.CardState.Text == "Connecting");
        secondHandshake.release();
        await Connected();
        check("The new Hermes chat shows its own handshake name", view.CardState.Text == "Assistant · Nova");
        check("Connecting an existing chat applies its staged level exactly once", gateway.Count("config.set") == 1 &&
            gateway.Level("beta", "gui") == "high" && gateway.Level("beta", "cli") == "low" &&
            store.Load().ConversationId == "gui" && !controller.CanEditDestination);
        Logout();
        await SignedOut();
        check("Sign Out while connected disconnects first and clears that origin", !controller.LauncherConnected && !controller.CanAttach &&
            controller.State == ConnectionState.Disconnected && view.GatewayUrl.IsEnabled && store.Load().ConversationId == "gui");
        check("The provider, endpoint, Test, profile, reasoning and chat stay locked across every logout transition",
            logoutUpdates > 0 && stayedLocked && view.Provider.IsEnabled);
        SetUrl(other.Url);
        await Ready();
        Select("gui");
        await Until(() => view.Primary.IsEnabled);
        other.GrantExpired = true;
        Invoke(view.Primary);
        await SignedOut();
        check("FOX IT! rechecks an expired grant before any handshake and returns to Sign in", !view.NewChat.IsEnabled &&
            !view.GatewayLevels.IsEnabled && !signOut.IsEnabled && other.Count("prompt.submit") == 0);
        other.GrantExpired = false;
        other.Mode = "no-profiles";
        Invoke(view.TestGateway);
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("no accessible profiles"));
        check("An authorized Webapp without accessible profiles permits sign-out and address recovery",
            signOut.IsEnabled && view.TestGateway.IsEnabled && !view.Primary.IsEnabled && !view.NewChat.IsEnabled);
        other.Mode = "no-effort";
        Invoke(view.TestGateway);
        await Ready();
        Select("gui");
        await Until(() => view.Primary.IsEnabled);
        check("Missing reasoning support leaves an existing chat usable", !view.GatewayLevels.IsEnabled && Equals(view.GatewayLevels.SelectedItem, "Unavailable"));
        Toggle(view.NewChat);
        check("New-chat mode disables the existing list and permits default creation with unavailable reasoning",
            !view.Conversation.IsEnabled && view.Primary.IsEnabled && !view.GatewayLevels.IsEnabled);
        Invoke(view.Primary);
        await Connected();
        var newId = store.Load().ConversationId;
        check("Manual new chat inherits reasoning, persists, and receives one introduction followed by one handshake",
            newId != null && newId != "gui" && view.Conversation.SelectedItem is ChatChoice newRow && newRow.Id == newId &&
            other.Count("session.create") == 1 && other.Requests.Single(r => r.Method == "session.create").Args.Field("reasoning") == null &&
            other.Requests.Where(r => r.Method == "prompt.submit").Select(r => r.Args.Field("text")).ToArray() is
                [HermesFixture.ExpectedIntroduction, { } verify] && verify.StartsWith("[Hoodwin service "));
        check("The Hermes launcher shows the permanent session ID while the native title is pending",
            view.Conversation.SelectedItem is ChatChoice pending && pending.Title == newId && store.Load().ConversationTitlePending);
        const string nativeTitle = "First fox chat";
        var titleProfile = store.Load().Scope.AgentId;
        await other.PublishOnResumedSocket("session.info", newId!,
            new { profile_id = "/profiles/" + titleProfile, profile_name = titleProfile, title = nativeTitle });
        await controller.ActiveHermes!.InspectReasoningAsync(newId!, default);
        await controller.MonitorAsync();
        check("The late Hermes title reaches the launcher and disk without another prompt",
            view.Conversation.SelectedItem is ChatChoice titled && titled.Id == newId && titled.Title == nativeTitle &&
            store.Load() is { ConversationTitle: nativeTitle, ConversationTitlePending: false } && other.Count("prompt.submit") == 2);
        await Disconnect();
        Toggle(view.NewChat);
        other.Mode = "lost-create";
        await Until(() => view.NewChat.IsChecked == true && view.Primary.IsEnabled);
        Invoke(view.Primary);
        await Until(() => controller.PickerReady && view.Status.Text.Contains("not confirmed"));
        check("A lost creation receipt offers recovery without silently retrying", view.NewChat.IsChecked == false && other.Count("session.create") == 2);
        other.Mode = "partial-create";
        Toggle(view.NewChat);
        await Until(() => view.NewChat.IsChecked == true && view.Primary.IsEnabled);
        Invoke(view.Primary);
        await Until(() => controller.PickerReady && view.Status.Text.Contains("Reported ID: local-"));
        check("An incomplete creation receipt retains its candidate ID for recovery and sends no handshake",
            view.NewChat.IsChecked == false && other.Count("session.create") == 3 && other.Count("prompt.submit") == 2);
        other.Mode = "incompatible";
        Invoke(view.TestGateway);
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("lacks"));
        window.Size = window.MinimumSize;
        view.UpdateLayout();
        check("A wrapped Hermes error fits at the native minimum", view.Status.ActualHeight > view.Status.FontSize * 2 && LauncherFits(view, view));
        Capture(view, root, "minimum-error");
        host.Child = null;
        var scaled = new System.Windows.Controls.Grid();
        scaled.Children.Add(view);
        host.Child = scaled;
        foreach (var factor in new[] { 1.25, 1.5, 2.0 })
        {
            view.LayoutTransform = new ScaleTransform(factor, factor);
            check($"Hermes error and footer fit at {factor:P0} without scrolling", LauncherFits(view, scaled));
        }
        await controller.PrepareExitAsync();
    }
}
