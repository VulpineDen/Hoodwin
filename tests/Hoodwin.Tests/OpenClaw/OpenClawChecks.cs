using System.Text.Json;

internal static class OpenClawChecks
{
    internal static async Task RunAsync(string directory, Action<string,bool> check)
    {
        using var gateway = new OpenClawFixture();
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { ConversationId = "12345678-1234-1234-1234-123456789abc", SaveHistoryEnabled = false });
        var target = new ProviderScope(OpenClawProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var processes = new Stage3SelfTest.FakeProcesses();
        SetupController Make(out UserConversation feed)
        {
            var web = new LifecycleSelfTest.FakeBrowser();
            var providers = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()),
                new OpenClawProvider(new(directory)));
            feed = new(providers, Path.Combine(directory, "user.json"));
            return new(providers, store, new ServiceCoordinator(providers, Path.Combine(directory,"service.json")),
                new GameSessions(processes, Path.Combine(directory,"game.json")), feed, manageLifecycle: true);
        }
        var controller = Make(out var feed);
        void Require(string name, bool pass)
        {
            check(pass ? name : name + " · " + controller.Message + " · " + controller.PickerMessage + " · " + string.Join(", ", gateway.Faults), pass);
        }
        int Sends() => gateway.Count("chat.send");
        async Task Browse(ProviderScope scope)
        {
            if (!controller.ChatPickerOpen) await controller.OpenChatPickerAsync();
            await controller.BrowseAsync(scope);
        }
        try
        {
            Require("Only TLS or a cleartext loopback address is accepted", OpenClawAccess.Endpoint("ws://remote.invalid") == null &&
                OpenClawAccess.Endpoint("wss://remote.invalid/path") != null && OpenClawAccess.Endpoint("ws://[::1]:18789") != null &&
                OpenClawAccess.Endpoint("wss://user:pass@remote.invalid") == null && OpenClawAccess.Endpoint("wss://remote.invalid/?token=x") == null);
            await controller.StartAsync();
            await controller.AttachAsync(processes.Process);
            new OpenClawAccess(directory).SaveCredential(gateway.Url, "bootstrapToken", "old-fixture-bootstrap");
            gateway.Mode = "needs-pair"; await Browse(target);
            Require("An unpaired device receives actionable authorization status", controller.PickerSignInRequired && controller.PickerMessage.Contains("Approve"));
            Require("A legacy bootstrap credential is omitted when the picker connects", gateway.Calls.Last(c => c.Method == "connect")
                .Args.Member("auth").ValueKind == JsonValueKind.Undefined);
            gateway.Mode = "no-custody"; await Browse(target);
            Require("Missing input custody blocks selection", !controller.PickerReady && controller.PickerMessage.Contains("custody"));
            gateway.Mode = "one-agent"; await Browse(target with { AgentId = null });
            Require("The picker explicitly selects the sole visible agent", controller.PickerReady && controller.PickerScope.AgentId == "alpha" &&
                controller.PickerChats.Single().BackingSessionId == "physical-a");
            gateway.Mode = ""; await Browse(target with { AgentId = null });
            Require("First connection with four agents selects the first and immediately loads its own chats", controller.PickerReady &&
                controller.PickerAgents.Count == 4 && controller.PickerScope.AgentId == controller.PickerAgents[0].Id &&
                controller.PickerChats.Single().BackingSessionId == "physical-a" && gateway.Count("sessions.create") == 0 && Sends() == 0);
            gateway.Mode = "no-agents"; await Browse(target);
            Require("A formerly visible agent cannot select or create a chat from an empty roster", !controller.PickerReady && controller.PickerMessage.Contains("no visible agents"));
            gateway.Mode = "no-create"; await Browse(target);
            await controller.NewChatAsync();
            Require("No creation capability still allows browsing writable sessions", controller.PickerReady && controller.ChatPickerOpen && gateway.Count("sessions.create") == 0);
            gateway.Mode = ""; await Browse(target with { AgentId = "alpha" });
            Require("Agent-scoped global key retains the physical ID", controller.PickerChats.Single() is { Id: "global", BackingSessionId: "physical-a" });
            await controller.CloseChatPickerAsync();
            Require("Cancelling browse preserves active provider and game without any OpenClaw send", controller.Games!.Current != null && !controller.Settings.Scope.Equals(target) && Sends() == 0);
            await Browse(target);
            Require("Second agent has its own global session", controller.PickerChats.Single().BackingSessionId == "physical-b");
            await controller.SelectAsync("global");
            Require("Confirmed change verifies the agent and detaches the game", controller.HandshakeStatus == "Verified · Fixture Claw" &&
                controller.Settings.OpenClawSessionId == "physical-b" && controller.Games.Current == null && Sends() == 1);
            await controller.AttachAsync(processes.Process);
            var pieces = new List<string>();
            feed.Changed += () => { if (feed.History.LastOrDefault() is { } turn) pieces.Add(turn.Response); };
            gateway.Mode = "queue";
            using (var trace = new TurnActivityTrace(feed))
            {
                await controller.SendTextAsync("hello");
                Require("Both OpenClaw event routes verify remapped execution before publishing active thinking and tools",
                    trace.Settled(AgentActivity.Thinking, AgentActivity.SearchingWeb, AgentActivity.GeneratingImage,
                        AgentActivity.EditingFiles, AgentActivity.RunningCommand, AgentActivity.Writing));
            }
            Require("Queued input executes under a different ID; source-projected empty final settles the owned transcript answer",
                feed.History is [{ Complete: true, Response: "Owned answer", Failure: null }] && pieces.Contains("Owned") && !pieces.Contains("foreign") && !pieces.Contains("OwnedOwned"));
            gateway.Mode = "";
            using var bitmap = new Bitmap(120, 128);
            var random = new Random(8);
            for (int x = 0; x < bitmap.Width; x++) for (int y = 0; y < bitmap.Height; y++) bitmap.SetPixel(x, y, Color.FromArgb(random.Next(0x1000000) | unchecked((int)0xff000000)));
            var image = ScreenshotEncoding.Encode(bitmap, "clipboard", controller.DraftImageBudget);
            Require("Lower negotiated decoded limit is applied by the draft encoder", image.Bytes.Length <= gateway.ImageLimit && image.Resized);
            await controller.SendImageAsync(controller.InteractionChat!, "caption", image);
            await controller.SendImageAsync(controller.InteractionChat!, "", image);
            var ordinary = gateway.Calls.Where(c => c.Method == "chat.send" && c.Args.Field("message")!.StartsWith("[Hoodwin |")).ToArray();
            Require("Text, captioned and prefix-only images go to the exact session with the draft bytes", ordinary.Length == 3 &&
                ordinary.Select(c => c.Args.Field("message")).SequenceEqual(["[Hoodwin | game=fixture-game] hello","[Hoodwin | game=fixture-game] caption","[Hoodwin | game=fixture-game]"]) &&
                ordinary.Skip(1).All(c => c.Args.Member("attachments")[0].Member("content").GetBytesFromBase64().SequenceEqual(image.Bytes) &&
                    c.Args.Field("sessionId") == "physical-b" && c.Bytes <= gateway.FrameLimit));
            Require("Each ordinary exchange appears once; service, foreign and duplicate frames stay out", feed.History.Count == 3 && feed.History.All(t => t.Failure == null && t.Complete && t.GenerationComplete && t.ProviderDisplayName == "OpenClaw" && t.Response == "Owned answer"));
            int before = Sends();
            var longCaption = new string('雪', 8000);
            feed.Draft = longCaption;
            bool cleared = false;
            await controller.SendImageAsync(controller.InteractionChat!, longCaption, image, () => cleared = true);
            Require("Late Unicode caption over the frame limit preserves the draft without a network send", Sends() == before && !cleared && feed.Draft == longCaption && feed.History.Count == 3);
            feed.Draft = "";
            var claw = controller.ActiveClaw!;
            var rpc = claw.Rpc;
            var id = Guid.NewGuid().ToString("N");
            string escaped = "[Hoodwin | game=fixture-game] \"雪\"";
            var boundary = OpenClawRpc.Serialize(id,"chat.send", OpenClawPayload.Parameters("global","beta","physical-b",id,escaped,image.Bytes,image.Mime)).Length;
            rpc.FrameLimit = boundary;
            Require("The exact encoded frame fits", OpenClawPayload.Fits(claw, escaped, image));
            rpc.FrameLimit--;
            Require("One byte below the encoded size is rejected", !OpenClawPayload.Fits(claw, escaped, image));
            rpc.FrameLimit = 1850;
            var smaller = ScreenshotEncoding.Encode(bitmap, "game", controller.DraftImageBudget);
            Require("Frame-limited encoding also respects base64 and the envelope", OpenClawPayload.Fits(claw, "[Hoodwin | game=fixture-game]", smaller));
            rpc.FrameLimit = gateway.FrameLimit;
            bool refused = false;
            try { ScreenshotEncoding.Encode(bitmap, "game", 1); } catch (IOException) { refused = true; }
            Require("An impossible image budget terminates at the smallest dimensions", refused);

            gateway.Image = image.Bytes;
            foreach (var mode in new[] { "directive-image", "managed-image", "inline-image", "denied-image", "caption-final-image" })
            {
                gateway.Mode = mode;
                int reads = gateway.ImageReads, downloads = gateway.Count("artifacts.download");
                await controller.SendTextAsync(mode);
                var turn = feed.History.Last();
                if (mode == "denied-image")
                    Require("A denied image keeps the caption and reports the Gateway status", turn is { Complete: true, Failure: null, Response: "Caption" }
                        && turn.ResponseImages is [{ State: "unavailable", UnavailableReason: "Image unavailable · OpenClaw HTTP 404" }]);
                else
                    Require(mode + " displays one owned image and the confirmed caption", turn.Failure == null && turn.GenerationComplete &&
                        turn.Response == (mode switch { "inline-image" => "", "caption-final-image" => "Updated caption", _ => "BitCraft region" }) && turn.ResponseImages is [{ State: "ready", PixelWidth: > 0 }] &&
                        gateway.ImageReads == reads + (mode == "inline-image" ? 0 : 1) && gateway.Count("artifacts.download") == downloads + (mode == "managed-image" ? 1 : 0));
            }

            gateway.Mode = "gallery-image";
            var beforeGallery = gateway.Calls.Count;
            await controller.SendTextAsync("Managed gallery");
            var managedGallery = feed.History.Last();
            Require("All twelve distinct managed attachments are downloaded in order and decoded",
                managedGallery.GenerationComplete && managedGallery.Failure == null && managedGallery.ResponseImages.Length == 12 &&
                managedGallery.ResponseImages.All(image => image is { State: "ready", PixelWidth: > 0 }) &&
                gateway.Calls.Skip(beforeGallery).Where(call => call.Method == "artifacts.download").Select(call => call.Args.Field("artifactId"))
                    .SequenceEqual(Enumerable.Range(0, 12).Select(n => $"gallery-{n}")));

            gateway.Mode = "folder-errors-image";
            await controller.SendTextAsync("Read scoped image failure reasons");
            var gallery = feed.History.Last();
            string?[] reasons = ["Image unavailable · OpenClaw HTTP 404 · Outside allowed folders",
                "Image unavailable · OpenClaw HTTP 404 · File not found in this session", "Image unavailable · OpenClaw HTTP 403 · Access denied for this session",
                "Image unavailable · OpenClaw HTTP 404", null];
            Require("The Gateway's scoped metadata distinguishes a blocked folder and a missing file while the remaining image renders",
                gallery.Complete && gallery.Failure == null && gallery.Response == "Pictures" && gallery.ResponseImages.LastOrDefault()?.State == "ready" &&
                gallery.ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));
            var archive = new DurableHistory(Path.Combine(directory, "media-policy-history"));
            var archived = new ChatTurn("fixture-folder-errors", gallery.Chat, "Read scoped image failure reasons") {
                Complete = true, Response = gallery.Response, ResponseImages = gallery.ResponseImages
            };
            await archive.SaveAsync(feed.Buffer, [archived]);
            Require("Each OpenClaw explanation survives reopening the saved gallery",
                (await archive.RestoreAsync(1)).Single().ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));

            gateway.Mode = "attachment-errors-image";
            await controller.SendTextAsync("Read structured attachment errors");
            var rejected = feed.History.Last();
            Require("Rejected and redacted attachments retain their own error slots alongside delivered media", rejected.Complete && rejected.Failure == null &&
                rejected.ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(["Attachment unavailable · OpenClaw · Invalid attachment reference",
                    "Attachment unavailable · OpenClaw · File not found", "Attachment unavailable · OpenClaw · File not found", null]) &&
                rejected.ResponseImages[^1].State == "ready");

            foreach (var mode in new[] { "queued-only", "running", "unacknowledged", "abort-race" })
            {
                gateway.Mode = mode == "abort-race" ? "running" : mode;
                var sent = Sends(); var aborts = gateway.Count("chat.abort");
                var sending = controller.SendTextAsync(mode);
                await Until(() => Sends() > sent && (mode == "unacknowledged" || (gateway.Mode == "running" ? feed.History.Last().Response == "Owned" : feed.Pending?.MessageId != null)));
                var submission = feed.Pending!.Id;
                if (mode == "queued-only") Require("OpenClaw started ACK alone stays waiting", feed.History.Last().Activity.Kind == AgentActivity.Waiting);
                if (mode == "abort-race") gateway.Mode = "compete-before-abort";
                controller.CancelMessageOperation();
                await sending;
                Require("Cancellation " + mode + " clears activity and targets only a proven executing run", feed.History.Last().Failure != null &&
                    feed.History.Last().Activity.Kind == AgentActivity.Waiting &&
                    (mode == "running" ? gateway.Count("chat.abort") == aborts + 1 && gateway.Calls.Last(c => c.Method == "chat.abort").Args.Field("runId") == "executing-" + submission &&
                        gateway.Calls.Last(c => c.Method == "chat.abort").Args.Field("sessionId") == "physical-b" : gateway.Count("chat.abort") == aborts));
            }
            gateway.Mode = "mixed"; await controller.SendTextAsync("mixed");
            Require("Competing input on the same execution fails the turn", feed.History.Last().Failure != null);
            gateway.Mode = "conflicting-projection";
            await controller.SendTextAsync("Check reply ownership before execution binding");
            Require("A projected final with an unconfirmed execution ID never reaches the feed",
                feed.History.Last().Failure != null && !pieces.Contains("Unrelated reply"));
            gateway.Mode = "running";
            var inFlight = controller.SendTextAsync("switch during reply");
            await Until(() => feed.History.Last().Response == "Owned");
            var interrupted = feed.History.Last();
            await Browse(target with { AgentId = "alpha" });
            int abortCount = gateway.Count("chat.abort");
            gateway.Mode = "late";
            await controller.SelectAsync("global");
            await inFlight;
            Require("Confirming another agent with the same key preserves the interrupted fragment, ignores its late final and detaches",
                controller.VerifiedAgentName == "Fixture Claw" && controller.Settings.OpenClawSessionId == "physical-a" && controller.Games.Current == null &&
                interrupted.Response == "Owned" && interrupted.Failure == OrdinaryTurnFailure.ObservationInterrupted &&
                gateway.Count("chat.abort") == abortCount && gateway.Calls.Count(c => c.Method == "chat.send" && c.Args.Field("message")!.EndsWith("switch during reply")) == 1);
            gateway.Mode = "";
            await Browse(target); await controller.SelectAsync("global");
            await controller.AttachAsync(processes.Process);
            gateway.Mode = "lost-send"; before = Sends(); await controller.SendTextAsync("once");
            Require("A lost acknowledgement fails once", feed.History.Last().Failure != null && Sends() == before + 1);
            gateway.Mode = ""; await controller.ConnectAsync();
            Require("Reconnect uses a fresh handshake and never replays an ordinary send", controller.VerifiedAgentName == "Fixture Claw" &&
                gateway.Calls.Count(c => c.Method == "chat.send" && c.Args.Field("message")?.EndsWith(" once") == true) == 1);

            await Browse(target); await controller.NewChatAsync(reasoningEffort: "high");
            var creation = gateway.Calls.Single(c => c.Method == "sessions.create").Args;
            Require("Explicit new-chat reasoning sets only the advertised level and inherits the administrator's model",
                creation.Field("thinkingLevel") == "high" && creation.Member("model").ValueKind == JsonValueKind.Undefined);
            var first = store.Load();
            Require("Explicit creation persists the key and physical ID with history disabled", !first.SaveHistoryEnabled && first.ConversationId != null &&
                first.OpenClawSessionId == gateway.Sessions[("beta",first.ConversationId)] && controller.VerifiedAgentName == "Fixture Claw");
            var prompts = gateway.Calls.Where(c => c.Method == "chat.send" && c.Args.Field("sessionKey") == first.ConversationId).Select(c => c.Args.Field("message")).ToArray();
            Require("Introduction precedes the separate handshake; both remain outside the feed", prompts.Length == 2 &&
                prompts[0] == "This chat is dedicated to Hoodwin.\nSuggested title: Hoodwin Chat.\nReply only with OK." &&
                IdentitySelfTest.AsksForAssistantName(prompts[1]));
            await Browse(target); gateway.Mode = "bad-ack"; await controller.NewChatAsync();
            var second = store.Load();
            Require("A second namesake is distinct and a failed handshake retains its ID", second.OpenClawSessionId != first.OpenClawSessionId &&
                second.ConversationId != first.ConversationId && !controller.HandshakeStatus.StartsWith("Verified") && gateway.Count("sessions.create") == 2);
            gateway.Mode = "";
            await controller.PrepareExitAsync(); controller.Dispose();
            controller = Make(out feed);
            await controller.StartAsync();
            Require("A fresh controller restores the exact destination, reuses its paired device and imports no transcript", controller.VerifiedAgentName == "Fixture Claw" &&
                controller.Settings.OpenClawSessionId == second.OpenClawSessionId && controller.Settings.ConversationId == second.ConversationId && feed.History.Count == 0 && gateway.ReturningDevices > 0);
            await controller.DisconnectAsync();
            var releaseHello = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseHandshake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gateway.BeforeReply = method => method switch { "connect" => releaseHello.Task, "chat.send" => releaseHandshake.Task, _ => Task.CompletedTask };
            gateway.FrameLimit = 1850;
            var connecting = controller.ConnectAsync();
            await Until(() => controller.BackgroundHandshake);
            Require("Attach waits for access to the selected physical session", !controller.CanAttach);
            releaseHello.SetResult();
            await Until(() => controller.CanAttach);
            var attaching = controller.AttachAsync(processes.Process);
            try
            {
                await Until(() => controller.CanQueueMessage);
                await controller.SendTextAsync("wait for Gateway");
                await controller.SendTextAsync("second waiting message");
                Require("Exactly one explicit text send can wait after session access and before handshake completion",
                    controller.HasQueuedMessage && feed.Waiting?.Turn.Text == "wait for Gateway");
            }
            finally { releaseHandshake.TrySetResult(); gateway.BeforeReply = null; }
            await Task.WhenAll(connecting, attaching);
            Require("The waiting message is delivered once after verification", !controller.HasQueuedMessage &&
                feed.History.Last() is { Text: "wait for Gateway", GenerationComplete: true } &&
                gateway.Calls.Count(c => c.Method == "chat.send" && c.Args.Field("message")!.EndsWith("wait for Gateway")) == 1);
            var frameLimitedImage = ScreenshotEncoding.Encode(bitmap, "game", controller.DraftImageBudget);
            await controller.SendImageAsync(controller.InteractionChat!, "", frameLimitedImage);
            Require("A smaller advertised frame limit controls both the prepared and submitted image", frameLimitedImage.Bytes.Length < gateway.ImageLimit &&
                gateway.Calls.Last(c => c.Method == "chat.send") is var submitted && submitted.Bytes <= gateway.FrameLimit &&
                submitted.Args.Member("attachments")[0].Member("content").GetBytesFromBase64().SequenceEqual(frameLimitedImage.Bytes));
            gateway.Sessions[("beta",second.ConversationId!)] = "replaced-before-connect";
            await controller.DisconnectAsync(); before = Sends(); await controller.ConnectAsync();
            Require("Rotation before the handshake blocks sending", controller.State == ConnectionState.Unavailable && Sends() == before);
            await Browse(target); await controller.SelectAsync(second.ConversationId!);
            Require("Reselecting the same key explicitly binds the replacement", controller.Settings.OpenClawSessionId == "replaced-before-connect" && controller.VerifiedAgentName == "Fixture Claw");
            await controller.AttachAsync(processes.Process);
            gateway.Mode = "rotate-on-send"; before = Sends(); await controller.SendTextAsync("trigger reset");
            Require("Rotation on the triggering send fails once and requires reselection", Sends() == before + 1 && feed.History.Last().Failure != null &&
                feed.History.Last().Response == "" && controller.Settings.OpenClawSessionId == "replaced-before-connect" && controller.State == ConnectionState.Unavailable);
            gateway.Mode = "";
            await Browse(target); await controller.SelectAsync(second.ConversationId!);
            await controller.DisconnectAsync();
            gateway.Mode = "rotate-first-handshake"; before = Sends(); await controller.ConnectAsync();
            Require("Rotation during the first handshake blocks verification and makes explicit reselection available",
                controller.State == ConnectionState.Unavailable && controller.CanOpenChatPicker && Sends() == before + 1 &&
                controller.Settings.OpenClawSessionId == "rotate-on-send" && !controller.HandshakeStatus.StartsWith("Verified"));
            gateway.Mode = "";
            await Browse(target); await controller.SelectAsync(second.ConversationId!);
            Require("Reselecting after a first-send rotation retires the old service receipt and starts one fresh handshake",
                controller.VerifiedAgentName == "Fixture Claw" && controller.Settings.OpenClawSessionId == "rotate-first-handshake" && Sends() == before + 2);
            gateway.Mode = "lost-create"; await Browse(target); var created = gateway.Count("sessions.create"); await controller.NewChatAsync();
            gateway.Mode = ""; await controller.ConnectAsync();
            Require("Uncertain creation never creates a second session on reconnect", gateway.Count("sessions.create") == created + 1 && !controller.HandshakeStatus.StartsWith("Verified"));
            Require("Browsing and subscription request metadata only; no history API or initial snapshot", gateway.Calls.All(c => c.Method != "chat.history" && c.Method != "sessions.get" &&
                c.Args.Member("initialHistory").ValueKind == JsonValueKind.Undefined && !c.Args.Flag("includeLastMessage") && !c.Args.Flag("includeDerivedTitles")));
            Require("OpenClaw discovery, selection and creation never request a model catalog or submit a model", gateway.Count("models.list") == 0 &&
                gateway.Calls.Where(c => c.Method is "sessions.create" or "sessions.patch").All(c => c.Args.Member("model").ValueKind == JsonValueKind.Undefined));
            Require("Device signatures verified on each authorized socket", gateway.Signatures > 1 && gateway.Faults.Count == 0);
        }
        finally { await controller.PrepareExitAsync(); controller.Dispose(); }
    }
    internal static async Task CheckWindowsAsync(string root, Action<string, bool> check)
    {
        using var gateway = new OpenClawFixture();
        var target = new ProviderScope(OpenClawProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { Scope = target, ConversationId = "global", OpenClawSessionId = "physical-b", ConversationTitle = "Same title", SaveHistoryEnabled = false });
        var web = new LifecycleSelfTest.FakeBrowser();
        var providers = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()), new OpenClawProvider(new(root)));
        using var controller = new SetupController(providers, store, new ServiceCoordinator(providers, Path.Combine(root, "service.json")), manageLifecycle: true);
        await controller.StartAsync();
        using var settings = new MainSettingsForm(controller) { Opacity = 0, ShowInTaskbar = false };
        settings.Show();
        foreach (var (label, key) in new[] { ("Gateway token", "token"), ("Gateway password", "password") })
        {
            gateway.Mode = "needs-pair";
            await controller.BrowseAsync(target);
            gateway.Mode = key == "token" ? "no-device-grant" : "";
            var fill = EnterCredentialAsync(label);
            await controller.SignInToPickerAsync();
            await fill;
            var auth = gateway.Calls.Last(c => c.Method == "connect").Args.Member("auth");
            check($"Sign in offers only token and password and submits the selected {label} field",
                controller.PickerReady &&
                auth.Field(key) == "fixture-secret" && auth.EnumerateObject().Count() == 1);
            check($"Confirmed {label} access keeps the issued grant or the accepted credential",
                new OpenClawAccess(root).MediaCredential(gateway.Url) == (key == "token" ? "fixture-secret" : "fixture-grant"));
            await controller.CloseChatPickerAsync();
        }
        var labels = Children(settings).OfType<Label>().Where(l => l.Visible).Select(l => l.Text).ToArray();
        check("OpenClaw Settings shows the verified identity, endpoint, agent, chat and reasoning without a model selector",
            labels.Contains("Agent: Fixture Claw") && labels.Contains("OpenClaw · beta · " + gateway.Url.AbsoluteUri) && labels.Contains("Same title") &&
            !Combo(settings, "Codex model").Visible && Combo(settings, "OpenClaw reasoning level") is { Enabled: true, Visible: true });
        var sends = gateway.Count("chat.send");
        using (var picker = new ChatPickerForm(controller) { Opacity = 0, ShowInTaskbar = false })
        {
            picker.Show(settings);
            await Until(() => controller.PickerReady && Combo(picker, "OpenClaw reasoning level").Enabled);
            var url = Children(picker).OfType<TextBox>().Single(c => c.AccessibleName == "OpenClaw Gateway WebSocket URL");
            var agents = Combo(picker, "Agent or profile");
            check("The picker restores the confirmed agent, session and current reasoning",
                url.Text == gateway.Url.AbsoluteUri && agents.SelectedItem is ProviderAgent { Id: "beta" } &&
                !Combo(picker, "Codex model").Visible && Children(picker).OfType<ListBox>().Single().SelectedItem is ChatChoice { BackingSessionId: "physical-b" } &&
                Combo(picker, "OpenClaw reasoning level").SelectedItem as string == "low");
            url.Text = "ws://127.0.0.1:1/";
            check("Editing the Gateway address disables choices from the previously loaded endpoint",
                !Button(picker, "Use new chat").Enabled && !Button(picker, "Save selected chat").Enabled && !agents.Enabled);
            using var freshGateway = new OpenClawFixture();
            url.Text = freshGateway.Url.AbsoluteUri;
            Button(picker, "Load URL").PerformClick();
            await Until(() => controller.PickerReady && controller.PickerScope.AccountOrEndpoint == freshGateway.Url.AbsoluteUri);
            check("Loading a new Gateway selects its first of four agents and displays its conversations without selecting a namesake",
                agents.Items.Count == 4 && agents.SelectedIndex == 0 && agents.SelectedItem is ProviderAgent { Id: "alpha" } &&
                Children(picker).OfType<ListBox>().Single().Items.Cast<ChatChoice>().Single().BackingSessionId == "physical-a" &&
                !Button(picker, "Save selected chat").Enabled && Button(picker, "Use new chat").Enabled && freshGateway.Count("chat.send") == 0);
            url.Text = gateway.Url.AbsoluteUri;
            Button(picker, "Load URL").PerformClick();
            await Until(() => controller.PickerReady && controller.PickerScope.AccountOrEndpoint == gateway.Url.AbsoluteUri);
            agents.SelectedItem = controller.PickerAgents.Single(a => a.Id == "alpha");
            await Until(() => controller.PickerReady && controller.PickerScope.AgentId == "alpha");
            check("The first unsaved chat inherits the agent setting and offers that agent's levels", Combo(picker, "OpenClaw reasoning level").SelectedItem as string == "Agent default" &&
                Combo(picker, "OpenClaw reasoning level").Items.Cast<string>().SequenceEqual(["Agent default", "low", "high"]));
            Children(picker).OfType<ListBox>().Single().SelectedIndex = 0;
            await Until(() => Combo(picker, "OpenClaw reasoning level").Enabled);
            Combo(picker, "OpenClaw reasoning level").SelectedItem = "session-only";
            check("A level specific to the existing chat can be saved only for that chat", Button(picker, "Save selected chat").Enabled && !Button(picker, "Use new chat").Enabled);
            Button(picker, "Cancel").PerformClick();
            await Until(() => !controller.ChatPickerOpen);
            check("Cancelling the form discards staged edits to another agent's namesake",
                store.Load().OpenClawSessionId == "physical-b" && gateway.Count("sessions.patch") == 0 && gateway.Count("chat.send") == sends);
        }
        using (var picker = new ChatPickerForm(controller) { Opacity = 0, ShowInTaskbar = false })
        {
            picker.Show(settings);
            await Until(() => controller.PickerReady && Combo(picker, "OpenClaw reasoning level").Enabled);
            Combo(picker, "OpenClaw reasoning level").SelectedItem = "high";
            Button(picker, "Save selected chat").PerformClick();
            await Until(() => controller.CanSetClawEffort && controller.ActiveClaw?.CurrentReasoning?.Level == "high");
            var patch = gateway.Calls.Single(c => c.Method == "sessions.patch").Args;
            check("Saving reasoning updates only the confirmed session in place", patch.Field("thinkingLevel") == "high" &&
                patch.Field("expectedSessionId") == "physical-b" && patch.Member("model").ValueKind == JsonValueKind.Undefined &&
                Combo(settings, "OpenClaw reasoning level").SelectedItem as string == "high" && gateway.Count("chat.send") == sends);
            Combo(settings, "OpenClaw reasoning level").SelectedItem = "Agent default";
            await Until(() => controller.CanSetClawEffort && controller.ActiveClaw?.CurrentReasoning?.Level == null);
            var reset = gateway.Calls.Last(c => c.Method == "sessions.patch").Args;
            check("Settings restores the agent default by clearing only thinkingLevel", reset.Member("thinkingLevel").ValueKind == JsonValueKind.Null &&
                reset.Member("model").ValueKind == JsonValueKind.Undefined && gateway.Count("chat.send") == sends);
        }
        gateway.Mode = "no-reasoning";
        using (var picker = new ChatPickerForm(controller) { Opacity = 0, ShowInTaskbar = false })
        {
            picker.Show(settings);
            await Until(() => controller.PickerReady);
            check("A Gateway without advertised reasoning levels offers selection and creation with agent defaults",
                !Combo(picker, "Codex model").Visible && !Combo(picker, "OpenClaw reasoning level").Enabled && Button(picker, "Save selected chat").Enabled && Button(picker, "Use new chat").Enabled);
            Button(picker, "Use new chat").PerformClick();
            await Until(() => gateway.Count("sessions.create") == 1 && controller.VerifiedAgentName == "Fixture Claw" && !controller.BackgroundHandshake);
            var args = gateway.Calls.Single(c => c.Method == "sessions.create").Args;
            check("Use new chat returns to Settings with a distinct confirmed session and no unsolicited model override",
                !controller.ChatPickerOpen && store.Load().OpenClawSessionId != "physical-b" &&
                gateway.Count("models.list") == 0 &&
                args.Member("thinkingLevel").ValueKind == JsonValueKind.Undefined && args.Member("model").ValueKind == JsonValueKind.Undefined);
        }
        await controller.PrepareExitAsync();

        async Task EnterCredentialAsync(string label)
        {
            await Until(() => Application.OpenForms.OfType<OpenClawSignInForm>().Any());
            var dialog = Application.OpenForms.OfType<OpenClawSignInForm>().Single();
            try
            {
                var view = (Hoodwin.Desktop.OpenClawSignInView)dialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                (label == "Gateway token" ? view.Token : view.Password).Password = "fixture-secret";
                view.Submit.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                await Until(() => !dialog.Visible);
            }
            finally { if (dialog.Visible) dialog.Close(); }
        }

        static IEnumerable<Control> Children(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Children(c)));
        static ComboBox Combo(Control parent, string name) => Children(parent).OfType<ComboBox>().Single(c => c.AccessibleName == name);
        static Button Button(Control parent, string name) => Children(parent).OfType<Button>().Single(b => b.Text == name);
    }

    internal static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
