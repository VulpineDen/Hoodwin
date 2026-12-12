using System.Windows.Media;
using System.Text.Json;
using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

internal static partial class LauncherChecks
{
    internal static async Task CheckClawLauncherAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "openclaw-launcher")).FullName;
        using var gateway = new OpenClawFixture { Mode = "denied" };
        using var other = new OpenClawFixture();
        const string hermes = "http://localhost:9009/";
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { LastOpenClawUrl = gateway.Url.AbsoluteUri, LastHermesUrl = hermes, SaveHistoryEnabled = false });
        var browser = new LoginBrowser();
        var providers = new ProviderCatalog(new ChatGptProvider(browser, browser, () => browser), new OpenClawProvider(new(root)));
        using var controller = new SetupController(providers, store, new ServiceCoordinator(providers, Path.Combine(root, "service.json")),
            new GameSessions(new Stage3SelfTest.FakeProcesses(), Path.Combine(root, "games.json")),
            new UserConversation(providers, TestProfile.Create(root)));
        using var windowShortcuts = new OverlayHotkeys();
        using var window = new LauncherForm(controller, () => { }, hotkeys: windowShortcuts);
        window.Show();
        var host = window.Controls.OfType<ElementHost>().Single();
        var view = (LauncherView)host.Child;
        void SetUrl(string address) { view.GatewayUrl.Text = address; Invoke(view.TestGateway); }
        bool Locked() => !view.Provider.IsEnabled && !view.GatewayUrl.IsEnabled && !view.TestGateway.IsEnabled &&
            !view.GatewayAgents.IsEnabled && !view.GatewayLevels.IsEnabled && !view.Conversation.IsEnabled && !view.NewChat.IsEnabled;
        Task Ready() => Until(() => controller.PickerReady && !controller.ConnectingFromLauncher && view.Conversation.IsEnabled);
        Task Connected() => Until(() => Equals(view.Primary.Content, "Disconnect") && view.Primary.IsEnabled);
        async Task Retest()
        {
            var before = controller.PickerClaw;
            Invoke(view.TestGateway);
            await Until(() => controller.PickerClaw != before && controller.PickerReady);
        }
        Task SignedOut() => Until(() => controller.PickerSignInRequired && Equals(view.Primary.Content, "Sign in") && view.Primary.IsEnabled);
        void Select(string key) => view.Conversation.SelectedItem = controller.PickerChats.Single(row => row.Id == key);
        void Agent(string id) => view.GatewayAgents.SelectedItem = controller.PickerAgents.Single(agent => agent.Id == id);
        async Task Disconnect()
        {
            Invoke(view.Primary);
            await Ready();
            await Until(() => view.SignOutItem.IsEnabled && Equals(view.Primary.Content, "FOX IT!"));
        }
        async Task<Form> Login()
        {
            Invoke(view.Primary);
            await Until(() => Application.OpenForms.OfType<OpenClawSignInForm>().Any());
            return Application.OpenForms.OfType<OpenClawSignInForm>().Single();
        }
        static OpenClawSignInView Fields(Form login) => (OpenClawSignInView)login.Controls.OfType<ElementHost>().Single().Child;
        static (Task Entered, Action Release) Hold(OpenClawFixture server, string method)
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.BeforeReply = call =>
            {
                if (call != method) return Task.CompletedTask;
                entered.TrySetResult();
                return release.Task;
            };
            return (entered.Task.WaitAsync(TimeSpan.FromSeconds(8)), () => { server.BeforeReply = null; release.TrySetResult(); });
        }

        await controller.StartAsync(browseOnly: true);
        view.Provider.SelectedIndex = 1;
        await SignedOut();
        check("OpenClaw automatically tests its remembered endpoint and displays the official icon and gateway card",
            view.CardState.Text == "Authentication required" &&
            view.Provider.SelectedItem is ProviderRow { Name: "OpenClaw", Icon.PixelWidth: > 0 } &&
            view.GatewayCard.IsVisible && view.GatewayUrl.Text == gateway.Url.AbsoluteUri && view.Status.Text.Contains("access denied") &&
            !view.NewChat.IsEnabled && !view.GatewayAgents.IsEnabled && gateway.Count("connect") == 1);
#if HOODWIN_LOCALIZATION
        await CheckGatewayCardLanguagesAsync(window, view, root, () => gateway.Calls.Count, check);
#endif
        foreach (var address in new[] { "https://localhost/", "ws://remote.invalid/" })
        {
            view.GatewayUrl.Text = address;
            check("An edited OpenClaw address has no access result", view.CardState.Text == "Access not checked");
            Invoke(view.TestGateway);
            await Until(() => view.Status.Text.Contains("require wss"));
            check("Test rejects " + address + " locally", gateway.Count("connect") == 1 && !view.Primary.IsEnabled);
        }
        SetUrl("ws://127.0.0.1:1/");
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("Could not reach"));
        check("OpenClaw card reports an unreachable address", view.CardState.Text == "Access check failed");
        check("An unreachable Gateway leaves the address and Test available", view.GatewayUrl.IsEnabled && view.TestGateway.IsEnabled);
        var old = Hold(other, "agents.list");
        SetUrl(other.Url.AbsoluteUri);
        await old.Entered;
        check("OpenClaw Test shows a pending access check", view.CardState.Text == "Checking access…");
        SetUrl(gateway.Url.AbsoluteUri);
        old.Release();
        await SignedOut();
        check("A delayed catalog cannot unlock the edited address or replace either remembered provider address",
            !view.Conversation.IsEnabled && store.Load().LastOpenClawUrl == gateway.Url.AbsoluteUri && store.Load().LastHermesUrl == hermes);
        var work = Screen.FromControl(window).WorkingArea;
        window.Location = new Point(work.Left + 21, work.Top + 19);
        var login = await Login();
        var fields = Fields(login);
        check("OpenClaw card follows sign-in progress", view.CardState.Text == "Signing in…");
        check("Sign-in is centered on the off-center launcher and shows the Gateway and mascot",
            login.Owner == window && Math.Abs(login.Left + login.Width / 2 - window.Left - window.Width / 2) <= 1 &&
            Math.Abs(login.Top + login.Height / 2 - window.Top - window.Height / 2) <= 1 &&
            fields.Header.Site.Text == gateway.Url.AbsoluteUri && fields.Mascot.Source != null);
        check("Sign-in locks the launcher and has two masked fields plus Sign in and Cancel",
            Locked() && Equals(view.Primary.Content, "Sign in") && !view.Primary.IsEnabled &&
            fields.Token.IsVisible && fields.Password.IsVisible && !fields.Submit.IsEnabled &&
            Visuals<System.Windows.Controls.Button>(fields).Where(b => b.IsVisible).Select(b => b.Content).SequenceEqual(["Sign in", "Cancel"]));
        Capture(fields, root, "sign-in");
        fields.Token.Password = "secret-for-this-gateway";
        fields.Password.Password = "unused-password";
        var beforeDenied = gateway.Count("connect");
        Invoke(fields.Submit);
        await Until(() => fields.Submit.IsEnabled && fields.Status.Text.Contains("Access denied"));
        var denied = gateway.Calls.Last(c => c.Method == "connect").Args.Member("auth");
        check("A denied token stays in the same window and never tries the second field",
            login.Visible && controller.SigningIn && gateway.Count("connect") == beforeDenied + 1 &&
            denied.Field("token") == "secret-for-this-gateway" && denied.EnumerateObject().Count() == 1 &&
            new OpenClawAccess(root).MediaCredential(gateway.Url) == null);
        var blockedCheck = Hold(gateway, "connect");
        Invoke(fields.Submit);
        await blockedCheck.Entered;
        check("Cancel remains available while checking and prevents duplicate submissions", fields.Cancel.IsEnabled && !fields.Submit.IsEnabled);
        Invoke(fields.Cancel);
        await SignedOut();
        blockedCheck.Release();
        check("Cancelling a check returns unsigned to the launcher", !login.Visible && !view.SignOutItem.IsEnabled && view.Provider.IsEnabled);
        login = await Login();
        fields = Fields(login);
        fields.Token.Password = "incorrect-token";
        Invoke(fields.Submit);
        await Until(() => fields.Submit.IsEnabled && fields.Status.Text.Contains("Access denied"));
        gateway.Mode = "needs-pair";
        fields.Token.Password = " ";
        fields.Password.Password = "secret-for-this-gateway";
        Invoke(fields.Submit);
        await Until(() => fields.Submit.IsEnabled && fields.Status.Text.Contains("Approve the Hoodwin device"));
        var unpaired = gateway.Calls.Last(c => c.Method == "connect").Args;
        check("Pairing remains in the same window and identifies external device approval", Locked() && controller.SigningIn &&
            fields.Status.Text.Contains("Sign in again") && fields.Token.Password.Length == 0 && fields.Password.Password.Length == 0 &&
            unpaired.Member("auth").Field("password") == "secret-for-this-gateway");
        Capture(fields, root, "sign-in-pairing");
        var pendingChecks = gateway.Count("connect");
        Invoke(fields.Submit);
        await Until(() => gateway.Count("connect") == pendingChecks + 1 && fields.Submit.IsEnabled);
        check("Sign in can recheck pending approval without retyping the password", login.Visible &&
            gateway.Calls.Last(c => c.Method == "connect").Args.Member("auth").Field("password") == "secret-for-this-gateway");
        gateway.Mode = "";
        Invoke(fields.Submit);
        await Ready();
        var approved = gateway.Calls.Last(c => c.Method == "connect").Args;
        check("After a denial the same window accepts a corrected credential and loads sessions after device approval",
            !login.Visible && view.GatewayAgents.SelectedItem is ProviderAgent { Id: "alpha" } && view.Conversation.SelectedItem == null &&
            approved.Member("device").Field("id") == unpaired.Member("device").Field("id") && gateway.Count("chat.send") == 0 &&
            approved.Member("auth").Field("password") == "secret-for-this-gateway" && approved.Member("auth").EnumerateObject().Count() == 1 &&
            new OpenClawAccess(root).MediaCredential(gateway.Url) == "fixture-grant");
        SetUrl(other.Url.AbsoluteUri);
        await Ready();
        check("Separate endpoints use separate device identities and credentials", other.Calls.First(c => c.Method == "connect").Args is var initial &&
            initial.Member("auth").ValueKind == System.Text.Json.JsonValueKind.Undefined && initial.Member("device").Field("id") != approved.Member("device").Field("id"));
        var peerDials = other.Count("connect");
        check("Authorized OpenClaw permits gear sign-out before any chat is selected", view.SignOutItem.IsEnabled);
        Choose(view.SignOutItem);
        await SignedOut();
        check("The signed-out gateway disables session, agent, reasoning and Sign Out", !view.SignOutItem.IsEnabled &&
            !view.GatewayAgents.IsEnabled && !view.GatewayLevels.IsEnabled && !view.Conversation.IsEnabled && view.Provider.IsEnabled);
        view.Provider.SelectedIndex = 0;
        await Until(() => controller.PickerScope.ProviderId == ChatGptProvider.SignedInAccount.ProviderId && controller.PickerSignInRequired);
        view.Provider.SelectedIndex = 1;
        await SignedOut();
        check("Returning to a trusted but signed-out Gateway does not acquire a fresh grant", other.Count("connect") == peerDials &&
            !view.SignOutItem.IsEnabled && !view.NewChat.IsEnabled);
        var reconnectPeer = await Login();
        Invoke(Fields(reconnectPeer).Submit);
        await Ready();
        check("Explicit sign-in can reuse the same device without the retired grant", other.Count("connect") == peerDials + 1 &&
            other.Calls.Last(c => c.Method == "connect").Args.Member("auth").ValueKind == System.Text.Json.JsonValueKind.Undefined);
        SetUrl(gateway.Url.AbsoluteUri);
        await Ready();
        check("Signing out of the other endpoint preserves the first Gateway grant", view.SignOutItem.IsEnabled &&
            gateway.Calls.Last(c => c.Method == "connect").Args.Member("auth").Field("deviceToken") == "fixture-grant");
        Select("global");
        Agent("beta");
        await Ready();
        check("Switching agents clears a namesake session with the same key", view.Conversation.SelectedItem == null && !view.Primary.IsEnabled);
        Select("global");
        view.GatewayLevels.SelectedItem = "session-only";
        Toggle(view.NewChat);
        check("New-chat mode offers the agent levels and disables session selection", !view.Conversation.IsEnabled &&
            !view.GatewayLevels.Items.Contains("session-only") && Equals(view.GatewayLevels.SelectedItem, "Agent default (low)"));
        Toggle(view.NewChat);
        check("Leaving new-chat mode restores the selected session and staged effort without a mutation",
            view.Conversation.SelectedItem is ChatChoice { BackingSessionId: "physical-b" } && Equals(view.GatewayLevels.SelectedItem, "session-only") &&
            gateway.Count("sessions.patch") == 0 && gateway.Count("sessions.create") == 0 && gateway.Count("chat.send") == 0);
        Invoke(view.Primary);
        await Connected();
        var patch = gateway.Calls.Single(c => c.Method == "sessions.patch").Args;
        check("A manual handshake verifies the selected physical session, applies one staged edit and shows Disconnect",
            Locked() && !controller.CanEditDestination && view.Status.Text == "Connected to OpenClaw" && view.Primary.Background is LinearGradientBrush &&
            Equals(view.GatewayLevels.SelectedItem, "session-only") && view.GatewayAgents.SelectedItem is ProviderAgent { Id: "beta" } &&
            patch.Field("thinkingLevel") == "session-only" && patch.Field("expectedSessionId") == "physical-b" &&
            patch.Member("model").ValueKind == JsonValueKind.Undefined && gateway.Count("chat.send") == 1 &&
            store.Load().OpenClawSessionId == "physical-b" && LauncherFits(view, view));
        Capture(view, root, "connected");
        check("OpenClaw card shows the verified session name", view.CardState.Text == "Assistant · Fixture Claw");
        await Disconnect();
        check("OpenClaw Disconnect clears the assistant name", view.CardState.Text == "Signed in");
        check("Disconnect restores its exact session and green readiness", view.Status.Text == "Ready to connect" &&
            view.Signal.Fill == System.Windows.Media.Brushes.LightGreen && view.Primary.IsEnabled && view.TestGateway.IsEnabled && gateway.ReturningDevices > 0);
        view.GatewayUrl.Focus();
        check("Keyboard navigation reaches Test from the URL", view.GatewayUrl.IsKeyboardFocused &&
            view.GatewayUrl.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next)) && view.TestGateway.IsKeyboardFocused);

        gateway.Sessions[("beta", "global")] = "replacement";
        Invoke(view.Primary);
        await Until(() => controller.PickerReady && view.Status.Text.Contains("changed or is unavailable"));
        check("A replaced physical session requires a fresh explicit selection without a handshake or edit",
            view.Conversation.SelectedItem == null && !view.Primary.IsEnabled && gateway.Count("chat.send") == 1 && gateway.Count("sessions.patch") == 1);
        Select("global");
        Toggle(view.NewChat);
        gateway.Mode = "read-only";
        await Retest();
        check("Read-only access has a distinct permission status and no connect or create action",
            view.CardState.Text == "Signed in" &&
            view.Status.Text.Contains("read-only") && view.Conversation.IsEnabled && view.NewChat.IsChecked == false && !view.Primary.IsEnabled &&
            !view.NewChat.IsEnabled && !view.GatewayLevels.IsEnabled && view.TestGateway.IsEnabled);
        gateway.Mode = "session-writer";
        await Retest();
        Select("global");
        check("A session writer can connect without edit or creation rights", view.Primary.IsEnabled && !view.NewChat.IsEnabled && !view.GatewayLevels.IsEnabled);
        gateway.Mode = "no-edit";
        await Retest();
        check("Unavailable patch method blocks only existing session reasoning edits", !view.GatewayLevels.IsEnabled && view.NewChat.IsEnabled && view.Primary.IsEnabled);
        gateway.Mode = "no-create";
        await Retest();
        check("Unavailable creation method preserves existing session edits", view.GatewayLevels.IsEnabled && !view.NewChat.IsEnabled && view.Primary.IsEnabled);
        gateway.Mode = "no-reasoning";
        await Retest();
        check("A model without advertised levels can use its existing session", !view.GatewayLevels.IsEnabled && view.Primary.IsEnabled);
        gateway.Mode = "limited-list";
        Invoke(view.TestGateway);
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("Cannot read sessions"));
        check("Limited session-list access preserves agent selection and prevents connecting to stale rows",
            view.GatewayAgents.IsEnabled && !view.Conversation.IsEnabled && !view.Primary.IsEnabled);
        Agent("gamma");
        await Ready();
        gateway.Mode = "";
        check("An empty agent can stage a new session", !view.Primary.IsEnabled && view.NewChat.IsEnabled && !view.Conversation.HasItems);
        Toggle(view.NewChat);
        view.GatewayLevels.SelectedItem = "high";
        var early = Hold(gateway, "agents.list");
        Invoke(view.Primary);
        await early.Entered;
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection || !controller.ConnectingFromLauncher);
        early.Release();
        await Until(() => controller.PickerReady && view.NewChat.IsEnabled);
        check("Cancel during new-session reasoning validation dispatches no creation", gateway.Count("sessions.create") == 0);
        if (view.NewChat.IsChecked != true) Toggle(view.NewChat);
        view.GatewayLevels.SelectedItem = "high";
        var create = Hold(gateway, "sessions.create");
        Invoke(view.Primary);
        await create.Entered;
        Invoke(view.Primary);
        await Until(() => controller.CancellingConnection);
        check("Cancel waits for the one dispatched creation with destination controls locked", Locked() && !view.Primary.IsEnabled);
        create.Release();
        await Ready();
        var created = store.Load();
        check("A confirmed creation exits new-chat mode and selects its physical session without sending",
            view.NewChat.IsChecked == false && view.Conversation.SelectedItem is ChatChoice row && row.Id == created.ConversationId &&
            row.BackingSessionId == created.OpenClawSessionId && created.Scope.AgentId == "gamma" && view.Primary.IsEnabled &&
            gateway.Count("sessions.create") == 1 && gateway.Count("chat.send") == 1 && Equals(view.GatewayLevels.SelectedItem, "high"));
        var handshake = Hold(gateway, "chat.send");
        Invoke(view.Primary);
        await handshake.Entered;
        check("OpenClaw card waits for the handshake identity", view.CardState.Text == "Connecting");
        check("The handshake for the confirmed session permits Cancel and Attach", Equals(view.Primary.Content, "Cancel") && controller.CanAttach && Locked());
        Invoke(view.Primary);
        await Ready();
        handshake.Release();
        check("Handshake cancellation returns ready without another session or a connected status", !controller.CanAttach &&
            view.CardState.Text == "Signed in" &&
            view.Status.Text == "Ready to connect" && view.Primary.IsEnabled && gateway.Count("sessions.create") == 1);
        Invoke(view.Primary);
        await Connected();
        check("Retry handshakes the same session once", gateway.Count("chat.send") == 3 && gateway.Count("sessions.create") == 1 &&
            store.Load().OpenClawSessionId == created.OpenClawSessionId);
        await Disconnect();
        gateway.Mode = "no-reasoning";
        await Retest();
        Toggle(view.NewChat);
        check("OpenClaw permits default creation with no advertised reasoning levels", !view.GatewayLevels.IsEnabled && view.Primary.IsEnabled);
        Invoke(view.Primary);
        await Connected();
        // Verification enables Disconnect before the launcher's click handler finishes selecting the new row.
        await Until(() => view.NewChat.IsChecked == false && view.Conversation.SelectedItem is ChatChoice row &&
            row.Id == controller.Settings.ConversationId && row.Id != created.ConversationId);
        var connectedSettings = store.Load();
        var defaultCreation = gateway.Calls.Last(c => c.Method == "sessions.create").Args;
        check("Normal creation selects the new session and sends its introduction followed by its handshake",
            view.Conversation.SelectedItem is ChatChoice selected && selected.Id == connectedSettings.ConversationId &&
            view.NewChat.IsChecked == false && gateway.Count("sessions.create") == 2 && connectedSettings.ConversationId != created.ConversationId &&
            defaultCreation.Member("thinkingLevel").ValueKind == JsonValueKind.Undefined &&
            defaultCreation.Member("model").ValueKind == JsonValueKind.Undefined && gateway.Count("models.list") == 0 &&
            gateway.Calls.Where(c => c.Method == "chat.send" && c.Args.Field("sessionId") == connectedSettings.OpenClawSessionId)
                .Select(c => c.Args.Field("message")).ToArray() is [ { } intro, { } verify ] &&
            intro.StartsWith("This chat is dedicated") && verify.StartsWith("[Hoodwin service"));
        check("The new physical session replaces the previous launcher choice on disk before disconnect",
            connectedSettings.LauncherChoices[OpenClawProvider.Id] is { NewChat: false } savedChoice &&
            savedChoice.ChatId == connectedSettings.ConversationId && savedChoice.BackingSessionId == connectedSettings.OpenClawSessionId);
        await Disconnect();
        foreach (var mode in new[] { "lost-create", "partial-create" })
        {
            gateway.Mode = mode;
            var count = gateway.Count("sessions.create");
            Toggle(view.NewChat);
            Invoke(view.Primary);
            await Until(() => controller.PickerReady && view.Status.Text.Contains("not confirmed"));
            check(mode + " requires a new decision and preserves any reported key", gateway.Count("sessions.create") == count + 1 &&
                gateway.Count("chat.send") == 5 && view.NewChat.IsChecked == false && (mode != "partial-create" || view.Status.Text.Contains("Reported key: agent:gamma:")));
        }
        gateway.Mode = "deny-create";
        Toggle(view.NewChat);
        Invoke(view.Primary);
        await Until(() => controller.PickerReady && view.Status.Text.Contains("declined session creation"));
        check("A refused creation has a definite failure with no automatic retry", !view.NewChat.IsChecked!.Value &&
            gateway.Count("sessions.create") == 5 && gateway.Count("chat.send") == 5);
        gateway.Mode = "denied";
        Select(store.Load().ConversationId!);
        Invoke(view.Primary);
        await SignedOut();
        check("Expired access at FOX IT! returns to Sign in before any handshake", view.Status.Text.Contains("access denied") &&
            !view.GatewayAgents.IsEnabled && gateway.Count("chat.send") == 5);
        gateway.Mode = "no-custody";
        Invoke(view.TestGateway);
        await Until(() => controller.PickerFailed && view.Status.Text.Contains("custody"));
        window.Size = window.MinimumSize;
        check("The wrapped gateway error fits at minimum window size", LauncherFits(view, view) && view.Status.ActualHeight > view.Status.FontSize * 2);
        Capture(view, root, "minimum-error");
        host.Child = null;
        var scaled = new System.Windows.Controls.Grid();
        scaled.Children.Add(view);
        host.Child = scaled;
        foreach (var factor in new[] { 1.25, 1.5, 2.0 })
        {
            view.LayoutTransform = new ScaleTransform(factor, factor);
            if (factor == 2.0) Capture(scaled, root, "minimum-error-scaled");
            check($"OpenClaw controls and error remain visible at {factor:P0}", LauncherFits(view, scaled));
        }
        gateway.Mode = "normal";
        Invoke(view.TestGateway);
        await Ready();
        Agent("alpha");
        await Ready();
        Select("global");
        Invoke(view.Primary);
        await Connected();
        Choose(view.SignOutItem);
        await SignedOut();
        check("Connected OpenClaw sign-out retires Attach and the physical session", !controller.LauncherConnected &&
            !controller.CanAttach && !view.SignOutItem.IsEnabled && store.Load().ConversationId == "global");
        gateway.Mode = "no-device-grant";
        login = await Login();
        Fields(login).Token.Password = "fixture-fallback-token";
        Invoke(Fields(login).Submit);
        await Ready();
        var fallbackAuth = gateway.Calls.Last(c => c.Method == "connect").Args.Member("auth");
        check("A successful token sign-in without a device grant retains only the selected token for media",
            fallbackAuth.Field("token") == "fixture-fallback-token" && fallbackAuth.EnumerateObject().Count() == 1 &&
            new OpenClawAccess(root).MediaCredential(gateway.Url) == "fixture-fallback-token");
        Select("global");
        view.GatewayLevels.SelectedItem = "high";
        Invoke(view.Primary);
        await Connected();
        await Disconnect();
        var previousPatches = gateway.Count("sessions.patch");
        view.GatewayLevels.SelectedIndex = 0;
        Invoke(view.Primary);
        await Connected();
        var reset = gateway.Calls.Last(c => c.Method == "sessions.patch").Args;
        check("Restoring the agent default clears only the selected physical session's reasoning on FOX IT!",
            gateway.Count("sessions.patch") == previousPatches + 1 && reset.Field("expectedSessionId") == "physical-a" &&
            reset.Member("thinkingLevel").ValueKind == JsonValueKind.Null && reset.Member("model").ValueKind == JsonValueKind.Undefined);
        await Disconnect();
        check("OpenClaw Sign Out remains enabled after Disconnect", view.SignOutItem.IsEnabled);
        Choose(view.SignOutItem);
        await SignedOut();
        await controller.PrepareExitAsync();
    }
}
