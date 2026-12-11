internal static class CodexChecks
{
    const string WebChat = "12345678-1234-1234-1234-123456789abc";
    internal static async Task RunAsync(string root, Action<string, bool> check)
    {
        var wire = Directory.CreateDirectory(Path.Combine(root, "wire")).FullName;
        var working = Directory.CreateDirectory(Path.Combine(root, "working folder")).FullName;
        var privateDir = Directory.CreateDirectory(Path.Combine(root, "private")).FullName;
        var mode = Path.Combine(root, "mode");
        void Mode(string value) => File.WriteAllText(mode, value);
        string[] Wire() => Directory.GetFiles(wire).Select(File.ReadAllText).ToArray();
        int Count(string method) => Wire().Count(line => line == method);
        var fixtureExe = Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe");
        var previousRoot = Environment.GetEnvironmentVariable(CodexFixtureServer.RootVariable);
        Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, root);
        Mode("normal");
        File.WriteAllText(CodexFixtureServer.Store(root, CodexFixtureServer.Existing), working);
        File.WriteAllText(CodexFixtureServer.Store(root, CodexFixtureServer.Other), root);
        var settings = new SettingsStore(Path.Combine(privateDir, "settings.json"));
        settings.Save(new() { ConversationId = WebChat, SaveHistoryEnabled = true });
        var processes = new Stage3SelfTest.FakeProcesses();
        var web = new LifecycleSelfTest.FakeBrowser();
        var cli = new CodexCli(() => [], _ => Task.FromResult<string?>(null));
        var relocated = new CodexCli(() => [fixtureExe + ".missing"], _ => Task.FromResult<string?>(fixtureExe))
            { ManualPath = fixtureExe + ".old" };
        var local = new CodexProvider(cli, privateDir);
        var catalog = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()), local);
        var feed = new UserConversation(catalog, TestProfile.Create(privateDir));
        SetupController Controller(UserConversation conversation) => new(catalog, settings,
            new ServiceCoordinator(catalog, Path.Combine(privateDir, "service.json")),
            new GameSessions(processes, Path.Combine(privateDir, "game.json")), conversation);
        var controller = Controller(feed);
        try
        {
            check("A moved executable falls back to the installed-package candidate and displays only its version",
                await relocated.FindAsync(CancellationToken.None) == fixtureExe && relocated.Status == "Found Codex CLI 0.171.0-fixture");
            await controller.StartAsync();
            await controller.AttachAsync(processes.Process);
            web.DelayedUser = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var sending = controller.SendTextAsync("Previous provider question");
            await Until(() => feed.History.LastOrDefault()?.Response == "Owned fragment");
            check("Connected launcher cannot change the destination while a reply is active", !controller.CanEditDestination);
            web.Fail();
            await controller.BrowseAsync(local.DefaultScope);
            check("Missing CLI offers manual selection after the active provider fails", controller.CliNeedsPath &&
                controller.CliStatus == "Local Codex was not found." && !controller.GameReady && controller.Games?.Current != null);
            var observed = new List<string>();
            cli.Changed += () => observed.Add(cli.Status);
            await controller.SelectExecutableAsync(fixtureExe + ".missing", true);
            check("Invalid manual selection remains actionable and is not persisted", controller.CliNeedsPath && settings.Load().CodexExecutable == null);
            await controller.SelectExecutableAsync(fixtureExe, true);
            check("Manual discovery validates CLI version and stdio, reports progress and saves the path privately",
                observed.Contains("Checking selected file…") && observed.Contains("Searching for local Codex…") &&
                controller.CliStatus == "Found Codex CLI 0.171.0-fixture" && settings.Load().CodexExecutable == fixtureExe);
            check("Picker lists two pages by title and folder for one account without resuming or reading turns",
                controller.PickerReady && controller.PickerAgents.Count == 1 && controller.PickerChats.Count == 2 &&
                controller.PickerChats.All(c => c.Title == "Same title") && controller.PickerChats.Select(c => c.WorkingDirectory).Distinct().Count() == 2 &&
                Count("thread/list") == 2 && Count("thread/resume") == 0 && Count("turn/start") == 0);
            await controller.CloseChatPickerAsync();
            check("Cancelling Codex browsing preserves the saved ChatGPT selection", settings.Load().ConversationId == WebChat && !controller.GameReady);
            await controller.OpenChatPickerAsync();
            await controller.BrowseAsync(local.DefaultScope);
            var switching = controller.ConnectFromLauncherAsync(false, CodexFixtureServer.Existing);
            web.DelayedUser.SetResult(true);
            await Task.WhenAll(sending, switching);
            check("Confirmed cross-provider switch detaches and rejects late ChatGPT content", controller.Games?.Current == null &&
                controller.HandshakeStatus == "Verified · Fixture Codex" && feed.History.All(t => t.Response != "Late reply"));
            check("The Codex turn asks the replying assistant for its own name",
                Wire().Any(line => line.StartsWith("input ") && IdentitySelfTest.AsksForAssistantName(line)));
            await controller.AttachAsync(processes.Process);
            var fragments = new List<string>();
            feed.Changed += () => { if (feed.History.LastOrDefault() is { } turn) fragments.Add(turn.Response); };
            using (var trace = new TurnActivityTrace(feed))
            {
                await controller.SendTextAsync("Question");
                check("Owned Codex items publish reasoning, search, editing, command and writing in order",
                    trace.Settled(AgentActivity.Thinking, AgentActivity.SearchingWeb, AgentActivity.EditingFiles,
                        AgentActivity.RunningCommand, AgentActivity.Writing));
            }
            using var pixels = new Bitmap(320, 180);
            using var drawing = Graphics.FromImage(pixels);
            using var png = new MemoryStream();
            using var jpeg = new MemoryStream();
            drawing.Clear(Color.White);
            foreach (var x in new[] { 25, 125, 225 })
                drawing.FillPolygon(Brushes.Purple, new Point[] { new(x, 130), new(x + 35, 48), new(x + 70, 130) });
            pixels.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            drawing.Clear(Color.Gold);
            drawing.FillEllipse(Brushes.Teal, 40, 40, 95, 95);
            drawing.FillEllipse(Brushes.Teal, 185, 40, 95, 95);
            pixels.Save(jpeg, System.Drawing.Imaging.ImageFormat.Jpeg);
            File.WriteAllBytes(Path.Combine(root, "captioned.png"), png.ToArray());
            File.WriteAllBytes(Path.Combine(root, "prefix-only.jpg"), jpeg.ToArray());
            await controller.SendImageAsync(controller.InteractionChat!, "Caption", new(png.ToArray(), "image.png", "image/png", "fixture"));
            await controller.SendImageAsync(controller.InteractionChat!, "", new(jpeg.ToArray(), "image.jpg", "image/jpeg", "fixture"));
            var turns = feed.History.ToArray();
            foreach (var turn in turns) await feed.Buffer.LoadTextAsync(turn, CancellationToken.None);
            var input = Wire().Where(line => line.StartsWith("input ", StringComparison.Ordinal)).ToArray();
            check("One chronological feed retains the interrupted ChatGPT fragment followed by three Codex answers",
                turns.Length == 4 && turns[0].Response == "Owned fragment" && turns[0].Failure == OrdinaryTurnFailure.ObservationInterrupted &&
                turns.Skip(1).All(t => t.Chat == CodexFixtureServer.Existing && t.Complete && t.GenerationComplete && t.Failure == null && t.Response == "Owned answer."));
            check("Gameplay submits the exact text, caption and prefix-only image payloads", input.Count(line => line.EndsWith("[Hoodwin | game=fixture-game] Question")) == 1 &&
                input.Count(line => line.EndsWith("[Hoodwin | game=fixture-game] Caption")) == 1 &&
                input.Count(line => line.EndsWith("[Hoodwin | game=fixture-game]")) == 1 &&
                Wire().Contains("image " + Convert.ToHexString(png.ToArray())) && Wire().Contains("image " + Convert.ToHexString(jpeg.ToArray())) &&
                !Directory.EnumerateFiles(Path.Combine(privateDir, "codex-input")).Any());
            check("Streaming exposes the owned answer fragment and excludes commentary, partial answers and other turns",
                fragments.Contains("Owned") && !fragments.Any(x => x.Contains("PRIVATE") || x.Contains("INTERIM") || x.Contains("FOREIGN")));
            var loading = false;
            feed.Changed += () => loading |= feed.History.LastOrDefault() is { Activity.Kind: AgentActivity.GeneratingImage } row &&
                row.ResponseImages.Any(image => image.State == "loading");
            foreach (var modeName in new[] { "media-inline", "media-file", "media-missing" })
            {
                Mode(modeName);
                await controller.SendTextAsync(modeName);
                var row = feed.History.Last();
                check(modeName + " keeps one owned image and settles a text or image-only reply",
                    loading && row.Complete && row.GenerationComplete && row.Failure == null && row.ResponseImages is [{ Id: "picture" } image] &&
                    (modeName == "media-missing" ? image.State == "unavailable" : image.State == "ready" && image.PixelWidth == pixels.Width) &&
                    (modeName == "media-file" ? row.Response == "Owned answer." : row.Response.Length == 0));
                loading = false;
            }
            Mode("media-gallery");
            await controller.SendTextAsync("Generated gallery");
            var gallery = feed.History.Last();
            check("All twelve native generation items survive the final turn snapshot in order",
                gallery.GenerationComplete && gallery.Failure == null &&
                gallery.ResponseImages.Select(image => image.Id).SequenceEqual(Enumerable.Range(0, 12).Select(n => $"picture-{n}")) &&
                gallery.ResponseImages.All(image => image.State == "ready" && image.PixelWidth == pixels.Width));
            Mode("markdown-picture");
            await controller.SendTextAsync("image reference");
            var referenced = feed.History.Last();
            check("A final Markdown image reference without output bytes produces a placeholder and skips a code example",
                referenced is { Failure: null, ResponseImages: [{ State: "unavailable" }] });
            Mode("media-inline");
            await controller.SendTextAsync("viewer");
            var viewerTurn = feed.History.Last();
            var view = new ResponseImagesView(200);
            view.Present(viewerTurn.ResponseImages, feed.Buffer.Images, viewerTurn.ProviderDisplayName);
            var imageWindow = new System.Windows.Window { Content = view, Width = 400, Height = 300,
                ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            try {
                imageWindow.Show();
                imageWindow.UpdateLayout();
                var slot = view.Children.OfType<HistoryImageSlot>().Single();
                for (int attempt = 0; attempt < 200 && !slot.ShowingImage; attempt++) await Task.Delay(10);
                check("The shared chat image control displays pixels from the owned Codex image", slot.ShowingImage);
            } finally { view.Clear(); imageWindow.Close(); }
            Mode("normal");
            var textModel = local.Channel.FindModel("text-model")!;
            await controller.DisconnectAsync();
            await controller.BrowseAsync(local.DefaultScope);
            await controller.ConnectFromLauncherAsync(false, CodexFixtureServer.Existing, new(textModel.Name, "high"));
            check("Connecting with an edited model rechecks the verified agent and waits for attachment",
                controller.AgentName == "Fixture Text" && controller.Games?.Current == null);
            await controller.AttachAsync(processes.Process);
            var countBeforeModel = Count("turn/start");
            await controller.SendImageAsync(controller.InteractionChat!, "text-only model", new(png.ToArray(), "image.png", "image/png", "fixture"));
            check("Image input follows the new model before dispatch", Count("turn/start") == countBeforeModel && feed.History.Last().Failure == OrdinaryTurnFailure.ImageUnsupported);
            await controller.SendTextAsync("model change");
            check("The same chat sends the chosen model and reasoning on its next turn",
                Wire().Contains("choice " + CodexFixtureServer.Existing + " text-model high") && feed.History.Last().Failure == null);
            Mode("busy");
            var before = Count("turn/start");
            await controller.SendTextAsync("busy");
            check("Known busy thread rejects Send before dispatch", Count("turn/start") == before && feed.History.Last().Failure == OrdinaryTurnFailure.GenerationInProgress);
            foreach (var failure in new[] { "race", "mixed", "unphased", "failed-final" })
            {
                Mode(failure);
                await controller.SendTextAsync(failure);
                check(failure + " cannot complete or interrupt a foreign or uncertain turn",
                    feed.History.Last().Complete && feed.History.Last().Failure != null && Count("turn/interrupt") == 0 && controller.CanSend);
            }
            Mode("unclaimed");
            var unclaimed = controller.SendTextAsync("cancel before ownership");
            await Until(() => Wire().Contains("unclaimed response"));
            controller.CancelMessageOperation();
            await unclaimed;
            check("Cancelling before ownership proof stops observation without a remote interrupt", Count("turn/interrupt") == 0 &&
                feed.History.Last().Failure == OrdinaryTurnFailure.ReplyUnconfirmed && controller.CanSend);
            Mode("hold");
            var waiting = controller.SendTextAsync("cancel me");
            await Until(() => feed.Pending?.MessageId != null);
            var receipt = feed.Pending;
            web.LateUserUpdate!();
            check("A delayed ChatGPT callback during an owned Codex turn cannot change its receipt or response",
                feed.Pending == receipt && feed.History.Last().Response.Length == 0);
            controller.CancelMessageOperation();
            await waiting;
            check("Explicit cancellation interrupts only the verified thread and turn and releases the next Send",
                Count("turn/interrupt") == 1 && feed.Pending == null && controller.CanSend && feed.History.Last().Failure == OrdinaryTurnFailure.ReplyInterrupted);
            await controller.DisconnectAsync();
            Mode("normal");
            await controller.ConnectAsync();
            await controller.AttachAsync(processes.Process);
            Mode("lost-reply");
            before = Count("turn/start");
            await controller.SendTextAsync("once only");
            check("A closed pipe settles the submitted row as failed and never replays it", Count("turn/start") == before + 1 &&
                feed.History.Last().Failure != null && Wire().Count(line => line.EndsWith(" once only")) == 1);
            await controller.DisconnectAsync();
            Mode("normal");
            await controller.SetSaveHistoryAsync(false);
            async Task Create()
            {
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.BrowseAsync(local.DefaultScope);
                await controller.ConnectFromLauncherAsync(true, "", newFolder: working);
            }
            before = Count("turn/start");
            await Create();
            var newId = settings.Load().ConversationId;
            check("History-off creation introduces Hoodwin, names the persisted thread and completes its separate handshake",
                newId != null && Count("turn/start") == before + 2 && Count("thread/name/set") == 1 &&
                settings.Load().ConversationTitle == ServiceCoordinator.SuggestedTitle && Wire().Count(line => line.EndsWith(ServiceCoordinator.Introduction)) == 1 &&
                Wire().Contains("create " + newId + " text-model high") && controller.HandshakeStatus == "Verified · Fixture Text" &&
                File.ReadAllText(CodexFixtureServer.Store(root, newId)) == working && !settings.Load().SaveHistoryEnabled);
            check("The new thread inherits the last confirmed pair before introduction and keeps it after resume",
                controller.ChatModelChoice == new CodexModelChoice("text-model", "high") &&
                Wire().Count(line => line == "choice " + newId + " text-model high") == 2 &&
                settings.Load().CodexChatModels.ContainsKey(controller.Settings.Scope.AccountOrEndpoint + "/" + CodexFixtureServer.Existing));
            check("Service handling never appends an ordinary row", !feed.History.Any(t => t.Text.Contains("Hoodwin service")));
            await controller.DisconnectAsync();
            await controller.OpenChatPickerAsync();
            check("Released synthetic thread is discoverable in the same working directory", controller.PickerChats.Any(c => c.Id == newId && c.WorkingDirectory == working));
            await controller.CloseChatPickerAsync();
            using (File.Open(Path.Combine(root, newId + ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                before = Count("turn/start");
                var resumeCount = Count("thread/resume");
                await controller.ConnectAsync();
                await controller.MonitorAsync();
                check("A busy chat asks the user to quit Codex and retry Connect without polling or sending",
                    controller.Message.Contains("This chat is in use. Please quit the Codex desktop app, then press FOX IT! again.") &&
                    controller.CanConnect && !controller.Busy && Count("thread/resume") == resumeCount + 1 &&
                    Count("turn/start") == before && Count("thread/queue/add") == 0);
            }
            await controller.ConnectAsync();
            check("Manual Connect resumes the same chat after the other client exits",
                controller.HandshakeStatus == "Verified · Fixture Text" && controller.Settings.ConversationId == newId);
            await controller.DisconnectAsync();
            controller.Dispose();
            feed = new(catalog, TestProfile.Create(privateDir));
            controller = Controller(feed);
            await controller.StartAsync();
            check("Restart restores the confirmed account, folder and thread after the writer releases it",
                controller.HandshakeStatus == "Verified · Fixture Text" && controller.Settings.ConversationId == newId &&
                controller.Settings.WorkingDirectory == working && controller.Settings.Scope.ProviderId == "codex");
            var defaultFolder = Path.Combine(privateDir, "codex-workspace");
            string? previousChat = newId;
            foreach (var attempt in new[] { "first", "second" })
            {
                await controller.DisconnectAsync();
                await controller.BrowseAsync(local.DefaultScope);
                await controller.ConnectFromLauncherAsync(true, "");
                var destination = settings.Load();
                check(attempt + " default creation starts a distinct thread in the same private workspace",
                    destination.ConversationId is { } id && id != previousChat && destination.WorkingDirectory == defaultFolder &&
                    Directory.Exists(defaultFolder) && File.ReadAllText(CodexFixtureServer.Store(root, id)) == defaultFolder &&
                    controller.HandshakeStatus == "Verified · Fixture Text");
                previousChat = destination.ConversationId;
            }
            await controller.DisconnectAsync();
            Mode("other-account");
            before = Count("turn/start");
            await controller.ConnectAsync();
            check("A different signed-in account cannot resume or send to the restored destination",
                controller.Message.Contains("not the signed-in account") && Count("turn/start") == before);
            Mode("signed-out");
            await controller.ConnectAsync();
            check("Signed-out CLI asks for native sign-in and keeps the detected version", controller.State == ConnectionState.SignInRequired &&
                controller.Message.Contains("local Codex client") && controller.CliStatus == "Found Codex CLI 0.171.0-fixture" && !controller.CliNeedsPath);
            Mode("normal");
            await controller.ConnectAsync();
            Mode(HandshakeFixture.WrongId);
            await Create();
            check("Persisted first input survives a handshake reply with the wrong request ID", settings.Load().ConversationId is { } persisted && persisted != newId &&
                File.Exists(CodexFixtureServer.Store(root, persisted)) && !controller.CanAttach && controller.Message.Contains("acknowledgement"));
            await HandshakeFixture.CheckRejectedRetries(controller, Mode, () => Count("turn/start"), check);
            Mode("lost-name");
            await Create();
            var unnamed = settings.Load().ProvisionalCodexThread;
            var inputCount = Count("turn/start");
            Mode("normal");
            await controller.ConnectAsync();
            check("A title failure recovers the provisional chat without repeating its introduction or creating another thread",
                unnamed != null && settings.Load().ConversationId == unnamed && settings.Load().ConversationTitle == ServiceCoordinator.SuggestedTitle &&
                Count("turn/start") == inputCount);
            Mode("lost-first");
            await Create();
            var provisional = settings.Load().ProvisionalCodexThread;
            check("Lost first input leaves only a provisional ID and reports unconfirmed creation",
                provisional != null && settings.Load().ConversationId == null && controller.Message.Contains("unconfirmed"));
            var starts = Count("thread/start");
            before = Count("turn/start");
            Mode("normal");
            controller.Dispose();
            feed = new(catalog, TestProfile.Create(privateDir));
            controller = Controller(feed);
            await controller.StartAsync();
            await controller.ConnectAsync();
            check("Restart and Connect can check the provisional ID without creating or replaying input",
                settings.Load().ProvisionalCodexThread == provisional && Count("thread/start") == starts &&
                Count("turn/start") == before && controller.Message.Contains("unconfirmed"));
        }
        finally
        {
            controller.Dispose();
            Environment.SetEnvironmentVariable(CodexFixtureServer.RootVariable, previousRoot);
        }
    }

    static async Task Until(Func<bool> condition)
    {
        var deadline = Environment.TickCount64 + 8000;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("The synthetic Codex exchange did not reach its expected state.");
            await Task.Delay(10);
        }
    }
}
