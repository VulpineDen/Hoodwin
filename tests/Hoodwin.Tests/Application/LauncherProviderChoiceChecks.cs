using Hoodwin.Desktop;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

internal static partial class LauncherChecks
{
    internal static async Task CheckProviderChoicesAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "provider-choices")).FullName;
        var wire = Directory.CreateDirectory(Path.Combine(root, "wire")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "custom")).FullName;
        const string thread = CodexFixtureServer.Other;
        File.WriteAllText(Path.Combine(root, "mode"), "normal");
        File.WriteAllText(CodexFixtureServer.Store(root, thread), root);
        File.WriteAllText(CodexFixtureServer.Store(root, CodexFixtureServer.Existing), root);
        using var hermes = new HermesFixture(false);
        using var claw = new OpenClawFixture();
        var web = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "Same title"), new(Created, "Same title")] };
        var connection = new LifecycleSelfTest.FakeBrowser();
        ProviderCatalog CreateProviders() => new(new ChatGptProvider(connection, connection, () => new LoginBrowser
            { PageAt = path => web.PageAt?.Invoke(path) ?? new(web.State, web.Chats, "/") }),
            new CodexProvider(new CodexCli(() => [], _ => Task.FromResult<string?>(null)), root),
            new HermesProvider(new HermesAccess(root, hermes.Handler())), new OpenClawProvider(new(root)));
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { ConversationId = Saved, CodexExecutable = Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"),
            LastOpenClawUrl = claw.Url.AbsoluteUri, LastHermesUrl = hermes.Url.AbsoluteUri });
        var previousRoot = Environment.GetEnvironmentVariable(CodexFixtureServer.RootVariable);
        Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, root);
        try
        {
            var providers = CreateProviders();
            using var controller = new SetupController(providers, store, new ServiceCoordinator(providers, Path.Combine(root, "service.json")));
            using var windowShortcuts = new OverlayHotkeys();
            using var window = new LauncherForm(controller, () => { }, hotkeys: windowShortcuts, showDialog: (dialog, _) =>
            {
                ((FolderBrowserDialog)dialog).SelectedPath = folder;
                return DialogResult.OK;
            });
            window.Show();
            var view = (LauncherView)window.Controls.OfType<ElementHost>().Single().Child;
            string webId = ChatGptProvider.SignedInAccount.ProviderId;
            async Task Switch(string id)
            {
                view.Provider.SelectedItem = view.Provider.Items.Cast<ProviderRow>().Single(r => r.Transport.DefaultScope.ProviderId == id);
                await Until(() => controller.PickerScope.ProviderId == id && controller.PickerReady && !controller.PickerBusy);
            }
            void Choose(string id) => view.Conversation.SelectedItem = controller.PickerChats.Single(c => c.Id == id);
            async Task Beta()
            {
                view.GatewayAgents.SelectedItem = controller.PickerAgents.Single(a => a.Id == "beta");
                await Until(() => controller.PickerReady && controller.PickerScope.AgentId == "beta");
            }
            string? Model() => (view.CodexModels.SelectedItem as CodexModel)?.Name;
            string? Chat() => (view.Conversation.SelectedItem as ChatChoice)?.Id;
            void CheckEmptyChoice(string provider)
            {
                check($"{provider} asks for a chat when the conversation is empty",
                    Chat() == null && !view.Primary.IsEnabled && view.Status.Text == ReadyWithoutChat);
                Toggle(view.NewChat);
                check($"{provider} is ready with a new chat staged", view.Primary.IsEnabled && view.Status.Text == "Ready to connect");
                Toggle(view.NewChat);
                check($"{provider} asks again after unstaging the new chat", !view.Primary.IsEnabled && view.Status.Text == ReadyWithoutChat);
            }

            await controller.StartAsync(browseOnly: true);
            Choose(Created);
            await Switch(CodexProvider.Id);
            CheckEmptyChoice("Local Codex");
            Choose(thread);
            view.CodexModels.SelectedItem = view.CodexModels.Items.OfType<CodexModel>().Single(m => m.Name == "fixture-vision");
            view.CodexEfforts.SelectedItem = "high";
            await Switch(HermesProvider.Id);
            CheckEmptyChoice("Hermes");
            await Beta();
            Choose("gui");
            await Until(() => view.GatewayLevels.IsEnabled);
            view.GatewayLevels.SelectedItem = "high";
            await Switch(OpenClawProvider.Id);
            CheckEmptyChoice("OpenClaw");
            await Beta();
            Choose("global");
            view.GatewayLevels.SelectedItem = "session-only";

            // Visit every directed provider pair after staging all four configurations.
            string from = OpenClawProvider.Id;
            foreach (var to in new[] { webId, CodexProvider.Id, HermesProvider.Id, OpenClawProvider.Id, CodexProvider.Id, webId,
                HermesProvider.Id, CodexProvider.Id, OpenClawProvider.Id, HermesProvider.Id, webId, OpenClawProvider.Id })
            {
                await Switch(to);
                if (to == HermesProvider.Id) await Until(() => view.GatewayLevels.IsEnabled);
                bool matches = to switch
                {
                    CodexProvider.Id => Chat() == thread && Model() == "fixture-vision" && Equals(view.CodexEfforts.SelectedItem, "high"),
                    HermesProvider.Id => Chat() == "gui" && controller.PickerScope.AgentId == "beta" && Equals(view.GatewayLevels.SelectedItem, "high"),
                    OpenClawProvider.Id => Chat() == "global" && view.Conversation.SelectedItem is ChatChoice { BackingSessionId: "physical-b" } &&
                        controller.PickerScope.AgentId == "beta" && Equals(view.GatewayLevels.SelectedItem, "session-only"),
                    _ => Chat() == Created
                };
                check($"Switching {from} to {to} restores its independently staged destination", matches && view.Primary.IsEnabled);
                from = to;
            }

            await CheckRestartChoicesAsync(root, CreateProviders, web, claw, hermes, check);

            bool showSidebar = false;
            int threadReads = 0;
            web.PageAt = path =>
            {
                if (path == "/") return new("signedIn", showSidebar ? web.Chats : [], "/");
                threadReads++;
                return new("unavailable", [], path);
            };
            var returning = Switch(webId);
            await Until(() => controller.PickerReady && view.NewChat.IsEnabled && controller.PickerScope.ProviderId == webId);
            check("Web authorization is usable before sidebar hydration and the previous chat is still unselected",
                !returning.IsCompleted && Chat() == null && !view.Primary.IsEnabled);
            showSidebar = true;
            await returning;
            check("A delayed sidebar restores the exact listed conversation without opening its thread",
                Chat() == Created && view.Primary.IsEnabled && threadReads == 0);
            await Switch(OpenClawProvider.Id);
            showSidebar = false;
            returning = Switch(webId);
            await Until(() => controller.PickerReady && controller.PickerScope.ProviderId == webId && view.NewChat.IsEnabled);
            Toggle(view.NewChat);
            showSidebar = true;
            await returning;
            check("A new-chat choice made while the sidebar loads takes precedence over delayed restoration",
                view.NewChat.IsChecked == true && view.Primary.IsEnabled && Chat() == null);
            Toggle(view.NewChat);
            web.PageAt = null;
            await Switch(OpenClawProvider.Id);
            view.GatewayLevels.SelectedItem = "high";
            await Switch(CodexProvider.Id);
            Invoke(view.AnotherFolder);
            await Until(() => view.NewChat.IsChecked == true);
            view.CodexModels.SelectedItem = view.CodexModels.Items.OfType<CodexModel>().Single(m => m.Name == "text-model");
            view.CodexEfforts.SelectedItem = "low";
            var savedCodex = store.Load().LauncherChoices[CodexProvider.Id];
            check("Disk retains separate existing and new Codex model choices without staging another creation",
                savedCodex.ChatId == thread && savedCodex.ThreadModel == new CodexModelChoice("fixture-vision", "high") &&
                savedCodex.NewModel == new CodexModelChoice("text-model", "low") && !savedCodex.NewChat && savedCodex.Folder == null);
            await Switch(OpenClawProvider.Id);
            check("A later OpenClaw effort replaces the previous draft", Equals(view.GatewayLevels.SelectedItem, "high"));
            await Switch(CodexProvider.Id);
            check("Staged new Codex chat restores its chosen folder, model and reasoning", view.NewChat.IsChecked == true &&
                !view.Conversation.IsEnabled && view.CodexWorkspace.Text.Contains(folder) && Model() == "text-model" && Equals(view.CodexEfforts.SelectedItem, "low"));
            Toggle(view.NewChat);
            check("Unstaging after a provider switch restores the separate existing Codex thread choices",
                Chat() == thread && Model() == "fixture-vision" && Equals(view.CodexEfforts.SelectedItem, "high"));

            await Switch(webId);
            view.Conversation.SelectedIndex = view.Conversation.Items.Count - 1;
            view.Manual.Text = "https://chatgpt.com/c/" + Saved;
            await Switch(HermesProvider.Id);
            hermes.Mode = "no-effort";
            await Switch(webId);
            check("A manual Web URL returns when its conversation is still listed",
                view.Manual.IsEnabled && view.Manual.Text.EndsWith(Saved) && view.Primary.IsEnabled);
            File.WriteAllText(Path.Combine(root, "mode"), "medium-only");
            await Switch(CodexProvider.Id);
            check("A supported staged model survives the removal of one reasoning level",
                Chat() == thread && Model() == "fixture-vision" && Equals(view.CodexEfforts.SelectedItem, "medium") && view.Primary.IsEnabled);
            await Switch(HermesProvider.Id);
            await Until(() => Equals(view.GatewayLevels.SelectedItem, "Unavailable"));
            check("Removed Hermes reasoning support drops the override and keeps the available chat", Chat() == "gui" && view.Primary.IsEnabled);
            web.Chats = [new(Created, "Same title")];
            int linkReads = 0;
            web.PageAt = path => path == "/c/" + Saved
                ? new("signedIn", web.Chats, path, PageTitle: "Unlisted chat", WaitingForThread: ++linkReads == 1) : null;
            await Switch(webId);
            await controller.MonitorAsync();
            check("An unlisted manual Web chat returns after its exact thread loads and survives a sidebar poll",
                linkReads >= 2 && controller.PickerChats.Any(c => c.Id == Saved && c.Title == "Unlisted chat") &&
                view.Manual.IsEnabled && view.Manual.Text.EndsWith(Saved) && view.Primary.IsEnabled);
            await Switch(HermesProvider.Id);
            web.PageAt = path => path == "/c/" + Saved ? throw new IOException("Fixture conversation unavailable") : null;
            File.Delete(CodexFixtureServer.Store(root, thread));
            hermes.RemoveSession("beta", "gui");
            claw.Sessions[("beta", "global")] = "new-physical-id";
            foreach (var id in new[] { webId, CodexProvider.Id, OpenClawProvider.Id, HermesProvider.Id })
            {
                await Switch(id);
                check($"An unavailable or replaced {id} chat leaves the field empty despite alternatives",
                    view.Conversation.SelectedItem == null && view.NewChat.IsChecked == false && !view.Primary.IsEnabled &&
                    !view.Manual.IsVisible && controller.PickerChats.Count > 0);
            }
            var calls = Directory.GetFiles(wire).Select(File.ReadAllText).ToArray();
            check("Switches only browse metadata and preserve the last confirmed settings",
                store.Load().ConversationId == Saved && store.Load().Scope == ChatGptProvider.SignedInAccount && connection.Requests.Count == 0 &&
                !calls.Any(c => c is "thread/resume" or "thread/start" or "turn/start" or "thread/settings/update") &&
                hermes.Count("session.create") + hermes.Count("config.set") + hermes.Count("prompt.submit") == 0 &&
                claw.Count("sessions.create") + claw.Count("sessions.patch") + claw.Count("chat.send") == 0);

            await Switch(OpenClawProvider.Id);
            Choose("global");
            view.GatewayLevels.SelectedItem = "high";
            await Switch(HermesProvider.Id);
            Choose("cli");
            await Until(() => view.Primary.IsEnabled);
            Invoke(view.Primary);
            await Until(() => Equals(view.Primary.Content, "Disconnect"));
            Invoke(view.Primary);
            await Until(() => controller.PickerReady && view.Conversation.IsEnabled);
            await Switch(OpenClawProvider.Id);
            check("Confirming and disconnecting Hermes preserves the prepared OpenClaw configuration",
                store.Load().Scope.ProviderId == HermesProvider.Id && store.Load().ConversationId == "cli" &&
                controller.PickerScope.AgentId == "beta" && view.Conversation.SelectedItem is ChatChoice { Id: "global", BackingSessionId: "new-physical-id" } &&
                Equals(view.GatewayLevels.SelectedItem, "high") && claw.Count("chat.send") == 0 && claw.Count("sessions.patch") == 0);

            await Switch(CodexProvider.Id);
            Choose(CodexFixtureServer.Existing);
            await Switch(webId);
            File.WriteAllText(Path.Combine(root, "mode"), "other-account");
            await Switch(CodexProvider.Id);
            check("A changed Codex account cannot inherit an identically keyed thread from the previous account",
                controller.PickerChats.Any(c => c.Id == CodexFixtureServer.Existing) && Chat() == null && !view.Primary.IsEnabled);
            await controller.PrepareExitAsync();
        }
        finally { Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, previousRoot); }
    }

    static async Task CheckRestartChoicesAsync(string root, Func<ProviderCatalog> createProviders, LoginBrowser web,
        OpenClawFixture claw, HermesFixture hermes, Action<string, bool> check)
    {
        var path = Path.Combine(root, "restart.json");
        File.Copy(Path.Combine(root, "settings.json"), path);
        var order = new[] { OpenClawProvider.Id, HermesProvider.Id, CodexProvider.Id, ChatGptProvider.SignedInAccount.ProviderId };
        var webRows = web.Chats;
        var threadFile = CodexFixtureServer.Store(root, CodexFixtureServer.Other);
        foreach (bool unavailable in new[] { false, true })
        {
            for (int i = 0; i < order.Length; i++)
            {
                var id = order[i];
                if (unavailable)
                {
                    if (id == OpenClawProvider.Id) claw.Mode = "one-agent";
                    else if (id == HermesProvider.Id) hermes.Mode = "alpha-only";
                    else if (id == CodexProvider.Id) File.Delete(threadFile);
                    else web.Chats = [new(Saved, "Same title")];
                }
                using var restarted = new SetupController(createProviders(), new SettingsStore(path));
                using var formShortcuts = new OverlayHotkeys();
                using var form = new LauncherForm(restarted, () => { }, hotkeys: formShortcuts);
                form.Show();
                var view = (LauncherView)form.Controls.OfType<ElementHost>().Single().Child;
                await restarted.StartAsync(browseOnly: true);
                var scope = restarted.PickerScope;
                check($"Restart opens the last chosen provider {id} with a freshly authorized picker",
                    scope.ProviderId == id && (view.Provider.SelectedItem as ProviderRow)?.Transport.DefaultScope.ProviderId == id &&
                    restarted.PickerReady && restarted.Settings.Scope == ChatGptProvider.SignedInAccount &&
                    !restarted.LauncherConnected && view.NewChat.IsChecked == false);
                if (unavailable)
                {
                    check($"Restart leaves an unavailable {id} chat empty even when alternatives exist",
                        view.Conversation.SelectedItem == null && !view.Primary.IsEnabled && restarted.PickerChats.Count != 0);
                    if (id is OpenClawProvider.Id or HermesProvider.Id)
                        check($"Restart falls back to the first accessible {id} agent despite identical chat keys",
                            scope.AgentId == "alpha" && Equals(view.GatewayAgents.SelectedItem, restarted.PickerAgents[0]));
                }
                else
                {
                    if (id == HermesProvider.Id) await Until(() => view.GatewayLevels.IsEnabled);
                    var chat = view.Conversation.SelectedItem as ChatChoice;
                    bool restored = id switch
                    {
                        OpenClawProvider.Id => scope.AgentId == "beta" && chat is { Id: "global", BackingSessionId: "physical-b" } &&
                            Equals(view.GatewayLevels.SelectedItem, "session-only"),
                        HermesProvider.Id => scope.AgentId == "beta" && chat?.Id == "gui" && Equals(view.GatewayLevels.SelectedItem, "high"),
                        CodexProvider.Id => chat?.Id == CodexFixtureServer.Other && (view.CodexModels.SelectedItem as CodexModel)?.Name == "fixture-vision" &&
                            Equals(view.CodexEfforts.SelectedItem, "high"),
                        _ => chat?.Id == Created
                    };
                    check($"Restart restores the staged {id} chat and its provider-specific settings", restored && view.Primary.IsEnabled);
                }
                var next = order[(i + 1) % order.Length];
                view.Provider.SelectedItem = view.Provider.Items.Cast<ProviderRow>().Single(r => r.Transport.DefaultScope.ProviderId == next);
                await Until(() => restarted.PickerReady && !restarted.PickerBusy && restarted.PickerScope.ProviderId == next);
                if (next == HermesProvider.Id) await Until(() => view.GatewayLevels.IsEnabled);
                await restarted.PrepareExitAsync();
            }
        }
        claw.Mode = hermes.Mode = "";
        web.Chats = webRows;
        File.WriteAllText(threadFile, root);
    }
}
