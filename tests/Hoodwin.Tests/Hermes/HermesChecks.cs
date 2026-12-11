internal static class HermesChecks
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        await GatewayFrameChecks.RunAsync(check);
        check("Remote addresses require HTTPS, with no embedded credentials or launch fragment",
            HermesAccess.Endpoint("http://hermes.example") == null && HermesAccess.Endpoint("https://a:b@hermes.example") == null &&
            HermesAccess.Endpoint("http://localhost:9120/#ticket=secret") == null &&
            HermesAccess.Endpoint("http://[::1]:9120") != null && HermesAccess.Endpoint("https://hermes.example/lab")!.AbsolutePath == "/lab/");
        await Exercise(false);
        await Exercise(true);

        async Task Exercise(bool tls)
        {
            using var gateway = new HermesFixture(tls);
            var label = tls ? "Remote HTTPS fixture: " : "Loopback fixture: ";
            void Expect(string name, bool ok) => check(label + name, ok);
            var root = Path.Combine(directory, tls ? "tls" : "loopback");
            var settings = new SettingsStore(Path.Combine(root, "settings.json"));
            settings.Save(new() { ConversationId = "12345678-1234-1234-1234-123456789abc", SaveHistoryEnabled = false });
            var scope = new ProviderScope(HermesProvider.Id, gateway.Url.AbsoluteUri);
            var selected = scope with { AgentId = "beta" };
            var processes = new Stage3SelfTest.FakeProcesses();
            var web = new LifecycleSelfTest.FakeBrowser();
            var clock = new GenerationDeadlineClock();
            SetupController Make(out HermesAccess access, out UserConversation feed)
            {
                access = new(root, gateway.Handler());
                var providers = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()), new HermesProvider(access));
                feed = clock.Open(providers, TestProfile.Create(root));
                return new(providers, settings, new ServiceCoordinator(providers, Path.Combine(root, "service.json")),
                    new GameSessions(processes, Path.Combine(root, "game.json")), feed);
            }
            var controller = Make(out var access, out var feed);
            try
            {
                await controller.StartAsync(browseOnly: true);
                foreach (var mode in new[] { "standalone", "incompatible" })
                {
                    gateway.Mode = mode;
                    await controller.BrowseAsync(scope);
                    Expect(mode + " endpoint fails compatibility before any service turn: " + controller.PickerMessage + string.Join("", gateway.Faults), !controller.PickerReady && gateway.Count("prompt.submit") == 0 && controller.PickerMessage.Contains(mode == "standalone" ? "does not own" : "lacks"));
                }
                gateway.Mode = "normal";
                gateway.RequireGrant = true;
                await controller.BrowseAsync(scope);
                Expect("missing authorization surfaces sign-in in the picker: " + controller.PickerMessage, controller.PickerSignInRequired && !controller.PickerReady);
                if (!tls)
                {
                    await access.RedeemAsync(gateway.Url, new Uri(gateway.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri, default);
                }
                else gateway.RequireGrant = false;
                await controller.BrowseAsync(scope);
                Expect("the first routable profile opens immediately after sign-in", controller.PickerAgents.Select(a => a.Id).SequenceEqual(["alpha", "beta"]) &&
                    controller.PickerReady && controller.PickerScope.AgentId == "alpha" && controller.PickerChats.Count > 0);
                await controller.BrowseAsync(scope with { AgentId = "unserved" });
                Expect("an inaccessible profile falls back to the first available profile", controller.PickerReady &&
                    controller.PickerScope.AgentId == "alpha" && controller.PickerChats.Count > 0);
                var modelReads = gateway.PublicModelReads;
                gateway.Mode = "delayed-model-info";
                await controller.BrowseAsync(selected);
                Expect("a five-second model lookup enables new-chat reasoning before selecting a row",
                    controller.PickerScope == selected && controller.NewHermesEffortAvailable && gateway.PublicModelReads == modelReads + 1 && gateway.SignedInModelReads == 0 &&
                    gateway.Count("session.create") == 0 && gateway.Count("config.set") == 0);
                gateway.Mode = "normal";
                Expect("paged live, stored and pinned sessions merge by logical ID, with no attach or turn",
                    controller.PickerReady && controller.PickerChats.Select(c => c.Id).Order().SequenceEqual(["bot", "cli", "gui"]) &&
                    controller.PickerChats.Select(c => c.DisplayTitle).Distinct().Count() == 3 &&
                    gateway.Count("session.resume") == 0 && gateway.Count("prompt.submit") == 0);
                await controller.CloseChatPickerAsync();
                Expect("cancelling preserves the saved ChatGPT destination", !controller.GameReady && controller.Settings.Scope.ProviderId == "chatgpt");
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                await controller.BrowseAsync(selected);
                await controller.ConnectFromLauncherAsync(false, "cli");
                Expect("confirmed change detaches before a verified Hermes handshake", controller.Games?.Current == null &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes" && controller.Settings.Scope == selected);
                await controller.AttachAsync(processes.Process);
                var fragments = new List<string>();
                feed.Changed += () => { if (feed.History.LastOrDefault() is { } row) fragments.Add(row.Response); };
                using var bitmap = new Bitmap(16, 16);
                using var png = new MemoryStream();
                using var jpg = new MemoryStream();
                bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                bitmap.Save(jpg, System.Drawing.Imaging.ImageFormat.Jpeg);
                using (var trace = new TurnActivityTrace(feed))
                {
                    await controller.SendTextAsync("hello");
                    Expect("Only owned Hermes reasoning, named tool and visible reply events reach the turn",
                        trace.Settled(AgentActivity.Thinking, AgentActivity.SearchingWeb, AgentActivity.GeneratingImage,
                            AgentActivity.EditingFiles, AgentActivity.RunningCommand, AgentActivity.Writing));
                }
                await controller.SendImageAsync(controller.InteractionChat!, "caption", new(png.ToArray(), "a.png", "image/png", "fixture"));
                await controller.SendImageAsync(controller.InteractionChat!, "", new(jpg.ToArray(), "a.jpg", "image/jpeg", "fixture"));
                var user = gateway.Requests.Where(r => r.Method == "prompt.submit" && r.Args.Field("text")!.StartsWith("[Hoodwin |")).Select(r => r.Args).ToArray();
                Expect("three explicit sends preserve exact prefixes and scoped server attachment handles",
                    user.Select(p => p.Field("text")).SequenceEqual(["[Hoodwin | game=fixture-game] hello", "[Hoodwin | game=fixture-game] caption", "[Hoodwin | game=fixture-game]"]) &&
                    user[0].Member("attachments").ValueKind == System.Text.Json.JsonValueKind.Undefined &&
                    user[1].Member("attachments")[0].Field("path") == "/fixture/cache/1" && user[2].Member("attachments")[0].Field("path") == "/fixture/cache/2" &&
                    gateway.Uploads[0].SequenceEqual(png.ToArray()) && gateway.Uploads[1].SequenceEqual(jpg.ToArray()));
                Expect("only three owned ordinary replies enter the feed once, with incremental updates",
                    feed.History.Count == 3 && feed.History.All(t => t.Complete && t.Failure == null && t.Response == "Owned answer" && t.ProviderDisplayName == "Hermes") &&
                    fragments.Contains("Owned") && !fragments.Contains("foreign"));
                gateway.MediaPng = png.ToArray();
                gateway.MediaAnswer = $"Pixel fox 🦊\r\nMEDIA:{HermesFixture.MediaPath}\r\nMEDIA:\"{HermesFixture.MediaPath}\"";
                await controller.SendTextAsync("Send a pixel fox");
                var illustrated = feed.History.Last();
                Expect("an owned MEDIA reply becomes one decoded inline image with its caption",
                    gateway.MediaReads.SequenceEqual([HermesFixture.MediaPath]) && illustrated.Complete && illustrated.Failure == null &&
                    illustrated.Response == "Pixel fox 🦊" && illustrated.ResponseImages is [{ State: "ready", PixelWidth: 16, PixelHeight: 16 } rendered] &&
                    rendered.Bytes!.SequenceEqual(gateway.MediaPng));
                const string examples = "Example: `MEDIA:/example.png`\n```text\nMEDIA:/code.png\n```\n" +
                    "MEDIA:https://other.invalid/p.png\nMEDIA://other/share/p.png\nMEDIA:file:///tmp/file.png\nMEDIA:/cache/../outside.png";
                gateway.MediaAnswer = examples + "\nMEDIA:/missing.png\nMEDIA:/bad.png\nMEDIA:/redirect.png\nMEDIA:" + HermesFixture.MediaPath;
                var crossed = await clock.SendAcrossDeadlineAsync(feed, () => controller.SendTextAsync("Show all pictures"));
                var partial = feed.History.Last();
                Expect("images settle after the generation deadline", crossed && partial.Complete && partial.Failure == null);
                Expect("examples and external addresses stay inert while bad images settle independently of the successful one",
                    partial.Response == examples && partial.Failure == null && partial.ResponseImages.Select(i => i.State)
                        .SequenceEqual(["unavailable", "unavailable", "unavailable", "ready"]) &&
                    gateway.MediaReads.SequenceEqual([HermesFixture.MediaPath, "/missing.png", "/bad.png", "/redirect.png", HermesFixture.MediaPath]));
                Expect("a missing file and an undecodable response explain their own failures",
                    partial.ResponseImages[0].UnavailableReason == "Image unavailable · Hermes HTTP 404" &&
                    partial.ResponseImages[1].UnavailableReason == "Hoodwin could not decode the image returned by Hermes." &&
                    partial.ResponseImages[^1].UnavailableReason == null);
                gateway.MediaAnswer = "Pictures\nMEDIA:/profile.png\nMEDIA:/expired.png\nMEDIA:/large-error.png";
                await controller.SendTextAsync("Read protected images");
                var denied = feed.History.Last();
                string[] reasons = ["Image unavailable · Hermes HTTP 403 · Path outside media roots",
                    "Image unavailable · Hermes HTTP 404 · This attachment has expired", "Image unavailable · Hermes HTTP 403"];
                Expect("each image retains its own Gateway status and plain-text explanation",
                    denied.Complete && denied.Failure == null && denied.Response == "Pictures" &&
                    denied.ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));
                var archive = new DurableHistory(Path.Combine(root, "image-reasons"));
                var archived = new ChatTurn("fixture-images", denied.Chat, "Pictures") { Complete = true, ResponseImages = denied.ResponseImages };
                await archive.SaveAsync(feed.Buffer, [archived]);
                using var restored = await ArchivedTurnsFixture.LoadAsync(archive, 1);
                Expect("reopening saved image placeholders preserves each Gateway explanation",
                    restored.Turns.Single().ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));
                var beforeImages = gateway.MediaReads.Count;
                gateway.MediaAnswer = string.Join('\n', Enumerable.Range(0, 12).Select(n => $"MEDIA:/many-{n}.png"));
                await controller.SendTextAsync("Image gallery");
                Expect("an image-only gallery requests every attachment in order",
                    gateway.MediaReads.Skip(beforeImages).SequenceEqual(Enumerable.Range(0, 12).Select(n => $"/many-{n}.png")) && feed.History.Last().Response == "" &&
                    feed.History.Last().ResponseImages.Length == 12 && feed.History.Last().ResponseImages.All(image => image is { State: "ready", PixelWidth: 16 }));
                gateway.MediaAnswer = "Caption\nMEDIA:" + HermesFixture.MediaPath + "\nMEDIA:/stall.png";
                var pendingImages = controller.SendTextAsync("Stop loading the second image");
                await Until(() => gateway.MediaReads.LastOrDefault() == "/stall.png");
                controller.CancelMessageOperation();
                await pendingImages;
                Expect("cancelling the remaining downloads preserves the first picture and does not cancel the completed admission",
                    feed.History.Last().Response == "Caption" && feed.History.Last().ResponseImages is [{ State: "ready" }, { State: "unavailable" }] &&
                    gateway.Count("prompt.cancel") == 0);
                gateway.MediaAnswer = null;
                var activeSession = controller.ActiveHermes!;
                await activeSession.SetEffortAsync("high", default);
                Expect("reasoning updates one session and leaves its sibling and model alone",
                    gateway.Level("beta", "cli") == "high" && gateway.Level("alpha", "cli") == "medium" && gateway.Level("beta", "gui") == "medium" &&
                    controller.ActiveHermes?.EffectiveEffort == "high");
                gateway.Mode = "unchanged-level";
                string? mismatch = null;
                try { await activeSession.SetEffortAsync("medium", default); }
                catch (IOException ex) { mismatch = ex.Message; }
                Expect("an acknowledgement inconsistent with readback keeps the reported level and explains the failure",
                    controller.ActiveHermes?.Effort == "high" && mismatch?.Contains("did not report the requested level") == true);
                gateway.Mode = "clamped";
                await activeSession.SetEffortAsync("xhigh", default);
                Expect("the requested and effective levels remain distinguishable when the owner clamps them",
                    controller.ActiveHermes?.Effort == "xhigh" && controller.ActiveHermes.EffectiveEffort == "medium" && gateway.Level("beta", "gui") == "medium");
                gateway.Mode = "normal";
                await activeSession.SetEffortAsync("reset", default);
                Expect("profile default can be restored in the active session", gateway.Level("beta", "cli") == "medium");
                gateway.Mode = "stream-only";
                await controller.SendTextAsync("streamed");
                Expect("owned streaming text settles when the terminal receipt omits the text", feed.History.Last().Response == "Owned" && feed.History.Last().Failure == null);
                foreach (var mode in new[] { "mixed", "gap", "unknown", "unsequenced" })
                {
                    gateway.Mode = mode;
                    await controller.SendTextAsync(mode);
                    Expect(mode + " fails locally without targeting a remote execution", feed.History.Last().Failure != null && gateway.Count("prompt.cancel") == 0);
                }
                foreach (var mode in new[] { "unacknowledged", "queued", "running" })
                {
                    gateway.Mode = mode;
                    var before = gateway.Count("prompt.submit");
                    var cancelled = gateway.Count("prompt.cancel");
                    var send = controller.SendTextAsync(mode);
                    await Until(() => gateway.Count("prompt.submit") > before && (mode == "unacknowledged" ||
                        feed.Pending?.MessageId != null && (mode == "queued" || feed.History.Last().Response == "Owned")));
                    var owned = feed.Pending?.MessageId;
                    if (mode == "queued") Expect("a queued Hermes admission stays waiting", feed.History.Last().Activity.Kind == AgentActivity.Waiting);
                    controller.CancelMessageOperation();
                    await send;
                    Expect(mode + " cancellation clears activity and targets only the proven admission", feed.History.Last().Failure != null &&
                        feed.History.Last().Activity.Kind == AgentActivity.Waiting &&
                        (mode == "unacknowledged" ? gateway.Count("prompt.cancel") == cancelled :
                        gateway.Count("prompt.cancel") == cancelled + 1 && gateway.Requests.Last(r => r.Method == "prompt.cancel").Args.Field("admission_id") == owned));
                }
                {
                    gateway.Mode = "queued";
                    var overdue = controller.SendTextAsync("Unfinished generation");
                    await Until(() => feed.Pending?.MessageId != null);
                    clock.ExpireGeneration();
                    await overdue;
                    Expect("unfinished generation still expires", feed.History.Last().Failure == OrdinaryTurnFailure.ReplyInterrupted);
                }
                gateway.Mode = "lost-submit";
                var submissions = gateway.Count("prompt.submit");
                await controller.SendTextAsync("once");
                Expect("connection loss before acknowledgement fails once", feed.History.Last().Failure != null && gateway.Count("prompt.submit") == submissions + 1);
                gateway.Mode = "normal";
                await controller.ConnectAsync();
                Expect("reconnect reopens only the confirmed destination and sends a fresh handshake",
                    controller.HandshakeStatus == "Verified · Fixture Hermes" &&
                    gateway.Requests.Count(r => r.Method == "prompt.submit" && r.Args.Field("text")?.EndsWith(" once") == true) == 1);
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                gateway.Mode = HandshakeFixture.WrongId;
                await controller.ConnectFromLauncherAsync(true, "", gatewayEffort: "low");
                var first = settings.Load().ConversationId;
                Expect("creation retains the ID and chosen effort when the handshake reply names the wrong request",
                    first?.StartsWith("local-") == true && gateway.Level("beta", first) == "low" && !settings.Load().SaveHistoryEnabled && !controller.HandshakeStatus.StartsWith("Verified"));
                string[] Prompts(string? chat) => gateway.Requests.Where(r => r.Method == "prompt.submit" &&
                    r.Args.Field("profile") == "beta" && r.Args.Field("session_id") == chat).Select(r => r.Args.Field("text")!).ToArray();
                Expect("only a new session requests a short greeting acknowledgement before its separate handshake",
                    Prompts(first) is [HermesFixture.ExpectedIntroduction, var handshake] && handshake.StartsWith("[Hoodwin service ") &&
                    !Prompts("cli").Contains(HermesFixture.ExpectedIntroduction));
                Expect("new and existing Hermes chats both receive the question about the assistant's own name",
                    Prompts(first).Any(IdentitySelfTest.AsksForAssistantName) && Prompts("cli").Any(IdentitySelfTest.AsksForAssistantName));
                await HandshakeFixture.CheckRejectedRetries(controller, mode => gateway.Mode = mode, () => gateway.Count("prompt.submit"), Expect);
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                gateway.Mode = "lost-introduction";
                await controller.ConnectFromLauncherAsync(true, "");
                var interrupted = settings.Load().ConversationId;
                Expect("an unconfirmed introduction leaves the saved chat recoverable and stops before the handshake",
                    interrupted != first && Prompts(interrupted) is [HermesFixture.ExpectedIntroduction] && controller.VerifiedAgentName == null);
                gateway.Mode = "normal";
                await controller.ConnectAsync();
                Expect("reconnecting after the interrupted introduction checks the same chat without greeting it again",
                    controller.VerifiedAgentName == "Fixture Hermes" && settings.Load().ConversationId == interrupted &&
                    Prompts(interrupted) is [HermesFixture.ExpectedIntroduction, var retry] && retry.StartsWith("[Hoodwin service "));
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                gateway.Mode = "title-on-handshake";
                await controller.ConnectFromLauncherAsync(true, "");
                var second = settings.Load().ConversationId ?? throw new InvalidOperationException("Missing second Hermes chat.");
                Expect("another explicit New chat gets its own persistent ID and handshake", second != first && controller.HandshakeStatus == "Verified · Fixture Hermes");
                Expect("the new chat displays its native title as soon as the handshake completes",
                    settings.Load().ConversationTitle == "Title ready at handshake" && !settings.Load().ConversationTitlePending);
                var beforeRename = gateway.Count("prompt.submit");
                await gateway.PublishOnResumedSocket("session.info", second, new { profile_id = "/profiles/beta", profile_name = "beta", title = "Automatic title" });
                await controller.ActiveHermes!.InspectReasoningAsync(second, default);
                await controller.MonitorAsync();
                Expect("an asynchronous auto-title event reaches Settings", settings.Load().ConversationTitle == "Automatic title");
                await gateway.PublishOnResumedSocket("session.info", second, new { profile_id = "/profiles/alpha", profile_name = "alpha", title = "Wrong profile" });
                await gateway.PublishOnResumedSocket("session.info", "cli", new { profile_id = "/profiles/beta", profile_name = "beta", title = "Wrong chat" });
                await controller.ActiveHermes.InspectReasoningAsync(second, default);
                await controller.MonitorAsync();
                Expect("title events for sibling profiles and sessions leave the active title intact", settings.Load().ConversationTitle == "Automatic title");
                gateway.Titles[("beta", second)] = "Renamed in Hermes";
                await gateway.PublishOnResumedSocket("session.updated", second, new { operation = "rename" });
                await controller.ActiveHermes.InspectReasoningAsync(second, default);
                await controller.MonitorAsync();
                Expect("a later native rename refreshes the bound chat without sending anything",
                    settings.Load().ConversationTitle == "Renamed in Hermes" && gateway.Count("prompt.submit") == beforeRename);
                await controller.PrepareExitAsync();
                controller.Dispose();
                controller = Make(out access, out feed);
                gateway.Mode = "no-effort";
                await controller.StartAsync();
                Expect("restart restores URL, agent and logical chat; unsupported reasoning leaves chat usable",
                    controller.HandshakeStatus == "Verified · Fixture Hermes" && controller.Settings.Scope == selected && controller.Settings.ConversationId == second &&
                    controller.ActiveHermes?.CanChooseEffort == false && feed.History.Count == 0 && Prompts(second).Count(p => p == HermesFixture.ExpectedIntroduction) == 1);
                await controller.DisconnectAsync();
                var beforeProbe = gateway.Count("prompt.submit");
                foreach (var mode in new[] { "missing-profile", "missing-chat", "blocked-queue" })
                {
                    gateway.Mode = mode;
                    await controller.ConnectAsync();
                    Expect(mode + " keeps the saved destination and stops before a handshake",
                        !controller.HandshakeStatus.StartsWith("Verified") && controller.Settings.ConversationId == second &&
                        controller.Settings.Scope == selected && gateway.Count("prompt.submit") == beforeProbe);
                }
                gateway.Mode = "slow-model-info";
                await controller.ConnectAsync();
                Expect("a slow optional model lookup leaves the chat usable", controller.ActiveHermes?.CanChooseEffort == false &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes");
                await controller.DisconnectAsync();
                gateway.Mode = "no-create-effort";
                await controller.ConnectAsync();
                Expect("a Gateway without the reasoning option admits ordinary connections", controller.ActiveHermes?.CanChooseEffort == false &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes");
                if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                Expect("new sessions are independently discoverable after restart", controller.PickerChats.Any(c => c.Id == first) && controller.PickerChats.Any(c => c.Id == second));
                gateway.Mode = "lost-create";
                await controller.ConnectFromLauncherAsync(true, "");
                var creates = gateway.Count("session.create");
                await controller.ConnectAsync();
                Expect("reconnect after ambiguous creation reuses the last confirmed chat without creating another",
                    settings.Load().ConversationId == second && !settings.Load().NewChatPending && gateway.Count("session.create") == creates &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes");
                Expect("RPC boundaries exclude old content and model changes", gateway.Requests.All(r =>
                    r.Method != "session.transcript" && r.Args.Member("model").ValueKind == System.Text.Json.JsonValueKind.Undefined &&
                    (r.Method != "session.list" || !r.Args.Flag("picker")) && (r.Method != "session.resume" || r.Args.Flag("omit_messages")) &&
                    (r.Method != "session.create" || r.Args.Field("title") == null && r.Args.Field("source") == "gui") &&
                    (r.Method != "config.set" || r.Args.Field("scope") == "session" && r.Args.Field("key") == "reasoning")));
                if (!tls)
                {
                    gateway.Mode = "normal";
                    if (controller.CanDisconnect) await controller.DisconnectAsync();
                await controller.OpenChatPickerAsync();
                    var selectedProvider = controller.Providers.OfType<HermesProvider>().Single();
                    Expect("the picker offers sign-out after restoring a launch-link grant", controller.CanSignOut(selectedProvider, controller.PickerScope));
                    using var sibling = new HermesFixture(false) { RequireGrant = true };
                    using var siblingAccess = new HermesAccess(root, sibling.Handler());
                    await siblingAccess.RedeemAsync(sibling.Url, new Uri(sibling.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri, default);
                    await controller.SignOutAsync(selectedProvider, controller.PickerScope);
                    await controller.BrowseAsync(selected);
                    Expect("sign-out forgets the saved grant and a fresh socket requires sign-in", controller.PickerSignInRequired && gateway.Launches == 1);
                    using var siblingSocket = await siblingAccess.DialAsync(sibling.Url, default);
                    Expect("a separate endpoint keeps its independent sign-in", siblingSocket.State == System.Net.WebSockets.WebSocketState.Open);
                }
                Expect("each authenticated WebSocket consumed a fresh ticket", gateway.Dials.Count > 1 && gateway.Dials.Distinct().Count() == gateway.Dials.Count && gateway.Faults.Count == 0);
            }
            finally { controller.Dispose(); }
        }
    }
    static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
