internal static class HermesChecks
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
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
            SetupController Make(out HermesAccess access, out UserConversation feed)
            {
                access = new(root, gateway.Handler());
                var providers = new ProviderCatalog(new ChatGptProvider(web, web, () => new LifecycleSelfTest.FakeBrowser()), new HermesProvider(access));
                feed = new(providers, Path.Combine(root, "user.json"));
                return new(providers, settings, new ServiceCoordinator(providers, Path.Combine(root, "service.json")),
                    new GameSessions(processes, Path.Combine(root, "game.json")), feed, manageLifecycle: true);
            }
            var controller = Make(out var access, out var feed);
            try
            {
                await controller.StartAsync();
                await controller.AttachAsync(processes.Process);
                await controller.OpenChatPickerAsync();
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
                Expect("cancel preserves attached game and ChatGPT destination", controller.GameReady && controller.Settings.Scope.ProviderId == "chatgpt");
                await controller.OpenChatPickerAsync();
                await controller.BrowseAsync(selected);
                await controller.SelectAsync("cli");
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
                await controller.SendTextAsync("Show all pictures");
                var partial = feed.History.Last();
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
                Expect("reopening saved image placeholders preserves each Gateway explanation",
                    (await archive.RestoreAsync(1)).Single().ResponseImages.Select(i => i.UnavailableReason).SequenceEqual(reasons));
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
                await controller.SetHermesEffortAsync("high");
                Expect("reasoning updates one session and leaves its sibling and model alone",
                    gateway.Level("beta", "cli") == "high" && gateway.Level("alpha", "cli") == "medium" && gateway.Level("beta", "gui") == "medium" &&
                    controller.ActiveHermes?.EffectiveEffort == "high");
                gateway.Mode = "unchanged-level";
                await controller.SetHermesEffortAsync("medium");
                Expect("an acknowledgement inconsistent with readback keeps the reported level and explains the failure",
                    controller.ActiveHermes?.Effort == "high" && controller.Message.Contains("did not report the requested level"));
                gateway.Mode = "clamped";
                await controller.SetHermesEffortAsync("xhigh");
                Expect("the requested and effective levels remain distinguishable when the owner clamps them",
                    controller.ActiveHermes?.Effort == "xhigh" && controller.ActiveHermes.EffectiveEffort == "medium" && gateway.Level("beta", "gui") == "medium");
                gateway.Mode = "normal";
                await controller.SetHermesEffortAsync("reset");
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
                gateway.Mode = "lost-submit";
                var submissions = gateway.Count("prompt.submit");
                await controller.SendTextAsync("once");
                Expect("connection loss before acknowledgement fails once", feed.History.Last().Failure != null && gateway.Count("prompt.submit") == submissions + 1);
                gateway.Mode = "normal";
                await controller.ConnectAsync();
                Expect("reconnect reopens only the confirmed destination and sends a fresh handshake",
                    controller.HandshakeStatus == "Verified · Fixture Hermes" &&
                    gateway.Requests.Count(r => r.Method == "prompt.submit" && r.Args.Field("text")?.EndsWith(" once") == true) == 1);
                await controller.OpenChatPickerAsync();
                gateway.Mode = "bad-handshake";
                await controller.NewChatAsync(reasoningEffort: "low");
                var first = settings.Load().ConversationId;
                Expect("creation persists the ID and chosen effort even when handshake fails with history off",
                    first?.StartsWith("local-") == true && gateway.Level("beta", first) == "low" && !settings.Load().SaveHistoryEnabled && !controller.HandshakeStatus.StartsWith("Verified"));
                string[] Prompts(string? chat) => gateway.Requests.Where(r => r.Method == "prompt.submit" &&
                    r.Args.Field("profile") == "beta" && r.Args.Field("session_id") == chat).Select(r => r.Args.Field("text")!).ToArray();
                Expect("only a new session requests a short greeting acknowledgement before its separate handshake",
                    Prompts(first) is [HermesFixture.ExpectedIntroduction, var handshake] && handshake.StartsWith("[Hoodwin service ") &&
                    !Prompts("cli").Contains(HermesFixture.ExpectedIntroduction));
                Expect("new and existing Hermes chats both receive the question about the assistant's own name",
                    Prompts(first).Any(IdentitySelfTest.AsksForAssistantName) && Prompts("cli").Any(IdentitySelfTest.AsksForAssistantName));
                await controller.OpenChatPickerAsync();
                gateway.Mode = "lost-introduction";
                await controller.NewChatAsync();
                var interrupted = settings.Load().ConversationId;
                Expect("an unconfirmed introduction leaves the saved chat recoverable and stops before the handshake",
                    interrupted != first && Prompts(interrupted) is [HermesFixture.ExpectedIntroduction] && controller.VerifiedAgentName == null);
                gateway.Mode = "normal";
                await controller.ConnectAsync();
                Expect("reconnecting after the interrupted introduction checks the same chat without greeting it again",
                    controller.VerifiedAgentName == "Fixture Hermes" && settings.Load().ConversationId == interrupted &&
                    Prompts(interrupted) is [HermesFixture.ExpectedIntroduction, var retry] && retry.StartsWith("[Hoodwin service "));
                await controller.OpenChatPickerAsync();
                gateway.Mode = "title-on-handshake";
                await controller.NewChatAsync();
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
                    !controller.CanSetHermesEffort && feed.History.Count == 0 && Prompts(second).Count(p => p == HermesFixture.ExpectedIntroduction) == 1);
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
                Expect("a slow optional model lookup leaves the chat usable", !controller.CanSetHermesEffort &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes");
                await controller.DisconnectAsync();
                gateway.Mode = "no-create-effort";
                await controller.ConnectAsync();
                Expect("a Gateway without the reasoning option admits ordinary connections", !controller.CanSetHermesEffort &&
                    controller.HandshakeStatus == "Verified · Fixture Hermes");
                await controller.OpenChatPickerAsync();
                Expect("new sessions are independently discoverable after restart", controller.PickerChats.Any(c => c.Id == first) && controller.PickerChats.Any(c => c.Id == second));
                gateway.Mode = "lost-create";
                await controller.NewChatAsync();
                var creates = gateway.Count("session.create");
                await controller.ConnectAsync();
                Expect("ambiguous creation never creates again on Connect", settings.Load().NewChatPending && gateway.Count("session.create") == creates && !controller.HandshakeStatus.StartsWith("Verified"));
                Expect("RPC boundaries exclude old content and model changes", gateway.Requests.All(r =>
                    r.Method != "session.transcript" && r.Args.Member("model").ValueKind == System.Text.Json.JsonValueKind.Undefined &&
                    (r.Method != "session.list" || !r.Args.Flag("picker")) && (r.Method != "session.resume" || r.Args.Flag("omit_messages")) &&
                    (r.Method != "session.create" || r.Args.Field("title") == null && r.Args.Field("source") == "gui") &&
                    (r.Method != "config.set" || r.Args.Field("scope") == "session" && r.Args.Field("key") == "reasoning")));
                if (!tls)
                {
                    gateway.Mode = "normal";
                    await controller.OpenChatPickerAsync();
                    Expect("the picker offers sign-out after restoring a launch-link grant", controller.CanSignOutHermes);
                    using var sibling = new HermesFixture(false) { RequireGrant = true };
                    using var siblingAccess = new HermesAccess(root, sibling.Handler());
                    await siblingAccess.RedeemAsync(sibling.Url, new Uri(sibling.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri, default);
                    await controller.SignOutHermesAsync();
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
    public static async Task CheckWindowsAsync(string root, Action<string, bool> check)
    {
        using var gateway = new HermesFixture(false, emptyAlpha: true) { RequireGrant = true };
        gateway.SetLevel("beta", "gui", "high");
        var scope = new ProviderScope(HermesProvider.Id, gateway.Url.AbsoluteUri, "beta");
        var store = new SettingsStore(Path.Combine(root, "settings.json"));
        store.Save(new() { Scope = scope, ConversationId = "cli", ConversationTitle = "CLI fixture", SaveHistoryEnabled = false });
        var browser = new LifecycleSelfTest.FakeBrowser();
        var catalog = new ProviderCatalog(new ChatGptProvider(browser, browser, () => new LifecycleSelfTest.FakeBrowser()),
            new CodexProvider(new CodexCli(() => [], _ => Task.FromResult<string?>(null)), root),
            new HermesProvider(new HermesAccess(root, gateway.Handler())));
        using var controller = new SetupController(catalog, store, new ServiceCoordinator(catalog, Path.Combine(root, "service.json")), manageLifecycle: true);
        await controller.StartAsync();
        using var settings = new MainSettingsForm(controller) { Opacity = 0, ShowInTaskbar = false };
        settings.Show();
        var fields = Children(settings).ToArray();
        var signIn = fields.OfType<Button>().Single(b => b.Text == "Sign in");
        check("Hermes sign-in is available for a gated Webapp", signIn.Visible && signIn.Enabled);
        var drive = DriveSignIn();
        signIn.PerformClick();
        await drive;
        await controller.ConnectAsync();
        check("Hoodwin's isolated WebView login authorizes a fresh socket", controller.HandshakeStatus == "Verified · Fixture Hermes" &&
            gateway.BrowserLogins == 1 && gateway.CookieRotations == 2);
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
            var view = new ResponseImagesView(300);
            view.Present([new ResponseImage(failed.Id, failed.State) { UnavailableReason = failed.UnavailableReason }], provider: "Hermes");
            view.Measure(new System.Windows.Size(120, double.PositiveInfinity));
            view.Arrange(new System.Windows.Rect(view.DesiredSize));
            var slot = view.Children.OfType<HistoryImageSlot>().Single();
            var panel = ((System.Windows.Controls.Grid)slot.Child).Children.OfType<System.Windows.Controls.StackPanel>().Single();
            var caption = panel.Children.OfType<System.Windows.Controls.TextBlock>().Single();
            check("a narrow chat slot wraps and displays the full server detail",
                caption.Text == "Image unavailable · Hermes HTTP 403 · Path outside media roots" &&
                caption.ActualHeight > 34 && slot.ActualHeight >= caption.ActualHeight);
        }
        check("Hermes Settings shows the confirmed profile, chat and reasoning without a model selector",
            fields.OfType<Label>().Any(l => l.Visible && l.Text == "Hermes · beta") &&
            fields.OfType<Label>().Any(l => l.Visible && l.Text == "CLI fixture") &&
            fields.OfType<ComboBox>().Single(c => c.AccessibleName == "Hermes reasoning level").Visible &&
            !fields.OfType<ComboBox>().Single(c => c.AccessibleName == "Codex model").Visible);
        using var picker = new ChatPickerForm(controller) { Opacity = 0, ShowInTaskbar = false };
        picker.Show(settings);
        await Until(() => controller.PickerReady);
        var controls = Children(picker).ToArray();
        check("The same Settings picker offers ChatGPT, Codex and Hermes",
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Provider").Items.Cast<ITransportProvider>()
                .Select(p => p.DisplayName).SequenceEqual(["ChatGPT", "Codex", "Hermes"]));
        var url = controls.OfType<TextBox>().Single(c => c.AccessibleName == "Hermes Webapp URL");
        var agents = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Agent or profile");
        check("The Hermes picker restores the endpoint and selected profile", url.Text == gateway.Url.AbsoluteUri && agents.SelectedItem is ProviderAgent { Id: "beta" });
        var rows = controls.OfType<ListBox>().Single();
        var effort = ChatEffort(picker);
        check("The picker has one reasoning field next to the agent",
            effort.Parent == agents.Parent && controls.OfType<ComboBox>().Count(c => c.Items.Contains(HermesEfforts.Default)) == 1);
        var resumes = gateway.Count("session.resume");
        var prompts = gateway.Count("prompt.submit");
        await Until(() => effort.SelectedItem as string == "medium");
        check("The selected row displays its native level and the confirmed agent's name",
            effort.Visible && controls.OfType<Label>().Any(l => l.Visible && l.Text == "Agent: Fixture Hermes"));
        rows.SelectedItem = controller.PickerChats.Single(c => c.Id == "gui");
        await Until(() => effort.SelectedItem as string == "high");
        effort.SelectedItem = "low";
        rows.SelectedItem = controller.PickerChats.Single(c => c.Id == "cli");
        rows.SelectedItem = controller.PickerChats.Single(c => c.Id == "gui");
        await Until(() => effort.SelectedItem as string == "high");
        check("Switching rows discards edits and reads only metadata for the latest row",
            gateway.Count("config.set") == 0 &&
            gateway.Count("session.resume") == resumes && gateway.Count("prompt.submit") == prompts);
        gateway.Mode = "missing-row-info";
        rows.SelectedItem = controller.PickerChats.Single(c => c.Id == "bot");
        await Until(() => controls.OfType<Label>().Any(l => l.Visible && l.Text == "Reasoning (new chat only)"));
        check("Unavailable row metadata leaves the row selectable and the field available for creation",
            effort.Visible && effort.Enabled && effort.SelectedItem as string == HermesEfforts.Default && ButtonIn(picker, "Save selected chat").Enabled);
        effort.SelectedItem = "low";
        gateway.Mode = "missing-level";
        rows.SelectedItem = controller.PickerChats.Single(c => c.Id == "cli");
        await Until(() => controls.OfType<Label>().Any(l => l.Visible && l.Text == "Reasoning (new chat only)"));
        check("An absent native reasoning field is distinguishable from the profile default",
            effort.SelectedItem as string == HermesEfforts.Default && gateway.Count("config.set") == 0);
        gateway.Mode = "no-effort";
        agents.SelectedItem = controller.PickerAgents.Single(a => a.Id == "alpha");
        await Until(() => controller.PickerReady && controller.PickerScope.AgentId == "alpha");
        check("An empty profile without reasoning support still shows the field and permits default creation",
            rows.Items.Count == 0 && effort.Visible && !effort.Enabled && effort.SelectedIndex == -1 && ButtonIn(picker, "Use new chat").Enabled &&
            controls.OfType<Label>().Any(l => l.Visible && l.Text == "Reasoning unavailable"));
        check("A signed-in dashboard reads public model capabilities without sending login data",
            gateway.PublicModelReads > 0 && gateway.SignedInModelReads == 0);
        gateway.Mode = "missing-model-info";
        await controller.BrowseAsync(controller.PickerScope);
        check("Missing profile metadata is shown as unknown and leaves default creation available",
            controls.OfType<Label>().Any(l => l.Visible && l.Text == "Reasoning support unknown") &&
            !effort.Enabled && ButtonIn(picker, "Use new chat").Enabled);
        gateway.Mode = "protected-model-info";
        ButtonIn(picker, "Refresh").PerformClick();
        await Until(() => effort.Enabled && gateway.SignedInModelReads > 0);
        check("Refresh recovers reasoning when the metadata endpoint requires the dashboard login",
            effort.SelectedItem as string == HermesEfforts.Default && gateway.BrowserLogins == 1 &&
            gateway.Count("session.resume") == resumes && gateway.Count("prompt.submit") == prompts);
        gateway.Mode = "normal";
        url.Text = "http://remote.invalid";
        check("Editing the URL disables actions on the previous chat list", !controls.OfType<Button>().Single(b => b.Text == "Refresh").Enabled &&
            !controls.OfType<Button>().Single(b => b.Text == "Use new chat").Enabled);
        controls.OfType<Button>().Single(b => b.Text == "Cancel").PerformClick();
        check("Cancelling a browsed agent keeps the confirmed chat and reuses rotated cookies", store.Load().Scope == scope &&
            store.Load().ConversationId == "cli" && gateway.BrowserLogins == 1 && gateway.CookieRotations >= 3 && gateway.Count("config.set") == 0);
        using (var editOther = OpenPicker())
        {
            await Until(() => controller.PickerReady);
            Children(editOther).OfType<ListBox>().Single().SelectedItem = controller.PickerChats.Single(c => c.Id == "gui");
            await Until(() => ChatEffort(editOther).SelectedItem as string == "high");
            ChatEffort(editOther).SelectedItem = "low";
            ButtonIn(editOther, "Save selected chat").PerformClick();
            await Until(() => controller.VerifiedAgentName == "Fixture Hermes" && controller.Settings.ConversationId == "gui" && !controller.Busy);
            check("Saving a different row writes only the chosen session before connecting",
                gateway.Level("beta", "gui") == "low" && gateway.Level("beta", "cli") == "medium" && gateway.Count("config.set") == 1);
        }
        prompts = gateway.Count("prompt.submit");
        using (var editActive = OpenPicker())
        {
            await Until(() => ChatEffort(editActive).SelectedItem as string == "low");
            ChatEffort(editActive).SelectedItem = "medium";
            ButtonIn(editActive, "Save selected chat").PerformClick();
            await Until(() => controller.ActiveHermes?.Effort == "medium" && !controller.Busy);
            check("Saving medium on the current row updates it once without another handshake",
                gateway.Count("config.set") == 2 && gateway.Count("prompt.submit") == prompts);
        }
        using (var account = OpenPicker())
        {
            await Until(() => ChatEffort(account).SelectedItem as string == "medium");
            check("Reopening the picker restores the explicitly saved medium level",
                ChatEffort(account).Visible && gateway.Count("config.set") == 2);
            ButtonIn(account, "Sign out").PerformClick();
            await Until(() => account.Enabled && controller.PickerSignInRequired);
            check("Sign out disconnects, clears the isolated WebView login and preserves the saved destination",
                controller.State == ConnectionState.Disconnected && store.Load().ConversationId == "gui" && controller.VerifiedAgentName == null &&
                ButtonIn(account, "Sign in").Enabled && !ButtonIn(account, "Sign out").Visible);
            var signedOutChannel = controller.HermesPicker;
            drive = DriveSignIn(dialog =>
            {
                HermesSignInDriver.UseLink(dialog, "invalid link");
                check("A rejected launch link stays editable in the sign-in window",
                    dialog.Visible && HermesSignInDriver.Feedback(dialog).Message.Text.Contains("Could not redeem"));
                dialog.Close();
            });
            ButtonIn(account, "Sign in").PerformClick();
            await drive;
            await Until(() => controller.PickerSignInCancelled && !controller.SigningIn);
            check("Closing sign-in after a rejected launch link keeps the same picker available for retry",
                controller.PickerSignInRequired && !controller.PickerBusy && controller.HermesPicker == signedOutChannel &&
                ButtonIn(account, "Sign in").Enabled);
            int lists = gateway.Count("profiles.list");
            drive = DriveSignIn();
            ButtonIn(account, "Sign in").PerformClick();
            await drive;
            await Until(() => controller.PickerReady);
            check("Webapp sign-in refreshes the selected profile and chat list once", gateway.BrowserLogins == 2 &&
                gateway.Count("profiles.list") == lists + 1 && controller.PickerScope == scope &&
                controller.PickerChats.Any(c => c.Id == "gui") && gateway.Count("prompt.submit") == prompts);

            ButtonIn(account, "Sign out").PerformClick();
            await Until(() => account.Enabled && controller.PickerSignInRequired);
            lists = gateway.Count("profiles.list");
            drive = DriveSignIn(dialog =>
            {
                HermesSignInDriver.UseLink(dialog, new Uri(gateway.Url, "webapp/launch#ticket=" + HermesFixture.Launch).AbsoluteUri);
            });
            ButtonIn(account, "Sign in").PerformClick();
            await drive;
            await Until(() => controller.PickerReady);
            check("Launch-link redemption refreshes the same picker once and preserves the saved chat",
                gateway.Launches == 1 && gateway.Count("profiles.list") == lists + 1 &&
                controller.PickerScope == scope && controller.PickerChats.Any(c => c.Id == "gui") &&
                store.Load().ConversationId == "gui" && gateway.Count("prompt.submit") == prompts);
            account.Close();
        }
        var writes = gateway.Count("config.set");
        var creates = gateway.Count("session.create");
        string firstChat;
        using (var empty = OpenPicker())
        {
            await Until(() => ChatEffort(empty).SelectedItem as string == "medium");
            var profiles = Children(empty).OfType<ComboBox>().Single(c => c.AccessibleName == "Agent or profile");
            profiles.SelectedItem = controller.PickerAgents.Single(a => a.Id == "alpha");
            await Until(() => controller.PickerReady && controller.PickerScope.AgentId == "alpha");
            var shared = ChatEffort(empty);
            check("Switching to an empty profile offers the shared field with the profile default",
                Children(empty).OfType<ListBox>().Single().Items.Count == 0 && shared.Visible && shared.Enabled &&
                shared.SelectedItem as string == HermesEfforts.Default && !ButtonIn(empty, "Save selected chat").Enabled &&
                gateway.Count("session.create") == creates);
            shared.SelectedItem = "high";
            ButtonIn(empty, "Use new chat").PerformClick();
            await Until(() => controller.VerifiedAgentName != null && controller.Settings.Scope.AgentId == "alpha" && !controller.Busy);
            firstChat = controller.Settings.ConversationId!;
            check("The first chat is created in the chosen profile with the displayed level",
                gateway.Count("session.create") == creates + 1 && gateway.Level("alpha", firstChat) == "high" &&
                gateway.Count("config.set") == writes && gateway.Level("beta", "gui") == "medium");
        }
        var beforeBrowse = gateway.Count("prompt.submit");
        check("The permanent ID is displayed while the new chat is waiting for a native title",
            fields.OfType<Label>().Any(l => l.Visible && l.Text == firstChat) && store.Load().ConversationTitlePending);
        gateway.Titles[("alpha", firstChat)] = "First fox chat";
        using (var browse = OpenPicker())
        {
            await Until(() => controller.PickerReady && controller.PickerChats.Any(c => c.Id == firstChat && c.Title == "First fox chat"));
            ButtonIn(browse, "Cancel").PerformClick();
        }
        await controller.MonitorAsync();
        check("Returning from Choose chat displays and saves the native title without selecting or sending again",
            fields.OfType<Label>().Any(l => l.Visible && l.Text == "First fox chat") && store.Load().ConversationTitle == "First fox chat" &&
            !store.Load().ConversationTitlePending && store.Load().ConversationId == firstChat && gateway.Count("prompt.submit") == beforeBrowse);
        using (var another = OpenPicker())
        {
            var shared = ChatEffort(another);
            await Until(() => shared.SelectedItem as string == "high");
            shared.SelectedItem = "low";
            ButtonIn(another, "Use new chat").PerformClick();
            await Until(() => controller.VerifiedAgentName != null && controller.Settings.ConversationId != firstChat && !controller.Busy);
            check("Use new chat takes the shared field and preserves the highlighted chat's own level",
                gateway.Count("session.create") == creates + 2 && gateway.Level("alpha", controller.Settings.ConversationId!) == "low" &&
                gateway.Level("alpha", firstChat) == "high" && gateway.Count("config.set") == writes);
        }
        await controller.PrepareExitAsync();

        ChatPickerForm OpenPicker()
        {
            var form = new ChatPickerForm(controller) { Opacity = 0, ShowInTaskbar = false };
            form.Show(settings);
            return form;
        }
        static ComboBox ChatEffort(Form form) => Children(form).OfType<ComboBox>().Single(c => c.AccessibleName == "Hermes reasoning level");
        static Button ButtonIn(Form form, string text) => Children(form).OfType<Button>().Single(b => b.Text == text);

        async Task DriveSignIn(Action<Form>? interact = null)
        {
            Form? dialog = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            try
            {
                while ((dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text.StartsWith("Sign in to Hermes"))) == null)
                    await Task.Delay(25, timeout.Token);
                dialog.Opacity = 0;
                var dashboard = await HermesSignInDriver.WaitForDashboardAsync(dialog, gateway.Url, timeout.Token);
                if (interact == null) await HermesSignInDriver.SubmitFixtureFormAsync(dashboard);
                else interact(dialog);
                while (dialog.Visible) await Task.Delay(25, timeout.Token);
            }
            finally { if (dialog is { IsDisposed: false, Visible: true }) dialog.Close(); }
        }

        static IEnumerable<Control> Children(Control parent) => parent.Controls.Cast<Control>()
            .SelectMany(child => new[] { child }.Concat(Children(child)));
    }

    static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
