using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

internal static class OpenClawChecks
{
    internal static async Task RunAsync(string directory, Action<string,bool> check)
    {
        using var gateway = new OpenClawFixture();
        var store = new SettingsStore(Path.Combine(directory, "settings.json"));
        store.Save(new() { ConversationId = "12345678-1234-1234-1234-123456789abc", SaveHistoryEnabled = false });
        var target = new ProviderScope(OpenClawProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var processes = new Stage3SelfTest.FakeProcesses();
        var clock = new GenerationDeadlineClock();
        SetupController Make(out UserConversation feed)
        {
            var web = new LifecycleSelfTest.FakeBrowser();
            var providers = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()),
                new OpenClawProvider(new(directory)));
            feed = clock.Open(providers, TestProfile.Create(directory));
            return new(providers, store, new ServiceCoordinator(providers, Path.Combine(directory,"service.json")),
                new GameSessions(processes, Path.Combine(directory,"game.json")), feed);
        }
        var controller = Make(out var feed);
        void Require(string name, bool pass)
        {
            check(pass ? name : name + " · " + controller.Message + " · " + controller.PickerMessage + " · " + string.Join(", ", gateway.Faults), pass);
        }
        int Sends() => gateway.Count("chat.send");
        async Task Browse(ProviderScope scope)
        {
            if (controller.CanDisconnect) await controller.DisconnectAsync();
            await controller.BrowseAsync(scope);
        }
        try
        {
            Require("Only TLS or a cleartext loopback address is accepted", OpenClawAccess.Endpoint("ws://remote.invalid") == null &&
                OpenClawAccess.Endpoint("wss://remote.invalid/path") != null && OpenClawAccess.Endpoint("ws://[::1]:18789") != null &&
                OpenClawAccess.Endpoint("wss://user:pass@remote.invalid") == null && OpenClawAccess.Endpoint("wss://remote.invalid/?token=x") == null);
            await controller.StartAsync(browseOnly: true);
            new OpenClawAccess(directory).SaveCredential(gateway.Url, "bootstrapToken", "old-fixture-bootstrap");
            gateway.Mode = "needs-pair"; await Browse(target);
            Require("An unpaired device receives actionable authorization status", controller.PickerSignInRequired && controller.PickerMessage.Contains("Approve"));
            Require("A legacy bootstrap credential is omitted when the picker connects", gateway.Calls.Last(c => c.Method == "connect")
                .Args.Member("auth").ValueKind == JsonValueKind.Undefined);
#if HOODWIN_DATA_MINIMIZATION
            CheckCredentialMigration(directory, gateway.Url, Require);
#endif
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
            await controller.ConnectFromLauncherAsync(true, "");
            Require("No creation capability still allows browsing writable sessions", controller.PickerReady && controller.ChatPickerOpen && gateway.Count("sessions.create") == 0);
            gateway.Mode = ""; await Browse(target with { AgentId = "alpha" });
            Require("Agent-scoped global key retains the physical ID", controller.PickerChats.Single() is { Id: "global", BackingSessionId: "physical-a" });
            await controller.CloseChatPickerAsync();
            Require("Cancelling browse keeps the saved provider and sends no OpenClaw message", controller.Games!.Current == null && !controller.Settings.Scope.Equals(target) && Sends() == 0);
            await Browse(target);
            Require("Second agent has its own global session", controller.PickerChats.Single().BackingSessionId == "physical-b");
            await controller.ConnectFromLauncherAsync(false, "global");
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
            var crossed = await clock.SendAcrossDeadlineAsync(feed, () => controller.SendTextAsync("Read scoped image failure reasons"));
            Require("Confirmed media can finish after the generation deadline", crossed && feed.History.Last().Failure == null);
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
            using var restored = await ArchivedTurnsFixture.LoadAsync(archive, 1);
            Require("Each OpenClaw explanation survives reopening the saved gallery",
                restored.Turns.Single().ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));

            gateway.Mode = "attachment-errors-image";
            await controller.SendTextAsync("Read structured attachment errors");
            var rejected = feed.History.Last();
            Require("Rejected and redacted attachments retain their own error slots alongside delivered media", rejected.Complete && rejected.Failure == null &&
                rejected.ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(["Attachment unavailable · OpenClaw · Invalid attachment reference",
                    "Attachment unavailable · OpenClaw · File not found", "Attachment unavailable · OpenClaw · File not found", null]) &&
                rejected.ResponseImages[^1].State == "ready");

            foreach (string mode in new[] { "stream-reset", "stream-reset-empty-final", "stream-reset-new-text" })
            {
                gateway.Mode = mode;
                int updatesBefore = pieces.Count;
                await controller.SendTextAsync(mode);
                string[] expected = mode == "stream-reset-new-text" ? ["Owned answer", "New", "New answer"] : ["Owned answer"];
                var displayed = pieces.Skip(updatesBefore).SkipWhile(string.IsNullOrEmpty).ToArray();
                Require($"OpenClaw {mode} preserves committed text through reset and settles the authoritative reply",
                    displayed.Distinct().SequenceEqual(expected) && feed.History.Last() is { Complete: true, Failure: null } turn &&
                    turn.Response == expected[^1]);
            }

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
            var interruptedId = feed.Pending!.Id;
            int abortCount = gateway.Count("chat.abort");
            await Browse(target with { AgentId = "alpha" });
            gateway.Mode = "late";
            await controller.ConnectFromLauncherAsync(false, "global");
            await inFlight;
            using var interruptedRecord = JsonDocument.Parse(File.ReadAllText(controller.LastRecoveryRecord!));
            var savedFragment = interruptedRecord.RootElement.GetProperty("Turns").EnumerateArray().Single();
            Require("Disconnect archives the owned fragment and switching to the same key on another agent ignores its late final",
                controller.VerifiedAgentName == "Fixture Claw" && controller.Settings.OpenClawSessionId == "physical-a" && controller.Games.Current == null &&
                interruptedRecord.RootElement.GetProperty("UserRequest").Field("OpenClawSessionId") == "physical-b" &&
                savedFragment.Field("Id") == interruptedId && savedFragment.Field("Response") == "Owned" && !pieces.Contains("Late reply") &&
                gateway.Count("chat.abort") == abortCount && gateway.Calls.Count(c => c.Method == "chat.send" && c.Args.Field("message")!.EndsWith("switch during reply")) == 1);
            gateway.Mode = "";
            await Browse(target); await controller.ConnectFromLauncherAsync(false, "global");
            await controller.AttachAsync(processes.Process);
            gateway.Mode = "lost-send"; before = Sends(); await controller.SendTextAsync("once");
            Require("A lost acknowledgement fails once", feed.History.Last().Failure != null && Sends() == before + 1);
            gateway.Mode = ""; await controller.ConnectAsync();
            Require("Reconnect uses a fresh handshake and never replays an ordinary send", controller.VerifiedAgentName == "Fixture Claw" &&
                gateway.Calls.Count(c => c.Method == "chat.send" && c.Args.Field("message")?.EndsWith(" once") == true) == 1);

            await Browse(target); await controller.ConnectFromLauncherAsync(true, "", gatewayEffort: "high");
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
            await Browse(target); gateway.Mode = HandshakeFixture.WrongId; await controller.ConnectFromLauncherAsync(true, "");
            var second = store.Load();
            Require("A second namesake retains its distinct ID after a handshake reply with the wrong request ID", second.OpenClawSessionId != first.OpenClawSessionId &&
                second.ConversationId != first.ConversationId && !controller.HandshakeStatus.StartsWith("Verified") && gateway.Count("sessions.create") == 2);
            await HandshakeFixture.CheckRejectedRetries(controller, mode => gateway.Mode = mode, Sends, Require);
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
            await Browse(target); await controller.ConnectFromLauncherAsync(false, second.ConversationId!);
            Require("Reselecting the same key explicitly binds the replacement", controller.Settings.OpenClawSessionId == "replaced-before-connect" && controller.VerifiedAgentName == "Fixture Claw");
            await controller.AttachAsync(processes.Process);
            gateway.Mode = "rotate-on-send"; before = Sends(); await controller.SendTextAsync("trigger reset");
            Require("Rotation on the triggering send fails once and requires reselection", Sends() == before + 1 && feed.History.Last().Failure != null &&
                feed.History.Last().Response == "" && controller.Settings.OpenClawSessionId == "replaced-before-connect" && controller.State == ConnectionState.Unavailable);
            gateway.Mode = "";
            await Browse(target); await controller.ConnectFromLauncherAsync(false, second.ConversationId!);
            await controller.DisconnectAsync();
            gateway.Mode = "rotate-first-handshake"; before = Sends(); await controller.ConnectAsync();
            Require("Rotation during the first handshake blocks verification and makes explicit reselection available",
                controller.State == ConnectionState.Unavailable && controller.CanOpenChatPicker && Sends() == before + 1 &&
                controller.Settings.OpenClawSessionId == "rotate-on-send" && !controller.HandshakeStatus.StartsWith("Verified"));
            gateway.Mode = "";
            await Browse(target); await controller.ConnectFromLauncherAsync(false, second.ConversationId!);
            Require("Reselecting after a first-send rotation retires the old service receipt and starts one fresh handshake",
                controller.VerifiedAgentName == "Fixture Claw" && controller.Settings.OpenClawSessionId == "rotate-first-handshake" && Sends() == before + 2);
            gateway.Mode = "lost-create"; await Browse(target); var created = gateway.Count("sessions.create"); await controller.ConnectFromLauncherAsync(true, "");
            gateway.Mode = ""; await controller.ConnectAsync();
            Require("Reconnect after uncertain creation uses the last confirmed physical session without creating another",
                gateway.Count("sessions.create") == created + 1 && controller.Settings.ConversationId == second.ConversationId &&
                controller.Settings.OpenClawSessionId == "rotate-first-handshake" && controller.VerifiedAgentName == "Fixture Claw");
            Require("Browsing and subscription request metadata only; no history API or initial snapshot", gateway.Calls.All(c => c.Method != "chat.history" && c.Method != "sessions.get" &&
                c.Args.Member("initialHistory").ValueKind == JsonValueKind.Undefined && !c.Args.Flag("includeLastMessage") && !c.Args.Flag("includeDerivedTitles")));
            Require("OpenClaw discovery, selection and creation never request a model catalog or submit a model", gateway.Count("models.list") == 0 &&
                gateway.Calls.Where(c => c.Method is "sessions.create" or "sessions.patch").All(c => c.Args.Member("model").ValueKind == JsonValueKind.Undefined));
            Require("Device signatures verified on each authorized socket", gateway.Signatures > 1 && gateway.Faults.Count == 0);
        }
        finally { await controller.PrepareExitAsync(); controller.Dispose(); }
    }
#if HOODWIN_DATA_MINIMIZATION
    static void CheckCredentialMigration(string directory, Uri endpoint, Action<string, bool> check)
    {
        var entropy = Encoding.UTF8.GetBytes(endpoint.AbsoluteUri);
        var endpointFolder = Path.Combine(directory, "openclaw", Convert.ToHexString(SHA256.HashData(entropy)));
        var grant = Path.Combine(endpointFolder, "authorization");
        var key = Path.Combine(endpointFolder, "signing-key");
        check("Consuming the bootstrap-only fixture removes its old grant and retains the device key", !File.Exists(grant) && File.Exists(key));
        var originalKey = File.ReadAllBytes(key);
        var other = new Uri("wss://other.invalid/");
        var access = new OpenClawAccess(directory);
        access.SaveCredential(other, "token", "other-fixture-token");
        var mixed = JsonSerializer.SerializeToUtf8Bytes(new { bootstrapToken = "old-fixture", token = "valid-fixture" });
        var original = ProtectedData.Protect(mixed, entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(grant, original);
        var challenge = JsonSerializer.SerializeToElement(new { nonce = "fixture-nonce", ts = 1 });
        bool writeFailed = false;
        using (var locked = File.Open(grant + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            try { access.Connect(endpoint, challenge); } catch (IOException) { writeFailed = true; }
        }
        check("A failed migration leaves the original protected grant available for retry", writeFailed && File.ReadAllBytes(grant).SequenceEqual(original));
        var frame = JsonSerializer.SerializeToElement(access.Connect(endpoint, challenge));
        var clean = ProtectedData.Unprotect(File.ReadAllBytes(grant), entropy, DataProtectionScope.CurrentUser);
        using var disk = JsonDocument.Parse(clean);
        check("A retry removes only the obsolete field from disk and the connect frame", disk.RootElement.EnumerateObject().Count() == 1 &&
            disk.RootElement.Field("token") == "valid-fixture" && frame.Member("auth").GetRawText() == disk.RootElement.GetRawText());
        var reopened = new OpenClawAccess(directory);
        check("Restart preserves the usable grant, signing key and other endpoint", reopened.MediaCredential(endpoint) == "valid-fixture" &&
            File.ReadAllBytes(key).SequenceEqual(originalKey) && reopened.MediaCredential(other) == "other-fixture-token");
        File.Delete(grant); // Restore the synthetic pairing scenario.
    }
#endif
    internal static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
