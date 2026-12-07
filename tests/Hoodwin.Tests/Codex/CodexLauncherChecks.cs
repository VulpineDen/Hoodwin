using System.Windows.Media;
using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

internal static partial class LauncherChecks
{
    internal static async Task CheckCodexLauncherAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "codex-launcher")).FullName;
        var wire = Directory.CreateDirectory(Path.Combine(root, "wire")).FullName;
        var working = Directory.CreateDirectory(Path.Combine(root, new string('w', 54))).FullName;
        var custom = Directory.CreateDirectory(Path.Combine(root, "chosen folder")).FullName;
        var longTitle = "Same project " + new string('W', 130);
        const string existing = CodexFixtureServer.Other;
        File.WriteAllText(CodexFixtureServer.Store(root, existing), working);
        File.WriteAllText(CodexFixtureServer.Store(root, CodexFixtureServer.Existing), custom);
        File.WriteAllText(Path.Combine(root, existing + ".title"), longTitle);
        void Mode(string value) => File.WriteAllText(Path.Combine(root, "mode"), value);
        int Count(string method) => Directory.GetFiles(wire).Count(file => File.ReadAllText(file) == method);
        string Gate(string stage) => Path.Combine(root, "hold-" + stage);
        void Hold(string stage) { File.Delete(Gate(stage) + ".entered"); File.WriteAllText(Gate(stage), ""); }
        Task Entered(string stage) => Until(() => File.Exists(Gate(stage) + ".entered"));
        void Release(string stage) => File.Delete(Gate(stage));
        Mode("signed-out");
        var original = Environment.GetEnvironmentVariable(CodexFixtureServer.RootVariable);
        Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, root);
        try
        {
            var cli = new CodexCli(() => [], _ => Task.FromResult<string?>(null));
            var local = new CodexProvider(cli, root);
            var web = new LoginBrowser();
            var catalog = new ProviderCatalog(new ChatGptProvider(web, web, () => web), local);
            var store = new SettingsStore(Path.Combine(root, "settings.json"));
            var services = new ServiceCoordinator(catalog, Path.Combine(root, "service.json"));
            using var controller = new SetupController(catalog, store, services,
                new GameSessions(new Stage3SelfTest.FakeProcesses(), Path.Combine(root, "games.json")),
                new UserConversation(catalog, Path.Combine(root, "feed.json")), manageLifecycle: true);
            string? chosen = null, chosenCli = null;
            IWin32Window? dialogOwner = null;
            int filePrompts = 0, folderPrompts = 0;
            bool fileOptions = false, folderOptions = false;
            using var nativeDialogs = new CodexDialogDriver();
            Task<bool>? nativeCancellation = null;
            using var window = new LauncherForm(controller, () => { }, (dialog, owner) =>
            {
                dialogOwner = owner;
                if (dialog is OpenFileDialog file)
                {
                    filePrompts++;
                    fileOptions = file.Filter == "Codex CLI (codex.exe)|codex.exe" && file.CheckFileExists && file.RestoreDirectory;
                    if (chosenCli == null)
                    {
                        file.InitialDirectory = root;
                        nativeCancellation = nativeDialogs.CancelNext(owner, file.Title);
                        return null;
                    }
                    file.FileName = chosenCli;
                }
                else
                {
                    var folder = (FolderBrowserDialog)dialog;
                    folderPrompts++;
                    folderOptions = folder.UseDescriptionForTitle && folder.Description == "Working folder for the new Codex chat";
                    if (chosen == null)
                    {
                        folder.InitialDirectory = custom;
                        nativeCancellation = nativeDialogs.CancelNext(owner, folder.Description);
                        return null;
                    }
                    folder.SelectedPath = chosen;
                }
                return DialogResult.OK;
            });
            window.Show();
            var view = (LauncherView)window.Controls.OfType<ElementHost>().Single().Child;
            bool Locked() => !view.Provider.IsEnabled && !view.CodexAgent.IsEnabled && !view.CodexModels.IsEnabled &&
                !view.CodexEfforts.IsEnabled && !view.BrowseCli.IsEnabled && !view.NewChat.IsEnabled &&
                !view.Conversation.IsEnabled && !view.AnotherFolder.IsEnabled;
            Task Ready() => Until(() => controller.CanEditDestination && controller.PickerReady &&
                view.Primary.Content.Equals("FOX IT!") && view.Conversation.IsEnabled);
            // Disconnect appears when the handshake finishes. The primary action then unstages
            // creation and renders the confirmed selection before the next player action.
            Task Connected() => Until(() => controller.LauncherConnected && !controller.ConnectingFromLauncher &&
                view.Primary.Content.Equals("Disconnect") && view.Primary.IsEnabled && view.NewChat.IsChecked == false &&
                view.Conversation.SelectedItem is ChatChoice selected && selected.Id == controller.Settings.ConversationId);
            // The test apphost dispatches CLI arguments to the isolated stdio fixture.
            var cliDirectory = Directory.CreateDirectory(Path.Combine(root, "fixture-cli")).FullName;
            var executable = Path.Combine(cliDirectory, "codex.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"), executable);
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll")
                .Concat(Directory.EnumerateFiles(AppContext.BaseDirectory, "Hoodwin.Tests.*.json")))
                File.Copy(file, Path.Combine(cliDirectory, Path.GetFileName(file)));
            await controller.StartAsync(browseOnly: true);
            view.Provider.SelectedIndex = 1;
            await Until(() => controller.PickerFailed && view.BrowseCli.IsVisible && view.BrowseCli.IsEnabled);
            check("Codex card reports the failed access check", view.CardState.Text == "Access check failed");
            check("Codex launcher offers executable selection before authorization", !view.Conversation.IsEnabled &&
                !view.CodexModels.IsEnabled && !view.NewChat.IsEnabled && LauncherFits(view, view));
            Invoke(view.BrowseCli);
            await Until(() => nativeCancellation != null);
            check("Cancelling the launcher-owned Codex file dialog leaves the selection empty",
                await nativeCancellation! && filePrompts == 1 && dialogOwner == window && fileOptions &&
                store.Load().CodexExecutable == null && view.BrowseCli.IsEnabled);
            chosenCli = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "invalid-cli")).FullName, "codex.exe");
            File.WriteAllText(chosenCli, "Incompatible fixture");
            Invoke(view.BrowseCli);
            await Until(() => view.Status.Text.Contains("compatible"));
            check("Codex launcher rejects an incompatible selection and preserves retry", view.BrowseCli.IsEnabled &&
                view.Status.Text.Contains("compatible") && store.Load().CodexExecutable == null);
            Mode("incompatible");
            chosenCli = executable;
            Invoke(view.BrowseCli);
            await Until(() => Count("initialize") > 0 && controller.PickerFailed && !controller.PickerBusy &&
                view.BrowseCli.IsEnabled && store.Load().CodexExecutable == executable);
            check("A CLI with stdio but an incompatible App Server still offers executable replacement",
                controller.PickerFailed && view.BrowseCli.IsVisible && view.BrowseCli.IsEnabled && !view.CodexModels.IsEnabled);
            Mode("normal");
            Hold("account");
            Invoke(view.BrowseCli);
            await Entered("account");
            check("Selecting codex.exe through the launcher validates and saves the chosen path",
                filePrompts == 4 && dialogOwner == window && fileOptions && store.Load().CodexExecutable == executable);
            check("Codex card shows the pending access check", view.CardState.Text == "Checking access…");
            view.Provider.SelectedIndex = 0;
            Release("account");
            await Until(() => !controller.PickerUsesCodex && controller.PickerSignInRequired);
            check("A late Codex account result cannot enable the next provider's choices",
                !view.Conversation.IsEnabled && !view.NewChat.IsEnabled && view.Primary.Content.Equals("Sign in"));
            Mode("signed-out");
            view.Provider.SelectedIndex = 1;
            await Until(() => controller.PickerUsesCodex && controller.PickerSignInRequired);
            check("Codex card requests authentication for a signed-out CLI", view.CardState.Text == "Authentication required");
            check("Codex launcher distinguishes signed-out CLI from a missing executable", view.CodexVersion.Text == "Codex CLI 0.171.0-fixture" &&
                view.Primary.Content.Equals("Sign in") && view.Status.Text.Contains("local Codex") &&
                !view.CodexAgent.IsEnabled && !view.AnotherFolder.IsEnabled);
            var failLogin = Path.Combine(root, "fail-login");
            check("Sign Out is disabled for signed-out Codex", !view.SignOutItem.IsEnabled);
            Hold("login");
            Invoke(view.Primary);
            await Entered("login");
            await controller.SignInToPickerAsync();
            check("Codex card follows external sign-in progress", view.CardState.Text == "Signing in…");
            check("One external login locks the launcher and has one Hoodwin progress window", Locked() &&
                !view.Primary.IsEnabled && view.Primary.Content.Equals("Sign in") && window.OwnedForms.Length == 1 && Count("login") == 1);
            window.OwnedForms.Single().Close();
            await Until(() => !controller.SigningIn && view.Status.Text.Contains("cancelled") && window.OwnedForms.Length == 0);
            check("Closing the sign-in window stops only the pending login and unlocks retry", view.Primary.IsEnabled && !view.Conversation.IsEnabled);
            File.WriteAllText(failLogin, "");
            Hold("login");
            Invoke(view.Primary);
            await Entered("login");
            Release("login");
            await Until(() => !controller.SigningIn && view.Status.Text.Contains("exit code 7"));
            check("Login error closes the progress window and offers retry", window.OwnedForms.Length == 0 &&
                view.Primary.IsEnabled && !view.Conversation.IsEnabled);
            File.Delete(failLogin);
            Invoke(view.Primary);
            await Ready();
            check("Successful external login rechecks the account and opens its metadata only", window.OwnedForms.Length == 0 &&
                Count("login") == 3 && Count("thread/resume") == 0 && Count("turn/start") == 0);
            check("Sign Out is disabled for authorized Codex before FOX IT!", !view.SignOutItem.IsEnabled);
            view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == CodexFixtureServer.Existing);
            check("A second Codex thread shows its own native model and reasoning without taking a writer",
                view.CodexModels.SelectedItem is CodexModel { Name: "fixture-vision" } && Equals(view.CodexEfforts.SelectedItem, "medium") &&
                view.CodexWorkspace.Text.Contains(custom) && Count("thread/resume") == 0 && store.Load().CodexChatModels.Count == 0);
            view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == existing);
            check("Selected thread supplies its native model, supported reasoning, full folder and title",
                view.CodexAgent.SelectedItem is ProviderAgent { Title: "Local Codex" } &&
                view.CodexModels.SelectedItem is CodexModel { Name: "text-model" } && Equals(view.CodexEfforts.SelectedItem, "high") &&
                view.CodexEfforts.Items.Cast<string>().SequenceEqual(["low", "high"]) &&
                view.CodexWorkspace.Text.Contains(working) && view.Conversation.ToolTip?.ToString()?.Contains(longTitle) == true);
            view.CodexModels.SelectedIndex = 0;
            check("Changing Codex models retains an effort supported by both", Equals(view.CodexEfforts.SelectedItem, "high"));
            view.CodexEfforts.SelectedItem = "medium";
            view.CodexModels.SelectedIndex = 1;
            check("A model without the previous effort selects its own default", Equals(view.CodexEfforts.SelectedItem, "low"));
            view.CodexModels.SelectedIndex = 0;
            Toggle(view.NewChat);
            check("Default creation is staged without making a workspace or taking a writer", !view.Conversation.IsEnabled &&
                view.CodexWorkspace.Text.Contains(local.DefaultWorkingDirectory) && !Directory.Exists(local.DefaultWorkingDirectory) && Count("thread/start") == 0);
            chosen = custom;
            Invoke(view.AnotherFolder);
            await Until(() => view.CodexWorkspace.Text.Contains(custom));
            chosen = null;
            nativeCancellation = null;
            Invoke(view.AnotherFolder);
            await Until(() => nativeCancellation != null);
            check("Cancelling the launcher-owned folder dialog retains the staged folder without creating a thread",
                await nativeCancellation! && folderPrompts == 2 && folderOptions && dialogOwner == window && view.NewChat.IsChecked == true &&
                view.CodexWorkspace.Text.Contains(custom) && Count("thread/start") == 0 && !Directory.Exists(local.DefaultWorkingDirectory));
            Toggle(view.NewChat);
            check("Leaving new chat restores the previous row and unsaved model choices", view.Conversation.SelectedItem is ChatChoice { Id: existing } &&
                view.CodexModels.SelectedItem is CodexModel { Name: "fixture-vision" } && Equals(view.CodexEfforts.SelectedItem, "medium") &&
                store.Load().ConversationId == null && Count("turn/start") == 0);
            Capture(view, root, "ready");
            window.Size = window.MinimumSize;
            check("Codex card shows Signed in alongside the CLI version and workspace",
                view.CardState.Text == "Signed in" && view.CodexVersion.IsVisible && view.CodexWorkspace.IsVisible);
            check("Codex ready page fits at the native minimum size without a window scrollbar", LauncherFits(view, view));
            var agentPresenter = (System.Windows.Controls.ContentPresenter)view.CodexAgent.Template.FindName("Selected", view.CodexAgent);
            check("Collapsed agent field renders the publisher's local agent name",
                agentPresenter.ContentTemplate?.FindName("AgentTitle", agentPresenter) is System.Windows.Controls.TextBlock { Text: "Local Codex" });
            view.CodexModels.Focus();
            check("Codex model and reasoning are adjacent in keyboard focus order", view.CodexModels.IsKeyboardFocusWithin &&
                view.CodexModels.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next)) &&
                view.CodexEfforts.IsKeyboardFocusWithin);
            Hold("handshake");
            Invoke(view.Primary);
            await Entered("handshake");
            check("Codex card waits for the handshake identity", view.CardState.Text == "Connecting");
            check("Handshake locks all Codex settings and shows Cancel after access verification",
                Locked() && view.Primary.Content.Equals("Cancel") && controller.CanAttach && view.CodexModels.SelectedItem is CodexModel { Name: "fixture-vision" });
            Release("handshake");
            await Connected();
            Capture(view, root, "connected");
            check("Codex card shows the handshake name", view.CardState.Text == "Assistant · Fixture Codex");
            check("Connected Codex and its startup preference fit together", LauncherFits(view, view));
            check("Sign Out is disabled while Codex is connected", !view.SignOutItem.IsEnabled);
            await controller.SetChatModelAsync(new("text-model", "low"));
            await controller.SelectExecutableAsync(executable + ".missing", false);
            check("Connected session retains the confirmed pair and guards alternate editing entry points",
                Locked() && !controller.CanChooseChatModel && controller.ChatModelChoice == new CodexModelChoice("fixture-vision", "medium") &&
                Count("choice " + existing + " fixture-vision medium") == 1 && view.Status.Text == "Connected to Codex" &&
                store.Load().CodexExecutable == executable);
            Invoke(view.Primary);
            await Ready();
            check("Disconnect retains authorization, green ready status and the native selection",
                view.Primary.IsEnabled && view.Status.Text == "Ready to connect" && view.Signal.Fill == System.Windows.Media.Brushes.LightGreen &&
                view.Conversation.SelectedItem is ChatChoice { Id: existing } && !controller.CanAttach);
            check("Sign Out stays disabled after Codex Disconnect", !view.SignOutItem.IsEnabled);
            check("Codex Disconnect clears the assistant name", view.CardState.Text == "Signed in");

            var starts = Count("thread/start");
            var turns = Count("turn/start");
            Toggle(view.NewChat);
            File.WriteAllText(local.DefaultWorkingDirectory, "Synthetic directory collision");
            Invoke(view.Primary);
            await Until(() => view.Status.Text.Contains(Path.GetFileName(local.DefaultWorkingDirectory)));
            check("An unavailable default Codex workspace preserves the confirmed chat and allows retry",
                view.Primary.IsEnabled && store.Load().ConversationId == existing && Count("thread/start") == starts &&
                Count("turn/start") == turns && folderPrompts == 2);
            File.Delete(local.DefaultWorkingDirectory);
            Hold("account");
            Invoke(view.Primary);
            await Entered("account");
            Invoke(view.Primary);
            await Until(() => controller.CancellingConnection);
            Release("account");
            await Until(() => !controller.ConnectingFromLauncher && controller.PickerReady);
            check("Cancellation before dispatch starts no thread or input", Count("thread/start") == starts && Count("turn/start") == turns);

            foreach (var stage in new[] { "start", "introduction", "name" })
            {
                var previousPrompts = folderPrompts;
                if (view.NewChat.IsChecked != true) Toggle(view.NewChat);
                var folder = local.DefaultWorkingDirectory;
                if (stage == "start")
                {
                    chosen = custom;
                    Invoke(view.AnotherFolder);
                    await Until(() => view.CodexWorkspace.Text.Contains(custom));
                    folder = custom;
                }
                Hold(stage);
                turns = Count("turn/start");
                Invoke(view.Primary);
                await Entered(stage);
                Invoke(view.Primary);
                await Until(() => controller.CancellingConnection);
                check(stage + " cancellation waits with a disabled FOX IT! and locked choices",
                    Locked() && !view.Primary.IsEnabled && view.Primary.Content.Equals("FOX IT!"));
                Release(stage);
                await Ready();
                var id = store.Load().ConversationId!;
                starts++;
                check(stage + " cancellation confirms one persistent thread and selects it disconnected without a handshake",
                    id != null && id != existing && store.Load().ProvisionalCodexThread == null && File.ReadAllText(CodexFixtureServer.Store(root, id)) == folder &&
                    folderPrompts == previousPrompts + (stage == "start" ? 1 : 0) &&
                    view.NewChat.IsChecked == false && view.Conversation.SelectedItem is ChatChoice selected && selected.Id == id &&
                    view.Status.Text == "Ready to connect" && Count("thread/start") == starts && Count("turn/start") == turns + 1);
                Invoke(view.Primary);
                await Connected();
                check(stage + " retry handshakes the same thread once", store.Load().ConversationId == id &&
                    Count("thread/start") == starts && Count("turn/start") == turns + 2);
                Invoke(view.Primary);
                await Ready();
            }

            view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == existing);
            using (File.Open(Path.Combine(root, existing + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                view.CodexModels.SelectedIndex = 1;
                view.CodexEfforts.SelectedItem = "low";
                turns = Count("turn/start");
                Invoke(view.Primary);
                // The picker reports its refreshed catalog before the failed action restores the staged pair.
                await Until(() => controller.PickerReady && view.Status.Text.Contains("quit the Codex desktop app") &&
                    store.Load().LauncherChoices.GetValueOrDefault(CodexProvider.Id)?.ThreadModel == new CodexModelChoice("text-model", "low"));
                check("Writer conflict offers an explicit retry with the chosen model and no send",
                    view.Primary.IsEnabled && Count("turn/start") == turns && view.CodexModels.SelectedItem is CodexModel { Name: "text-model" } &&
                    Equals(view.CodexEfforts.SelectedItem, "low"));
            }
            Hold("handshake");
            Invoke(view.Primary);
            await Entered("handshake");
            Invoke(view.Primary);
            await Until(() => controller.CancellingConnection);
            Release("handshake");
            await Ready();
            check("Handshake cancellation releases the writer and restores ready", view.Status.Text == "Ready to connect" &&
                !controller.LauncherConnected && view.Conversation.SelectedItem is ChatChoice { Id: existing });

            Mode("lost-start");
            starts = Count("thread/start");
            Toggle(view.NewChat);
            Invoke(view.Primary);
            await Until(() => controller.PickerReady && view.NewChat.IsChecked == false && view.Status.Text.Contains("unconfirmed"));
            check("Lost creation receipt without an ID leaves creation off and restores the previous confirmed chat",
                Count("thread/start") == starts + 1 && store.Load().ProvisionalCodexThread == null &&
                view.Conversation.SelectedItem is ChatChoice { Id: existing });
            Mode("normal");
            chosen = custom;
            Invoke(view.AnotherFolder);
            await Until(() => view.NewChat.IsChecked == true && view.CodexWorkspace.Text.Contains(custom));
            view.CodexModels.SelectedIndex = 1;
            view.CodexEfforts.SelectedItem = "low";
            turns = Count("turn/start");
            Invoke(view.Primary);
            await Connected();
            check("Confirmed custom creation connects one named thread with one introduction and one handshake",
                view.CardState.Text == "Assistant · Fixture Text" &&
                store.Load().ConversationId is { } created && created != existing && store.Load().WorkingDirectory == custom &&
                view.Conversation.SelectedItem is ChatChoice active && active.Id == created && active.Title == ServiceCoordinator.SuggestedTitle &&
                controller.ChatModelChoice == new CodexModelChoice("text-model", "low") &&
                view.NewChat.IsChecked == false && Count("thread/start") == starts + 2 && Count("turn/start") == turns + 2);
            Invoke(view.Primary);
            await Ready();
            Mode("lost-first");
            Hold("start");
            Toggle(view.NewChat);
            Invoke(view.Primary);
            await Entered("start");
            Invoke(view.Primary);
            await Until(() => controller.CancellingConnection);
            Release("start");
            await Until(() => controller.PickerReady && view.Status.Text.Contains("unconfirmed") && view.NewChat.IsChecked == false);
            var provisional = store.Load().ProvisionalCodexThread!;
            check("Uncertain creation exposes its provisional ID and a retry action", provisional != null &&
                view.Status.Text.Contains(provisional) && view.Signal.Fill != System.Windows.Media.Brushes.LightGreen && view.Primary.IsEnabled &&
                view.Conversation.SelectedItem is ChatChoice pending && pending.Id == provisional);
            starts = Count("thread/start");
            turns = Count("turn/start");
            Mode("normal");
            var resumes = Count("thread/resume");
            Invoke(view.Primary);
            await Until(() => Count("thread/resume") > resumes && controller.PickerReady && !controller.ConnectingFromLauncher);
            check("Retry checks an unconfirmed ID without repeating creation or first input", store.Load().ProvisionalCodexThread == provisional &&
                Count("thread/start") == starts && Count("turn/start") == turns);

            Mode("lost-name-reply");
            Toggle(view.NewChat);
            view.CodexModels.SelectedIndex = 1;
            view.CodexEfforts.SelectedItem = "low";
            Invoke(view.Primary);
            await Until(() => controller.PickerReady && view.NewChat.IsChecked == false && store.Load().ProvisionalCodexThread != provisional);
            var unnamed = store.Load().ProvisionalCodexThread;
            starts = Count("thread/start");
            turns = Count("turn/start");
            Mode("normal");
            Invoke(view.Primary);
            await Connected();
            check("Recovered materialized chat is named and connected with the staged model and no duplicate introduction",
                unnamed != null && store.Load().ConversationId == unnamed && store.Load().ConversationTitle == ServiceCoordinator.SuggestedTitle &&
                controller.ChatModelChoice == new CodexModelChoice("text-model", "low") &&
                Count("thread/start") == starts && Count("turn/start") == turns + 1);
            Invoke(view.Primary);
            await Ready();
            view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == existing);
            var host = window.Controls.OfType<ElementHost>().Single();
            host.Child = null;
            var scaled = new System.Windows.Controls.Grid();
            scaled.Children.Add(view);
            host.Child = scaled;
            window.ClientSize = new System.Drawing.Size(600, 660);
            view.LayoutTransform = new ScaleTransform(1.5, 1.5);
            scaled.UpdateLayout();
            Capture(scaled, root, "scaled");
            check("Narrow Codex card moves model and reasoning to their own row",
                System.Windows.Controls.Grid.GetRow(view.ModelField) == 1 && view.CodexEfforts.ActualWidth > 100);
            check("150% layout keeps long titles and working paths accessible", view.CodexWorkspace.Text.Contains(working) &&
                view.Conversation.ToolTip?.ToString()?.Contains(longTitle) == true && view.Primary.ActualWidth > 100 &&
                view.Primary.TranslatePoint(new System.Windows.Point(view.Primary.ActualWidth, 0), scaled).X <= scaled.ActualWidth);
            view.CodexWorkspace.Focus();
            check("Keyboard focus expands the complete workspace path", view.CodexWorkspace.IsKeyboardFocused &&
                view.CodexWorkspace.TextWrapping == System.Windows.TextWrapping.Wrap);
            foreach (var factor in new[] { 1.25, 1.5, 2.0 })
            {
                view.LayoutTransform = new ScaleTransform(factor, factor);
                check($"Codex at {factor:P0} keeps the expanded workspace and all controls visible without scrolling", LauncherFits(view, scaled));
            }
            await controller.PrepareExitAsync();
        }
        finally { Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, original); }
    }

}
