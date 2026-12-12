using Hoodwin.Desktop;
using System.Runtime.InteropServices;
using ElementHost = System.Windows.Forms.Integration.ElementHost;

internal static partial class LauncherChecks
{
    sealed class StartupRun : IDisposable
    {
        public readonly SetupController Controller;
        public readonly LauncherForm Window;
        public readonly LauncherView View;
        public readonly Stage3SelfTest.FakeProcesses Processes = new();
        public readonly List<string> Errors = [];
        public int Notifications;
        public int ExitRequests;
        public int BackgroundNotices;
        public readonly List<string> Attention = [];
        public readonly List<string> SlowHandshakes = [];
        public bool ReadyDuringHandshake, VisibleAtReady;
        public bool ErrorOwnedByVisibleLauncher;
        readonly System.Windows.Forms.Timer dialogs = new() { Interval = 20 };

        public readonly OverlayController? Overlay;
        readonly OverlayHotkeys? fixtureShortcuts;

        public StartupRun(ProviderCatalog providers, SettingsStore store, string directory, bool withOverlay = false,
            Action<Uri>? openProjectPage = null)
        {
            Controller = new(providers, store, new ServiceCoordinator(providers, Path.Combine(directory, "service.json")),
                new GameSessions(Processes, Path.Combine(directory, "games.json")),
                new UserConversation(providers, TestProfile.Create(directory)));
            if (withOverlay) Overlay = new(Controller, Processes, Errors.Add);
            else fixtureShortcuts = new OverlayHotkeys();
            Window = new(Controller, () => ExitRequests++, hotkeys: Overlay?.Shortcuts ?? fixtureShortcuts!, openProjectPage: openProjectPage);
            View = (LauncherView)Window.Controls.OfType<ElementHost>().Single().Child;
            Window.ConnectTray(() => Notifications++, Attention.Add, () => BackgroundNotices++, SlowHandshakes.Add);
            Controller.ReadyForAttachment += () =>
            {
                ReadyDuringHandshake = Controller.BackgroundHandshake && !Controller.LauncherConnected && Controller.CanAttach;
                VisibleAtReady = Window.Visible;
            };
            dialogs.Tick += (_, _) =>
            {
                if (Window.OwnedForms.OfType<StartupErrorForm>().FirstOrDefault(f => f.Visible) is not { } error) return;
                ErrorOwnedByVisibleLauncher = Window.Visible && error.Modal && error.Owner == Window;
                Errors.Add(SetupSelfTest.Descendants(error).OfType<TextBox>().Single().Text);
                var preview = Path.Combine(directory, "startup-error.png");
                if (!File.Exists(preview))
                {
                    using var bitmap = new Bitmap(error.Width, error.Height);
                    error.DrawToBitmap(bitmap, new Rectangle(Point.Empty, error.Size));
                    bitmap.Save(preview);
                }
                ((Button)error.AcceptButton!).PerformClick();
            };
            dialogs.Start();
        }

        public async Task DisconnectAsync()
        {
            Window.OpenLauncher();
            Invoke(View.Primary);
            await Until(() => Controller.CanEditDestination && Controller.PickerReady && !Controller.PickerBusy &&
                View.Primary.IsEnabled && Equals(View.Primary.Content, "FOX IT!"));
        }

        public void Dispose() { dialogs.Dispose(); Window.Dispose(); Overlay?.Dispose(); fixtureShortcuts?.Dispose(); Controller.Dispose(); }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint SendMessageW(nint window, int message, nint wParam, nint lParam);

    static nint CaptionClosePoint(Form window)
    {
        var bounds = window.Bounds;
        var button = SystemInformation.CaptionButtonSize;
        for (int y = bounds.Top; y < bounds.Top + button.Height * 2; y++)
        for (int x = bounds.Right - 1; x >= bounds.Right - button.Width * 2; x--)
        {
            nint point = (y << 16) | (ushort)x;
            if (SendMessageW(window.Handle, 0x84, 0, point) == 20) return point;
        }
        throw new InvalidOperationException("The launcher's close button was unavailable.");
    }

    static void CheckTrayClose(StartupRun run, Action<string, bool> check)
    {
        SendMessageW(run.Window.Handle, 0x112, 0xF060, CaptionClosePoint(run.Window));
        check("The caption close button hides the launcher and sends one still-running reminder",
            !run.Window.Visible && !run.Window.IsDisposed && run.BackgroundNotices == 1);
        run.Window.OpenLauncher();
        run.Window.Close();
        check("A programmatic close hides without the caption reminder", !run.Window.Visible && run.BackgroundNotices == 1);
        run.Window.OpenLauncher();
        run.Window.Hide();
        check("An ordinary hide is silent", run.BackgroundNotices == 1 && run.Attention.Count == 0 && run.Notifications == 0);
        run.Window.OpenLauncher();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Fixture menu item");
        int opens = 0;
        using var tray = new HoodwinTray(menu, () => opens++);
        check("Windows Shell accepts a balloon with the Hoodwin custom icon", tray.Notify("Hoodwin tray check", "Checking the Hoodwin notification icon."));
        SendMessageW(tray.Handle, 0x8001, 0, (1 << 16) | 0x405);
        SendMessageW(tray.Handle, 0x8001, 0, (1 << 16) | 0x203);
        SendMessageW(tray.Handle, 0x8001, 0, (1 << 16) | 0x401);
        check("Balloon click, tray double-click and keyboard activation open the launcher", opens == 3);
        SendMessageW(tray.Handle, 0x8001, (80 << 16) | 80, (1 << 16) | 0x7B);
        check("The shell context-menu callback opens the tray menu", menu.Visible);
        menu.Close();
    }

    internal static async Task CheckStartupAsync(string directory, Action<string, bool> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "startup")).FullName;
        var wire = Directory.CreateDirectory(Path.Combine(root, "wire")).FullName;
        var thread = CodexFixtureServer.Other;
        File.WriteAllText(CodexFixtureServer.Store(root, thread), root);
        File.WriteAllText(Path.Combine(root, "mode"), "normal");
        var login = new LoginBrowser { State = "signedIn", Chats = [new(Saved, "A"), new(Created, "B")] };
        var web = new LifecycleSelfTest.FakeBrowser();
        var gameplay = new LifecycleSelfTest.FakeBrowser();
        using var hermes = new HermesFixture(false);
        using var claw = new OpenClawFixture();
        var previousRoot = Environment.GetEnvironmentVariable(CodexFixtureServer.RootVariable);
        Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, root);
        var webId = ChatGptProvider.SignedInAccount.ProviderId;
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        StartupRun Launch() => new(new ProviderCatalog(new ChatGptProvider(web, gameplay, () => login),
            new CodexProvider(new CodexCli(() => [], _ => Task.FromResult<string?>(null)), root),
            new HermesProvider(new HermesAccess(root, hermes.Handler())), new OpenClawProvider(new(root))), store, root);
        int Handshakes(string id) => id switch
        {
            CodexProvider.Id => Directory.GetFiles(wire).Count(file => File.ReadAllText(file) == "turn/start"),
            HermesProvider.Id => hermes.Count("prompt.submit"),
            OpenClawProvider.Id => claw.Count("chat.send"),
            _ => web.Requests.Count(r => r.Kind == "connection")
        };
        try
        {
            using (var first = Launch())
            {
                await first.Window.StartAsync();
                CheckTrayClose(first, check);
                check("First launch opens with automatic connection off, minimize on and no handshake",
                    first.Window.Visible && !first.Controller.Settings.ConnectOnStartup && first.Controller.Settings.MinimizeToTrayWhenReady &&
                    !first.Controller.LauncherConnected && first.Errors.Count == 0 && web.Requests.Count == 0);
                await first.Controller.PrepareExitAsync();
            }
            File.WriteAllText(Path.Combine(root, "settings.json"), System.Text.Json.JsonSerializer.Serialize(new { ConversationId = Saved }));
            var interrupted = new ServiceRequest(Guid.NewGuid().ToString("N"), "user", "user", "Interrupted fixture turn", Saved, true, "fixture-message");
            File.WriteAllText(TestProfile.Create(root).UserJournal, System.Text.Json.JsonSerializer.Serialize(interrupted));
            using (var upgrade = Launch())
            {
                await upgrade.Window.StartAsync();
                check("A 0.5.0 settings file restores A for manual connection with the independent defaults",
                    upgrade.View.Conversation.SelectedItem is ChatChoice { Id: Saved } && upgrade.View.Startup.IsChecked == false &&
                    upgrade.Controller.Settings.MinimizeToTrayWhenReady && upgrade.View.NewChat.IsChecked == false && web.Requests.Count == 0);
                check("Startup off still retires interrupted ordinary work without replay", File.Exists(upgrade.Controller.LastRecoveryRecord) &&
                    upgrade.Controller.Conversation?.Pending == null && web.UserCalls == 0 && web.RecoveredIds.Count == 0);
                var (prefs, preferences) = OpenPreferences(upgrade);
                Toggle(preferences.MinimizeReady);
                check("Preferences saves minimize independently of startup", !store.Load().MinimizeToTrayWhenReady && !store.Load().ConnectOnStartup);
                Toggle(preferences.MinimizeReady);
                prefs.Close();
                Invoke(upgrade.View.Primary);
                await Until(() => Equals(upgrade.View.Primary.Content, "Disconnect"));
                await upgrade.DisconnectAsync();
                upgrade.View.Conversation.SelectedItem = upgrade.Controller.PickerChats.Single(c => c.Id == Created);
                await upgrade.Controller.PrepareExitAsync();
            }
            store.Save(store.Load() with { CodexExecutable = Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"),
                LastHermesUrl = hermes.Url.AbsoluteUri, LastOpenClawUrl = claw.Url.AbsoluteUri });
            foreach (var id in new[] { webId, CodexProvider.Id, HermesProvider.Id, OpenClawProvider.Id })
            {
                var target = id switch { CodexProvider.Id => thread, HermesProvider.Id => "gui", OpenClawProvider.Id => "global", _ => Created };
                await StageChoiceAsync(id, target);
                var baseline = store.Load();
                var draft = baseline.LauncherChoice(id)!;
                await CheckSettingsAsync(id, baseline, draft);
                await CheckCancellationAsync(id, baseline);
                if (id != webId) await CheckSlowNativeHandshakeAsync(id, baseline);
                await CheckUnavailableAsync(id, baseline, draft);
                store.Save(baseline with { ConnectOnStartup = true, MinimizeToTrayWhenReady = false });
                if (id == webId) await CheckWebStartupRacesAsync(Launch, store, baseline, login, web, gameplay, check);
                if (id == CodexProvider.Id) await CheckCodexRecoveryAsync(baseline);
                else await CheckSignInAsync(id, draft);
                store.Save(baseline with { ConnectOnStartup = false });
            }
        }
        finally { Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, previousRoot); }

        async Task StageChoiceAsync(string id, string target)
        {
            using var stage = Launch();
            await stage.Window.StartAsync();
            stage.View.Provider.SelectedItem = stage.View.Provider.Items.Cast<ProviderRow>().Single(r => r.Transport.DefaultScope.ProviderId == id);
            await Until(() => stage.Controller.PickerScope.ProviderId == id && (stage.Controller.PickerReady || stage.Controller.PickerFailed || stage.Controller.PickerSignInRequired));
            if (!stage.Controller.PickerReady) throw new IOException(id + " fixture could not open: " + stage.Controller.PickerMessage);
            if (id is HermesProvider.Id or OpenClawProvider.Id)
            {
                stage.View.GatewayAgents.SelectedItem = stage.Controller.PickerAgents.Single(a => a.Id == "beta");
                await Until(() => stage.Controller.PickerReady && stage.Controller.PickerScope.AgentId == "beta");
            }
            stage.View.Conversation.SelectedItem = stage.Controller.PickerChats.Single(c => c.Id == target);
            await Until(() => stage.View.Primary.IsEnabled);
            if (id == CodexProvider.Id)
            {
                stage.View.CodexModels.SelectedItem = stage.View.CodexModels.Items.OfType<CodexModel>().Single(m => m.Name == "fixture-vision");
                stage.View.CodexEfforts.SelectedItem = "high";
            }
            if (id == HermesProvider.Id) stage.View.GatewayLevels.SelectedItem = "high";
            if (id == OpenClawProvider.Id) stage.View.GatewayLevels.SelectedItem = "session-only";
            await stage.Controller.PrepareExitAsync();
        }

        async Task CheckSlowNativeHandshakeAsync(string id, HoodwinSettings baseline)
        {
            foreach (var outcome in new[] { "success", "cancel", HandshakeFixture.WrongId })
            {
                store.Save(baseline with { ConnectOnStartup = true, MinimizeToTrayWhenReady = true, HandshakeTimeoutSeconds = 1, SaveHistoryEnabled = false });
                var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var gate = Path.Combine(root, "hold-handshake");
                var modeFile = Path.Combine(root, "mode");
                if (id == CodexProvider.Id)
                {
                    File.Delete(gate + ".entered");
                    File.WriteAllText(gate, "");
                    if (outcome == HandshakeFixture.WrongId) File.WriteAllText(modeFile, outcome);
                }
                if (id == HermesProvider.Id)
                {
                    hermes.HoldHandshakeReply = held.Task;
                    if (outcome == HandshakeFixture.WrongId) hermes.Mode = outcome;
                }
                if (id == OpenClawProvider.Id)
                {
                    claw.HoldHandshakeReply = held.Task;
                    if (outcome == HandshakeFixture.WrongId) claw.Mode = outcome;
                }
                using var run = Launch();
                int before = Handshakes(id);
                var connecting = run.Window.StartAsync();
                Task? attaching = null;
                try
                {
                    await Until(() => run.SlowHandshakes.Count != 0 || connecting.IsCompleted);
                    check($"{id} {outcome}: the post-submission warning keeps one request, a hidden launcher and no error",
                        !connecting.IsCompleted && run.SlowHandshakes is [var warning] && warning.Contains("(1 s). Still waiting.") &&
                        run.Attention.Count == 0 && run.Errors.Count == 0 && !run.Window.Visible && Handshakes(id) == before + 1);
                    run.Window.OpenLauncher();
                    check($"{id} {outcome}: the launcher shows the warning with Cancel and hides Stop waiting",
                        run.View.Status.Text == run.SlowHandshakes.SingleOrDefault() && Equals(run.View.Primary.Content, "Cancel") &&
                        run.View.Stop.Visibility == System.Windows.Visibility.Collapsed && !run.Controller.ConnectionNeedsAttention);
                    if (outcome != HandshakeFixture.WrongId && run.Controller.CanAttach)
                    {
                        attaching = run.Controller.AttachAsync(run.Processes.Process);
                        await Until(() => run.Controller.CanQueueMessage);
                        await run.Controller.SendTextAsync("queued after handshake warning");
                        check($"{id} {outcome}: queued text stays local while the check is pending",
                            run.Controller.HasQueuedMessage && Handshakes(id) == before + 1);
                    }
                    if (outcome == "cancel")
                    {
                        Invoke(run.View.Primary);
                        await Until(() => run.Controller.CancellingConnection || !run.Controller.ConnectingFromLauncher);
                    }
                }
                finally
                {
                    held.TrySetResult();
                    hermes.HoldHandshakeReply = claw.HoldHandshakeReply = null;
                    if (id == CodexProvider.Id) File.Delete(gate);
                }
                try
                {
                    await connecting;
                    if (attaching != null) await attaching;
                    if (outcome == "success")
                    {
                        await Until(() => run.Controller.Conversation?.History.LastOrDefault()?.Complete == true);
                        check($"{id}: late acknowledgement connects and sends the queued message exactly once",
                            run.Controller.LauncherConnected && Handshakes(id) == before + 2 &&
                            run.Controller.Conversation!.History.Single().Failure == null && !run.Controller.HasQueuedMessage);
                    }
                    else if (outcome == "cancel")
                        check($"{id}: Cancel ignores the late reply and discards the queued send intent",
                            !run.Controller.LauncherConnected && run.Errors.Count == 0 && run.Attention.Count == 0 &&
                            Handshakes(id) == before + 1 && !run.Controller.HasQueuedMessage && run.Window.Visible);
                    else
                        check($"{id}: an invalid late acknowledgement reports a real startup failure",
                            !run.Controller.LauncherConnected && run.Errors.Count == 1 && Handshakes(id) == before + 1 &&
                            !run.Errors[0].Contains("Still waiting"));
                    check($"{id} {outcome}: the slow warning was emitted once and clears at the end of the attempt",
                        run.SlowHandshakes.Count == 1 && !run.View.Status.Text.Contains("Still waiting"));
                    await run.Controller.PrepareExitAsync();
                }
                finally
                {
                    if (id == CodexProvider.Id) File.WriteAllText(modeFile, "normal");
                    if (id == HermesProvider.Id) hermes.Mode = "";
                    if (id == OpenClawProvider.Id) claw.Mode = "";
                }
            }
        }

        async Task CheckSettingsAsync(string id, HoodwinSettings baseline, ProviderDraft draft)
        {
            foreach (bool automatic in new[] { false, true })
            foreach (bool minimize in new[] { false, true })
            {
                store.Save(baseline with { ConnectOnStartup = automatic, MinimizeToTrayWhenReady = minimize });
                int before = Handshakes(id);
                using var run = Launch();
                int handshakesAtReady = -1;
                run.Controller.ReadyForAttachment += () => handshakesAtReady = Handshakes(id);
                await run.Window.StartAsync();
                if (!automatic)
                {
                    await Until(() => run.View.Primary.IsEnabled);
                    check($"{id} manual start waits with the restored chat", run.Window.Visible && run.Notifications == 0 && Handshakes(id) == before);
                    Invoke(run.View.Primary);
                }
                await Until(() => Equals(run.View.Primary.Content, "Disconnect"));
                var saved = store.Load();
                int expectedNotifications = minimize ? 1 : 0;
                check($"{id} automatic={automatic} minimize={minimize} confirms the prepared destination exactly once",
                    saved.ConversationId == draft.ChatId && saved.Scope == draft.Scope && run.Errors.Count == 0 &&
                    run.ReadyDuringHandshake && handshakesAtReady == before &&
                    run.BackgroundNotices == 0 && run.Attention.Count == 0 && Handshakes(id) == before + 1 &&
                    (id != CodexProvider.Id || run.Controller.ChatModelChoice == new CodexModelChoice("fixture-vision", "high")) &&
                    (id != HermesProvider.Id || hermes.Level("beta", draft.ChatId!) == "high") &&
                    (id != OpenClawProvider.Id || saved.OpenClawSessionId == "physical-b"));
                check($"{id} automatic={automatic} minimize={minimize} applies the preference to the ready notification and window",
                    run.Notifications == expectedNotifications && run.VisibleAtReady == !minimize && run.Window.Visible == !minimize);
                run.Window.OpenLauncher();
                check($"{id} tray reopens the connected session", run.Window.Visible && !run.View.Conversation.IsEnabled &&
                    Equals(run.View.Primary.Content, "Disconnect") && run.Notifications == expectedNotifications);
                Toggle(run.View.Startup);
                check($"{id} editing startup while connected affects only its saved preference", store.Load().ConnectOnStartup != automatic &&
                    store.Load().MinimizeToTrayWhenReady == minimize && run.Controller.LauncherConnected);
                await run.DisconnectAsync();
                check($"{id} Disconnect returns to green Ready to connect, visible and silent (status '{run.View.Status.Text}', visible {run.Window.Visible}, notifications {run.Notifications})",
                    run.View.Status.Text == "Ready to connect" && run.Window.Visible && run.Notifications == expectedNotifications);
                await run.Controller.PrepareExitAsync();
            }
        }

        async Task CheckCancellationAsync(string id, HoodwinSettings baseline)
        {
            store.Save(baseline with { ConnectOnStartup = true });
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = Path.Combine(root, "hold-handshake");
            if (id == webId) web.OnRelease = () => held.Task;
            if (id == CodexProvider.Id) { File.Delete(gate + ".entered"); File.WriteAllText(gate, ""); }
            if (id == HermesProvider.Id) hermes.BeforeReply = method => method == "prompt.submit" ? held.Task : Task.CompletedTask;
            if (id == OpenClawProvider.Id) claw.BeforeReply = method => method == "chat.send" ? held.Task : Task.CompletedTask;
            using (var cancel = Launch())
            {
                int before = Handshakes(id);
                var starting = cancel.Window.StartAsync();
                Task? attaching = null;
                try
                {
                    await Until(() => Handshakes(id) > before && cancel.Controller.CanAttach &&
                        (id != CodexProvider.Id || File.Exists(gate + ".entered")) &&
                        (id != webId || cancel.Controller.HandshakeStatus.StartsWith("Verified")));
                    check($"{id} automatic connection announces and hides at handshake start while Attach is available",
                        cancel.Notifications == 1 && !cancel.Window.Visible && cancel.BackgroundNotices == 0 && !cancel.View.Provider.IsEnabled && Equals(cancel.View.Primary.Content, "Cancel"));
                    cancel.Window.OpenLauncher();
                    check($"{id} reopening during automatic connection retains Cancel and the same locked destination",
                        Equals(cancel.View.Primary.Content, "Cancel") && !cancel.View.Conversation.IsEnabled &&
                        cancel.View.Startup.IsEnabled && cancel.Notifications == 1 && Handshakes(id) == before + 1);
                    Toggle(cancel.View.Startup);
                    check($"{id} toggling startup during the attempt preserves Cancel", !store.Load().ConnectOnStartup && cancel.Controller.ConnectingFromLauncher);
                    Toggle(cancel.View.Startup);
                    if (id == webId)
                    {
                        attaching = cancel.Controller.AttachAsync(cancel.Processes.Process);
                        check("A synthetic game can attach after the ready notification with the handshake pending",
                            cancel.Controller.GameReady && cancel.Notifications == 1 && cancel.Window.Visible);
                    }
                    Invoke(cancel.View.Primary);
                    await Until(() => cancel.Controller.CancellingConnection || !cancel.Controller.ConnectingFromLauncher);
                }
                finally
                {
                    held.TrySetResult(); web.OnRelease = null; claw.BeforeReply = hermes.BeforeReply = null;
                    if (id == CodexProvider.Id) File.Delete(gate);
                }
                await starting;
                if (attaching != null) await attaching;
                await Until(() => cancel.View.Primary.IsEnabled && cancel.Controller.PickerReady);
                check($"{id} late completion after explicit Cancel stays disconnected, visible and silent",
                    cancel.Notifications == 1 && cancel.Attention.Count == 0 && cancel.Errors.Count == 0 && cancel.Window.Visible && !cancel.Controller.LauncherConnected &&
                    cancel.View.Status.Text == "Ready to connect" && store.Load().ConnectOnStartup && Handshakes(id) == before + 1);
                await cancel.Controller.PrepareExitAsync();
            }
        }

        async Task CheckUnavailableAsync(string id, HoodwinSettings baseline, ProviderDraft draft)
        {
            var missing = id == OpenClawProvider.Id ? draft with { BackingSessionId = "replaced-id" } :
                id == HermesProvider.Id ? draft with { Scope = draft.Scope with { AgentId = "gone" } } :
                draft with { ChatId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" };
            store.Save(baseline.WithLauncherChoice(missing) with { ConnectOnStartup = true });
            using (var failed = Launch())
            {
                int before = Handshakes(id);
                await failed.Window.StartAsync();
                string reason = id switch { HermesProvider.Id => "agent or profile", OpenClawProvider.Id => "session changed", _ => "saved conversation is unavailable" };
                check($"{id} unavailable saved choice opens one owned error with its actual reason",
                    failed.Errors.Count == 1 && failed.Attention.SequenceEqual(failed.Errors) && failed.Errors[0].Contains(reason) && failed.ErrorOwnedByVisibleLauncher && failed.Window.Visible &&
                    failed.Notifications == 0 && failed.View.Conversation.SelectedItem == null && Handshakes(id) == before &&
                    (id != HermesProvider.Id || failed.Controller.PickerScope.AgentId == "alpha"));
                failed.Window.OpenLauncher();
                await failed.Controller.MonitorAsync();
                check($"{id} manual recovery stays available after dismissal without repeating the startup error", failed.View.Conversation.IsEnabled &&
                    failed.Errors.Count == 1 && failed.Attention.Count == 1 && Handshakes(id) == before);
                await failed.Controller.PrepareExitAsync();
            }
        }

        async Task CheckCodexRecoveryAsync(HoodwinSettings baseline)
        {
            File.WriteAllText(Path.Combine(root, "mode"), "signed-out");
            var loginGate = Path.Combine(root, "hold-login");
            File.WriteAllText(loginGate, "");
            using (var signedOut = Launch())
            {
                var starting = signedOut.Window.StartAsync();
                try
                {
                    await Until(() => File.Exists(loginGate + ".entered"));
                    Toggle(signedOut.View.Startup);
                    check("Local Codex login opens automatically and preserves an editable startup preference",
                        signedOut.Window.Enabled && signedOut.Controller.SigningIn && Equals(signedOut.View.Primary.Content, "Sign in") &&
                        !store.Load().ConnectOnStartup && signedOut.Notifications == 0);
                    signedOut.Window.OwnedForms.Single(f => f.Text.Contains("Sign in")).Close();
                    await starting;
                    check("Explicitly closing Codex login keeps Hoodwin open without reporting a startup failure",
                            signedOut.Errors.Count == 0 && signedOut.Attention.Count == 0 && signedOut.Notifications == 0 && signedOut.Window.Visible &&
                        Equals(signedOut.View.Primary.Content, "Sign in") && signedOut.View.Primary.IsEnabled);
                }
                finally { File.Delete(loginGate); }
                await signedOut.Controller.PrepareExitAsync();
            }
            File.WriteAllText(Path.Combine(root, "mode"), "normal");
            store.Save(baseline with { ConnectOnStartup = true, MinimizeToTrayWhenReady = false });
            using var busy = Launch();
            int before = Handshakes(CodexProvider.Id);
            using (File.Open(Path.Combine(root, thread + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                await busy.Window.StartAsync();
            check("A busy Codex writer reports the recovery action in the startup dialog and tray", busy.Errors.Count == 1 && busy.Attention.SequenceEqual(busy.Errors) &&
                busy.Errors[0].Contains("quit the Codex desktop app") && busy.Window.Visible && busy.Notifications == 0 && Handshakes(CodexProvider.Id) == before);
            Invoke(busy.View.Primary);
            await Until(() => Equals(busy.View.Primary.Content, "Disconnect"));
            check("Manual retry after writer release connects silently with automatic minimize off", busy.Notifications == 0 &&
                busy.Window.Visible && busy.Errors.Count == 1 && busy.Attention.Count == 1 && Handshakes(CodexProvider.Id) == before + 1);
            await busy.Controller.PrepareExitAsync();
        }

        async Task CheckSignInAsync(string id, ProviderDraft draft)
        {
            login.State = id == webId ? "signIn" : "signedIn";
            hermes.RequireGrant = id == HermesProvider.Id;
            claw.Mode = id == OpenClawProvider.Id ? "needs-pair" : "";
            using var auth = Launch();
            int before = Handshakes(id);
            var starting = auth.Window.StartAsync();
            await Until(() => auth.Controller.SigningIn);
            if (id == webId)
            {
                SendMessageW(auth.Window.Handle, 0x112, 0xF060, CaptionClosePoint(auth.Window));
                check("Closing the main window during automatic sign-in suppresses the still-running reminder",
                    !auth.Window.Visible && auth.BackgroundNotices == 0 && auth.Notifications == 0);
                auth.Window.OpenLauncher();
            }
            Toggle(auth.View.Startup);
            check($"{id} sign-in keeps the actual launcher editable for startup only",
                auth.Window.Enabled && auth.View.Startup.IsEnabled && !store.Load().ConnectOnStartup &&
                Equals(auth.View.Primary.Content, "Sign in") && !auth.View.Provider.IsEnabled && auth.Notifications == 0 && Handshakes(id) == before);
            if (id == webId)
            {
                login.State = "signedIn";
                bool sidebarReady = false;
                login.PageAt = path => new("signedIn", sidebarReady ? login.Chats : [], path);
                var polling = auth.Controller.MonitorAsync();
                await Until(() => auth.Controller.PickerReady && auth.Controller.PickerBusy);
                check("Delayed ChatGPT sidebar after login sends nothing before the saved row is verified",
                    auth.View.Conversation.SelectedItem == null && Handshakes(id) == before && auth.Notifications == 0);
                sidebarReady = true;
                await polling;
                login.PageAt = null;
            }
            else if (id == HermesProvider.Id)
            {
                var dialog = Application.OpenForms.Cast<Form>().Single(f => f.Text.StartsWith("Sign in to Hermes"));
                HermesSignInDriver.UseLink(dialog, new Uri(hermes.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri);
            }
            else
            {
                var dialog = Application.OpenForms.OfType<OpenClawSignInForm>().Single();
                var fields = (OpenClawSignInView)dialog.Controls.OfType<ElementHost>().Single().Child;
                var previousChecks = claw.Count("connect");
                Invoke(fields.Submit);
                await Until(() => claw.Count("connect") == previousChecks + 1 && fields.Submit.IsEnabled);
                check("Pending device pairing remains actionable without an error dialog or notification",
                    dialog.Visible && auth.Errors.Count == 0 && auth.Notifications == 0 && Handshakes(id) == before);
                claw.Mode = "";
                Invoke(fields.Submit);
            }
            await starting;
            check($"{id} authorization resumes the original startup intent despite a preference change",
                auth.Controller.LauncherConnected && auth.Notifications == 0 && auth.Window.Visible && auth.Errors.Count == 0 &&
                auth.Controller.Settings.Scope == draft.Scope && auth.Controller.Settings.ConversationId == draft.ChatId && Handshakes(id) == before + 1);
            await auth.Controller.PrepareExitAsync();
            using var next = Launch();
            await next.Window.StartAsync();
            check($"{id} next launch honors the saved off value", !next.Controller.LauncherConnected && next.Notifications == 0 && next.Window.Visible &&
                Handshakes(id) == before + 1 && next.View.Startup.IsChecked == false);
            await next.Controller.PrepareExitAsync();
        }
    }

    static async Task CheckWebStartupRacesAsync(Func<StartupRun> launch, SettingsStore store, HoodwinSettings baseline,
        LoginBrowser login, LifecycleSelfTest.FakeBrowser web, LifecycleSelfTest.FakeBrowser gameplay, Action<string, bool> check)
    {
        var settings = store.Load();
        bool hydrated = false;
        login.PageAt = path => new("signedIn", hydrated ? login.Chats : [], path);
        int before = web.Requests.Count;
        using (var superseded = launch())
        {
            var starting = superseded.Window.StartAsync();
            await Until(() => superseded.Controller.PickerBusy && superseded.View.NewChat.IsEnabled);
            Toggle(superseded.View.NewChat);
            hydrated = true;
            await starting;
            check("A player choice supersedes delayed startup without connecting, creating, notifying or hiding",
                superseded.View.NewChat.IsChecked == true && superseded.Window.Visible && superseded.Errors.Count == 0 &&
                superseded.Notifications == 0 && web.Requests.Count == before);
            await superseded.Controller.PrepareExitAsync();
        }
        login.PageAt = path => path == "/c/" + Created ? new("signedIn", [], path) : new("signedIn", [new(Saved, "A")], "/");
        store.Save(baseline with { ConnectOnStartup = true, HandshakeTimeoutSeconds = 1 });
        using (var slow = launch())
        {
            web.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var starting = slow.Window.StartAsync();
            try
            {
                await Until(() => slow.SlowHandshakes.Count != 0 || starting.IsCompleted);
                check("Off-sidebar B receives one handshake and its warning notifies the tray without opening the launcher",
                    !starting.IsCompleted && !slow.Window.Visible && slow.BackgroundNotices == 0 && slow.Notifications == 1 &&
                    slow.Errors.Count == 0 && slow.Attention.Count == 0 && slow.SlowHandshakes is [var warning] &&
                    warning.Contains("(1 s). Still waiting.") && web.Requests.Count == before + 1 && web.Requests.Last().ConversationId == Created);
                slow.Window.OpenLauncher();
                check("Reopening a slow automatic ChatGPT connection shows the warning and the regular Cancel action",
                    slow.View.Status.Text == slow.SlowHandshakes.SingleOrDefault() && Equals(slow.View.Primary.Content, "Cancel") &&
                    slow.View.Stop.Visibility == System.Windows.Visibility.Collapsed);
            }
            finally { web.HandshakeGate?.TrySetResult(true); web.HandshakeGate = null; login.PageAt = null; }
            await starting;
            check("A late ChatGPT handshake succeeds once and clears the warning", slow.Controller.LauncherConnected &&
                slow.SlowHandshakes.Count == 1 && slow.Errors.Count == 0 && slow.Attention.Count == 0 &&
                Equals(slow.View.Primary.Content, "Disconnect") && !slow.View.Status.Text.Contains("Still waiting"));
            await slow.DisconnectAsync();
            web.FailHandshake = true;
            Invoke(slow.View.Primary);
            await Until(() => slow.Attention.Count == 1 && slow.Controller.PickerReady && slow.View.Primary.IsEnabled);
            check("Manual handshake failure reopens the launcher and sends one attention notification with the actual cause",
                slow.Window.Visible && slow.Errors.Count == 0 && slow.Attention.Last().Contains("Local handshake failure") &&
                slow.BackgroundNotices == 0 && slow.Notifications == 2);
            await slow.Controller.PrepareExitAsync();
        }
        store.Save(baseline with { ConnectOnStartup = true, MinimizeToTrayWhenReady = true });
        login.State = "signIn";
        using (var denied = launch())
        {
            var starting = denied.Window.StartAsync();
            await Until(() => denied.Controller.SigningIn);
            login.Error = "The fixture authorization service is unavailable.";
            try { await denied.Controller.MonitorAsync(); await starting; }
            finally { login.Error = null; login.State = "signedIn"; }
            check("A terminal sign-in error closes login, explains its cause once and leaves Sign in available",
                !login.SignInVisible && denied.Errors.Count == 1 && denied.Errors[0].Contains("fixture authorization service") &&
                denied.Window.Visible && denied.Notifications == 0 && denied.Attention.SequenceEqual(denied.Errors) && Equals(denied.View.Primary.Content, "Sign in") && denied.View.Primary.IsEnabled);
            await denied.Controller.PrepareExitAsync();
        }
        using (var pending = launch())
        {
            web.HandshakeGate = new();
            gameplay.User.UploadReady = new();
            try
            {
                var starting = pending.Window.StartAsync();
                await Until(() => pending.Controller.CanAttach);
                var attach = pending.Controller.AttachAsync(pending.Processes.Process);
                await Until(() => pending.Controller.CanSend);
                await pending.Controller.SendTextAsync("An explicitly queued fixture turn");
                check("An early Attach and a waiting turn use the connection announced at handshake start",
                    pending.Controller.HasQueuedMessage && pending.Notifications == 1 && !pending.Window.Visible);
                pending.Window.OpenLauncher();
                web.HandshakeGate.SetResult(true);
                await Until(() => gameplay.User.LastRequest != null);
                check("Handshake completion leaves a manually reopened launcher visible without another notification",
                    pending.Notifications == 1 && pending.Window.Visible && pending.BackgroundNotices == 0);
                check("The tray reopens with Disconnect while an ordinary reply is pending",
                    Equals(pending.View.Primary.Content, "Disconnect") && !pending.View.Conversation.IsEnabled);
                gameplay.User.UploadReady.SetResult(true);
                await Task.WhenAll(attach, starting);
                check("Completion of the queued turn keeps the reopened launcher visible and silent",
                    pending.Notifications == 1 && pending.Errors.Count == 0 && pending.Window.Visible);
            }
            finally { web.HandshakeGate = null; gameplay.User.UploadReady?.TrySetResult(true); gameplay.User.UploadReady = null; }
            await pending.Controller.PrepareExitAsync();
        }
        store.Save(settings);
    }
}
