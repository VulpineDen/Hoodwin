// Offline lifecycle fixtures: no real page, game, clipboard or user profile.
internal static partial class LifecycleSelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    const string Other = "87654321-1234-1234-1234-123456789abc";
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        string? lastIoFailure = null;
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> ioTrace = (_, e) => {
            if (e.Exception is UnauthorizedAccessException) lastIoFailure = e.Exception.ToString();
        };
        AppDomain.CurrentDomain.FirstChanceException += ioTrace;
        void Check(string name, bool pass) => check("lifecycle: " + name + (!pass && lastIoFailure != null ? " | " + lastIoFailure : ""), pass);
        try {
        await CheckMessagePrefixesAsync(directory, Check);
        await CheckGameJournalRecoveryAsync(directory, Check);
        using (var f = new Fixture(directory)) {
            f.Browser.HandshakeGate = new(); f.Gameplay.PageGate = new(); f.Gameplay.User.UploadReady = new();
            var connecting = f.Controller.StartAsync();
            await Wait(() => f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanSend);
            Check("F8 admits the composer before the connection and gameplay page are ready", f.Controller.GameReady && f.Controller.CanSend && f.Controller.Busy && f.Controller.AgentName == "agent");
            f.Conversation.Draft = "First waiting question";
            await f.Controller.SendTextAsync(f.Conversation.Draft);
            var turn = f.Conversation.History.Single();
            Check("Send immediately clears text and creates one unsent waiting row", f.Conversation.Draft == "" && f.Controller.HasQueuedMessage && !turn.Submitted && f.Conversation.Pending == null && f.Controller.WaitingText(turn) == "Waiting for agent…" && f.Gameplay.User.Sends == 0);
            var chatWindow = new ChatOverlay(f.Controller) { Opacity = 0, ShowActivated = false };
            try {
            chatWindow.Show(); chatWindow.UpdateLayout(); await Task.Delay(60);
            Check("rendered queued response uses generic agent label before acknowledgement", VisualText(chatWindow).Contains("Waiting for agent…"));
            f.Controller.SetHideGamePrefix(false);
            await Wait(() => VisualText(chatWindow).Contains("[Hoodwin | game=fixture-game] First waiting question"));
            await f.Controller.SendTextAsync("Must not become a second queued message");
            f.Conversation.Draft = "Next independent draft";
            Check("queue is bounded to one message", !f.Controller.CanSend && f.Conversation.History.Count == 1);
            f.Browser.HandshakeGate.SetResult(true);
            await connecting;
            Check("connection alone cannot release the waiting turn", f.Gameplay.User.Sends == 0 && !attach.IsCompleted);
            f.Gameplay.PageGate.SetResult(true);
            await Wait(() => f.Gameplay.User.LastRequest != null);
            Check("acknowledged name replaces agent before the first ordinary response", f.Controller.AgentName == "Fixture" && turn.AgentName == "Fixture" && f.Controller.WaitingText(turn) == "Waiting for Fixture…");
            chatWindow.UpdateLayout(); await Task.Delay(60);
            Check("rendered waiting label changes to acknowledged agent name", VisualText(chatWindow).Contains("Waiting for Fixture…") && !VisualText(chatWindow).Contains("Waiting for agent…"));
            f.Gameplay.User.UploadReady.SetResult(true); await attach;
            Check("handshake drains one message with the same row and keeps next draft", f.Gameplay.User.Sends == 1 && f.Browser.Requests.Count == 1 && f.Conversation.History.Single() == turn && turn.Complete && !f.Controller.HasQueuedMessage && f.Conversation.Draft == "Next independent draft");
            Check("queued row and provider use the same frozen process prefix once",
                f.Gameplay.User.LastRequest?.SubmittedText == "[Hoodwin | game=fixture-game] First waiting question");
            } finally { chatWindow.Close(); }
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(browseOnly: true);
            f.Browser.HandshakeGate = new(); f.Browser.IntroductionGate = new(); f.Gameplay.User.UploadReady = new();
            var selecting = f.Controller.ConnectFromLauncherAsync(true, "");
            await Wait(() => f.Services.Pending != null);
            Check("Attach waits for a new conversation's identity and access", !f.Controller.CanAttach && !await f.Controller.AttachAsync(f.Processes.Process));
            f.Browser.IntroductionGate.SetResult(true);
            await Wait(() => f.Controller.CanAttach);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanSend);
            var scope = f.Controller.InteractionChat!;
            using var pixels = new Bitmap(8, 8); using var bytes = new MemoryStream(); pixels.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            var data = new System.Windows.DataObject(); data.SetData("PNG", new MemoryStream(bytes.ToArray()), false);
            var chatWindow = new ChatOverlay(f.Controller, () => data);
            try {
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var attachmentField = typeof(ChatOverlay).GetField("attachment", fields)!;
            f.Conversation.Draft = "Frozen comment";
            chatWindow.TryPasteImage(); await chatWindow.PasteOperation;
            var image = (ImageSelection)attachmentField.GetValue(chatWindow)!;
            await chatWindow.SendComposerAsync();
            var turn = f.Conversation.History.Single();
            Check("a verified chat accepts one queued image before the handshake finishes", f.Controller.Settings.ConversationId == Chat && f.Controller.HasQueuedMessage && turn.Chat == f.Controller.HistoryChat && f.Gameplay.User.Sends == 0);
            f.Conversation.Draft = "Keep new text";
            chatWindow.TryPasteImage(); await chatWindow.PasteOperation;
            var nextImage = attachmentField.GetValue(chatWindow);
            Check("image send clears attachment immediately and permits another paste during handshake", nextImage != null && !ReferenceEquals(nextImage, image) && f.Controller.HasQueuedMessage && f.Gameplay.User.Sends == 0);
            f.Browser.HandshakeGate.SetResult(true); await Wait(() => f.Gameplay.User.LastRequest != null);
            Check("new-chat ID assignment preserves the next pasted image", ReferenceEquals(nextImage, attachmentField.GetValue(chatWindow)));
            f.Gameplay.User.UploadReady.SetResult(true); await Task.WhenAll(attach, selecting);
            Check("remote chat assignment preserves image scope and exact payload", f.Controller.InteractionChat == scope && f.Controller.Settings.ConversationId == Chat && turn.Chat == Chat && f.Gameplay.User.LastRequest?.ConversationId == Chat && f.Gameplay.User.LastRequest?.SubmittedText == "[Hoodwin | game=fixture-game] Frozen comment" && f.Gameplay.User.LastRequest?.ImageBytes?.SequenceEqual(image.Bytes) == true && f.Conversation.Draft == "Keep new text");
            } finally { chatWindow.Close(); }
        }
        using (var f = new Fixture(directory)) {
            f.Browser.HandshakeGate = new(); f.Browser.FailHandshake = true;
            var connecting = f.Controller.StartAsync(); await Wait(() => f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.CanSend);
            await f.Controller.SendTextAsync("Keep through handshake failure");
            var turn = f.Conversation.History.Single(); f.Conversation.Draft = "New draft survives reconnect";
            f.Browser.HandshakeGate.SetResult(true); await Task.WhenAll(attach, connecting);
            Check("handshake failure leaves a visible unsent row and enables only Connect", f.Controller.HasQueuedMessage && f.Controller.State == ConnectionState.ServiceError && turn.SubmissionError?.StartsWith("Not sent.") == true && f.Gameplay.User.Sends == 0 && f.Controller.CanConnect && !f.Controller.CanDisconnect);
            Check("the failed handshake retains its cause for recovery", f.Controller.Message.Contains("Local handshake failure"));
            await f.Controller.ConnectAsync();
            Check("explicit reconnect retires the failed handshake and queued send without reading or resending", f.Controller.State == ConnectionState.Idle && f.Controller.Games?.Current == null && !f.Controller.HasQueuedMessage && f.Services.Pending == null && f.Browser.Requests.Count == 2 && f.Browser.RecoveredIds.Count == 0 && f.Gameplay.User.Sends == 0 && !turn.Complete && f.Conversation.Draft == "New draft survives reconnect");
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("attachment reuses the fresh reconnect handshake", f.Controller.CanSend && f.Browser.Requests.Count == 2 && f.Browser.RecoveredIds.Count == 0 && f.Gameplay.User.Sends == 0 && f.Conversation.Draft == "New draft survives reconnect");
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            f.Gameplay.User.Pause = true;
            var send = f.Controller.SendTextAsync("Cancel this response");
            await Wait(() => f.Conversation.History.Single().Response.Length > 0);
            f.Controller.CancelMessageOperation();
            await send.WaitAsync(TimeSpan.FromSeconds(5));
            Check("Cancel during an ordinary response exposes recovery and cannot cancel a second operation",
                f.Controller.State == ConnectionState.ServiceError && f.Controller.Message.Contains("FOX IT!") &&
                !f.Controller.CanCancelMessageOperation && f.Controller.CanConnect && f.Gameplay.UserCalls == 1);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.HandshakeGate = new(); var connecting = f.Controller.StartAsync(); await Wait(() => f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.CanSend);
            f.Gameplay.User.FailPreparation = true;
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Retain queued image on upload failure", new([1], "retry.png", "image/png", "fixture"));
            f.Browser.HandshakeGate.SetResult(true); await Task.WhenAll(attach, connecting);
            Check("failed upload after handshake retains the unsent queued image until an explicit action", f.Controller.HasQueuedMessage && f.Conversation.Pending is { MayHaveSent: false, ImageName: not null } && f.Gameplay.User.Sends == 0);
            f.Gameplay.User.FailPreparation = false; await f.Controller.ReconnectAsync();
            Check("reconnect archives an unsent screenshot locally without sending or inspecting its browser draft", f.Controller.State == ConnectionState.Idle && !f.Controller.HasQueuedMessage && f.Conversation.Pending == null && f.Conversation.History.Count == 0 && f.Gameplay.UserCalls == 1 && f.Gameplay.User.Sends == 0 && f.Gameplay.User.Discards == 0 && f.Controller.LastRecoveryRecord != null);
        }
        using (var f = new Fixture(directory))
        {
            f.Browser.HandshakeGate = new(); var connecting = f.Controller.StartAsync(); await Wait(() => f.Services.Pending != null);
            f.Gameplay.User.Uncertain = true;
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanSend);
            const string queuedText = "Excluded while the handshake owns the browser";
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, queuedText, new([1], "excluded.png", "image/png", "fixture"));
            var id = f.Conversation.Waiting!.Turn.Id;
            await f.Conversation.ClearSavedHistoryAsync();
            f.Browser.HandshakeGate.SetResult(true);
            await Task.WhenAll(attach, connecting);
            Check("clear exclusion follows the queued ID into the checkpoint", f.Conversation.Pending is { ExcludeFromHistory: true } pending && pending.Id == id);
            await f.Controller.ReconnectAsync();
            var json = File.ReadAllText(f.Controller.LastRecoveryRecord!);
            using var record = System.Text.Json.JsonDocument.Parse(json);
            Check("Clear history before queued send omits the later receipt payload from recovery",
                !json.Contains(queuedText) && record.RootElement.GetProperty("UserRequest").ValueKind == System.Text.Json.JsonValueKind.Null &&
                record.RootElement.GetProperty("UserIdentity").GetProperty("ExcludeFromHistory").GetBoolean() &&
                Directory.GetFiles(Path.GetDirectoryName(f.Controller.LastRecoveryRecord!)!, "image-*.bin").Length == 0);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.HandshakeGate = new(); var connecting = f.Controller.StartAsync(); await Wait(() => f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.CanSend);
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Do not send after exit", new([1], "cancelled.png", "image/png", "fixture"));
            f.Conversation.Draft = "Do not overwrite";
            f.Processes.Alive = false; await f.Controller.MonitorAsync();
            Check("game exit cancels queued payload without replacing next draft", !f.Controller.HasQueuedMessage && f.Gameplay.User.Sends == 0 && f.Conversation.Draft == "Do not overwrite");
            f.Browser.HandshakeGate.SetResult(true); await Task.WhenAll(attach, connecting); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("late handshake cannot submit cancelled message", f.Gameplay.User.Sends == 0 && f.Browser.Requests.Select(r => r.Kind).SequenceEqual(["connection"]) && f.Browser.Releases == 1 && f.Gameplay.Releases == 1);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            Check("startup checks the connection once and releases its browser", f.Controller.HandshakeStatus == "Verified · Fixture" && f.Controller.State == ConnectionState.Idle && f.Browser.Releases == 1 && f.Browser.Requests.Single().Kind == "connection");
            await f.Controller.DisconnectAsync();
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.ConnectFromLauncherAsync(false, Other);
            Check("committing a new conversation checks the selected target", f.Store.Load().ConversationId == Other && f.Browser.Requests.Count == 2 && f.Browser.Requests[^1].ConversationId == Other);
            Check("connected destination stays locked against accidental edits", !f.Controller.CanEditDestination && f.Store.Load().ConversationId == Other && f.Browser.Requests.Count == 2);
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.AttachAsync(f.Processes.Process);
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            await f.Controller.MonitorAsync();
            Check("repeated F8 and game exit release only gameplay controls and never send service notices", f.Browser.Requests.Count == 2 && f.Gameplay.Releases == 2 && !f.Services.HasEndings);
            f.Processes.Alive = true; f.Processes.Process = f.Processes.Process with { StartedUtc = 2 };
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("the next game reuses the verified connection", f.Controller.GameReady && f.Browser.Requests.Count == 2);
        }
        using (var f = new Fixture(directory)) {
            f.Picker.State = f.Browser.State = "signIn"; await f.Controller.StartAsync();
            Check("expired startup login retains direct manual sign-in without sending", f.Controller.State == ConnectionState.SignInRequired && f.Controller.CanSignIn && f.Browser.Requests.Count == 0 && f.Browser.Releases == 0);
#if HOODWIN_LOCALIZATION
            var signInRequired = Hoodwin.Localization.UiLanguage.Get("NeedSignIn");
#else
            const string signInRequired = "Sign-in required";
#endif
            Check("F8 before sign-in preserves the manual setup action",
                !await f.Controller.AttachAsync(f.Processes.Process) && f.Controller.CanSignIn && f.Controller.HandshakeStatus == signInRequired);
            await f.Controller.OpenChatPickerAsync();
            Check("picker retains manual sign-in access", f.Controller.PickerSignInRequired);
            f.Picker.State = "loading";
            await f.Controller.MonitorAsync();
            f.Picker.State = f.Browser.State = "signedIn";
            await f.Controller.MonitorAsync();
            Check("picker detects manual sign-in without a refresh or service turn", f.Controller.PickerReady && f.Browser.Requests.Count == 0);
            await f.Controller.ConnectFromLauncherAsync(true, "");
            Check("manual setup introduces the new chat before one connection handshake", f.Store.Load().ConversationId == Chat &&
                f.Browser.Requests.Select(r => r.Kind).SequenceEqual(["introduction", "connection"]));
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Gameplay.User.Pause = true;
            var send = f.Controller.SendTextAsync("A local in-flight message");
            await Wait(() => f.Conversation.Pending?.MayHaveSent == true);
            f.Processes.Alive = false; await f.Controller.MonitorAsync();
            Check("exit during streaming preserves original receipt until completion", f.Conversation.Pending != null && f.Browser.Releases == 1 && f.Browser.Requests.Count == 1);
            f.Gameplay.User.Release.SetResult(true); await send; await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("late response settles before gameplay browser release", f.Conversation.Pending == null && f.Gameplay.User.Sends == 1 && f.Browser.Requests.Single().Kind == "connection" && f.Gameplay.Releases == 1);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Gameplay.User.Uncertain = true; await f.Controller.SendTextAsync("Uncertain local receipt");
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy);
            Check("failed ordinary request enables Connect and is not automatically resent on exit", f.Conversation.Pending != null && f.Browser.Requests.Count == 1 && f.Browser.Releases == 1 && f.Controller.CanConnect && !f.Controller.CanDisconnect);
            f.Browser.State = "signIn"; await f.Controller.ReconnectAsync();
            Check("signed-out reconnect retires pending receipts locally and unlocks chat selection", f.Controller.State == ConnectionState.SignInRequired && f.Controller.CanSignIn && f.Conversation.Pending == null && !f.Services.HasEndings && f.Controller.CanOpenChatPicker && f.Gameplay.UserCalls == 1 && f.Gameplay.User.Sends == 1 && f.Browser.Requests.Count == 1);
            f.Browser.State = "signedIn";
            f.Gameplay.User.Uncertain = false; await f.Controller.ReconnectAsync();
            Check("signed-in reconnect only checks readiness without an old response or ending", f.Controller.State == ConnectionState.Idle && f.Gameplay.UserCalls == 1 && f.Gameplay.User.Sends == 1 && f.Browser.Requests.Count == 2 && f.Browser.RecoveredIds.Count == 0);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Gameplay.User.FailPreparation = true;
            await f.Controller.SendImageAsync(Chat, "Unsent image", new ImageSelection([1, 2, 3], "fixture.png", "image/png", "fixture"));
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy);
            Check("known-unsent attachment remains explicitly discardable without idle chat", f.Controller.CanDiscardIdleImage && !f.Controller.CanSend && f.Gameplay.User.Sends == 0);
            await f.Controller.DiscardIdleImageAsync();
            Check("explicit discard clears owned draft and leaves the connection available to retry", f.Controller.State == ConnectionState.Disconnected && f.Controller.CanConnect && f.Gameplay.User.Discards == 1 && f.Conversation.Pending == null && f.Gameplay.User.Sends == 0);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.Unavailable = true; await f.Controller.StartAsync();
            Check("unavailable saved chat is reported without handshake", f.Controller.State == ConnectionState.Unavailable && f.Browser.Requests.Count == 0 && f.Browser.Releases == 1);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.MissingBeforeSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var startup = f.Controller.StartAsync();
            await Wait(() => f.Services.Pending != null);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanSend);
            await f.Controller.SendTextAsync("Only for the unavailable chat");
            f.Browser.MissingBeforeSend.SetResult(true);
            await Task.WhenAll(startup, attach);
            await f.Controller.OpenChatPickerAsync();
            Check("an unsent queued question allows selection after the saved chat disappears",
                f.Controller.ChatPickerOpen && f.Controller.CanSelectChat && f.Controller.HasQueuedMessage);
            await f.Controller.ConnectFromLauncherAsync(false, Other);
            Check("switching from a missing chat detaches the game and never transfers its queued send",
                f.Controller.Games?.Current == null && f.Store.Load().ConversationId == Other &&
                !f.Controller.CanSend && !f.Controller.HasQueuedMessage && f.Gameplay.UserCalls == 0);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SetSaveHistoryAsync(true); await f.Controller.SendTextAsync("Preserve completed history");
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("saved-history setting and archive survive browser release", f.Store.Load().SaveHistoryEnabled && await f.Conversation.SessionHistory.SavedHistorySizeAsync() > 0 && f.Conversation.History.Count == 0);
            f.Processes.Alive = true; f.Processes.Process = f.Processes.Process with { StartedUtc = 2 };
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Conversation.Buffer.LoadTextAsync(f.Conversation.History.Single(), CancellationToken.None);
            Check("next explicit attachment restores existing local history", f.Conversation.History.Count == 1 && f.Conversation.History[0].Text == "Preserve completed history");
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Controller.SetOverlay(false);
            using var overlay = new OverlayController(f.Controller, f.Processes, _ => { });
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var preview = overlay.ImageField<ScreenshotPreview>("preview");
            var chat = (ChatOverlay)typeof(OverlayController).GetField("chat", flags)!.GetValue(overlay)!;
            using var pixels = new Bitmap(8, 8); using var bytes = new MemoryStream(); pixels.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            var image = new ImageSelection(bytes.ToArray(), "local-draft.png", "image/png", "fixture");
            var draft = new ScreenshotDraft(image, Chat, new(IntPtr.Zero, f.Processes.Process), new ScreenshotSource(image));
            overlay.SetImageField("screenshot", draft); preview.SetDraft(draft);
            typeof(ChatOverlay).GetField("attachment", flags)!.SetValue(chat, image);
            f.Conversation.Draft = "Preserve my text";
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("game exit releases screenshot and pasted-image roots even with overlay off", overlay.ImageField<ScreenshotDraft?>("screenshot") == null && typeof(ChatOverlay).GetField("attachment", flags)!.GetValue(chat) == null);
            Check("resource cleanup preserves text draft and hides preview", f.Conversation.Draft == "Preserve my text" && !preview.IsVisible);
        }
        using (var f = new Fixture(directory)) {
            f.Store.Save(new() { NewChatPending = true });
            f.Browser.DelayedReceipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldConnection = f.Controller.StartAsync();
            await Wait(() => f.Browser.Requests.Count == 1);
            Check("unconfirmed creation cannot own an attachment or waiting turn", !await f.Controller.AttachAsync(f.Processes.Process) && !f.Controller.CanSend);
            var disconnecting = f.Controller.DisconnectAsync();
            f.Browser.DelayedReceipt.SetResult(true);
            await Task.WhenAll(oldConnection, disconnecting);
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.ConnectFromLauncherAsync(false, Other);
            Check("late new-chat receipt cannot bind a replacement target or dispatch its predecessor's queued turn",
                f.Controller.Games?.Current == null && f.Controller.HandshakeStatus == "Verified · Fixture" &&
                f.Controller.Settings.ConversationId == Other && f.Browser.Requests.Count == 2 &&
                f.Browser.Requests[^1].ConversationId == Other && f.Gameplay.UserCalls == 0 &&
                !f.Controller.HasQueuedMessage && !f.Controller.CanSend);
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SendTextAsync("Only for the selected chat");
            Check("the replacement connection accepts only its own explicit send",
                f.Gameplay.UserCalls == 1 && f.Gameplay.User.LastRequest?.ConversationId == Other);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            f.Gameplay.PageGate = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanQueueMessage);
            await f.Controller.SendTextAsync("Only while the window exists");
            await f.Controller.CheckLostWindowAsync(f.Processes.Process);
            await attach;
            Check("losing the attached window cancels the waiting turn even when its process is alive",
                f.Processes.Alive && f.Controller.Games?.Current == null && !f.Controller.HasQueuedMessage &&
                f.Gameplay.UserCalls == 0 && f.Gameplay.Releases == 1 && f.Browser.Requests.Count == 1);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            await f.Controller.ConnectAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.DisconnectAsync();
            await f.Controller.MonitorAsync();
            Check("Disconnect closes gameplay and keeps the selected chat without reopening it",
                f.Controller.State == ConnectionState.Disconnected && !f.Controller.CanAttach && f.Controller.Games?.Current == null &&
                f.Gameplay.Releases == 1 && f.Store.Load().ConversationId == Chat && f.Browser.Requests.Count == 1);
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.CloseChatPickerAsync();
            Check("cancelling chat selection keeps a disconnected chat offline", f.Controller.CanConnect && !f.Controller.CanDisconnect &&
                f.Controller.State == ConnectionState.Disconnected && f.Browser.Requests.Count == 1);
            await f.Controller.ConnectAsync();
            Check("Connect verifies the saved chat exactly once and restores Disconnect", f.Controller.CanDisconnect && f.Browser.Requests.Count == 2);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.DelayedReceipt = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var startup = f.Controller.StartAsync();
            await Wait(() => f.Browser.Requests.Count == 1);
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.CanSend);
            await f.Controller.SendTextAsync("Keep this queued message local");
            Check("pending handshake offers only Disconnect", !f.Controller.CanConnect && f.Controller.CanDisconnect);
            var stop = f.Controller.DisconnectAsync();
            f.Browser.DelayedReceipt.SetResult(true);
            await Task.WhenAll(startup, attach, stop);
            await f.Controller.MonitorAsync();
            Check("late handshake cannot reconnect or submit after Disconnect", f.Controller.CanConnect && !f.Controller.CanDisconnect &&
                !f.Controller.HasQueuedMessage && !f.Controller.CanAttach && f.Controller.State == ConnectionState.Disconnected &&
                f.Browser.Requests.Count == 1 && f.Gameplay.UserCalls == 0 && f.Services.Pending == null && f.Controller.Games?.Current == null);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Gameplay.OnRelease = () => release.Task;
            var stop = f.Controller.DisconnectAsync();
            await Wait(() => f.Gameplay.Releases == 1);
            Check("the launcher keeps chat selection locked while disconnect releases gameplay",
                !f.Controller.CanConfirmLauncherChoice && f.Store.Load().ConversationId == Chat);
            release.SetResult();
            await stop;
            Check("finishing Disconnect preserves the saved selection without a handshake",
                f.Controller.State == ConnectionState.Disconnected && f.Controller.Games?.Current == null &&
                f.Store.Load().ConversationId == Chat && f.Browser.Requests.Count == 1 && f.Controller.CanConnect);
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.ConnectFromLauncherAsync(false, Other);
            Check("confirming a chat from disconnected starts one connection", f.Controller.CanDisconnect &&
                f.Store.Load().ConversationId == Other && f.Browser.Requests.Count == 2);
            f.Gameplay.Unavailable = true;
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("gameplay navigation failure enables only a cold Connect", f.Controller.State == ConnectionState.Error &&
                f.Controller.CanConnect && !f.Controller.CanDisconnect && !f.Controller.CanSend && !f.Controller.CanAttach);
            await f.Controller.ConnectAsync();
            Check("manual Connect after a gameplay failure detaches and verifies the selected chat",
                f.Controller.Games?.Current == null && f.Controller.CanDisconnect && f.Browser.Requests.Count == 3);
        }
        foreach (bool save in new[] { true, false })
        {
            using var f = new Fixture(directory);
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SetSaveHistoryAsync(save);
            f.Gameplay.DelayedUser = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var sending = f.Controller.SendTextAsync("Only for the old conversation");
            await Wait(() => f.Conversation.History.SingleOrDefault()?.Response == "Owned fragment");
            var id = f.Conversation.Pending!.Id;
            Check("the launcher locks destination editing during a healthy stream",
                !f.Controller.CanEditDestination && f.Conversation.Pending?.Id == id && f.Controller.GameReady);
            f.Gameplay.Fail();
            await f.Controller.OpenChatPickerAsync();
            var switching = f.Controller.ConnectFromLauncherAsync(false, Other);
            Check("confirmation releases game input before the cancelled provider returns",
                f.Controller.Games?.Current == null && !f.Controller.CanAttach && !f.Controller.CanSend);
            f.Gameplay.DelayedUser.SetResult(true);
            await Task.WhenAll(switching, sending);
            Check("switch stops observation and does not dispatch or reattach",
                f.Controller.Games?.Current == null && !f.Controller.CanSend && f.Conversation.Pending == null &&
                f.Gameplay.UserCalls == 1 && f.Browser.Requests.Select(r => r.ConversationId).SequenceEqual([Chat, Other]));
            await f.Controller.AttachAsync(f.Processes.Process);
            var turn = f.Conversation.History.Single(t => t.Id == id);
            await f.Conversation.Buffer.LoadTextAsync(turn, CancellationToken.None);
            var saved = await f.Conversation.Archive.RestoreAsync(20, 0);
            Check("late progress and receipt cannot overwrite the interrupted fragment, save=" + save,
                turn.Response == "Owned fragment" && turn.Chat == Chat && turn.Submitted && !turn.GenerationComplete &&
                turn.Failure == OrdinaryTurnFailure.ObservationInterrupted && saved.Any(t => t.Id == id) == save);
        }
        foreach (var action in Enum.GetValues<DetachedReplyAction>())
            await CheckDetachedImageReplyAsync(directory, action, Check);
        await CheckStoppedImageReplyAsync(directory, detach: true, clear: false, Check);
        await CheckStoppedImageReplyAsync(directory, detach: true, clear: true, Check);
        await CheckStoppedImageReplyAsync(directory, detach: false, clear: true, Check);
        await CheckExitOrderingAsync(directory, Check);
        await CheckLauncherConfirmationAsync(directory, create: false, Check);
        await CheckLauncherConfirmationAsync(directory, create: true, Check);
        using (var f = new Fixture(directory)) {
            f.Browser.SavedTitle = "New chat";
            f.Store.Save(new() { ConversationId = Chat, ConversationTitle = "New chat", ConversationTitlePending = true });
            await f.Controller.StartAsync();
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.CloseChatPickerAsync();
            await f.Controller.MonitorAsync();
            f.Browser.SavedTitle = "Hoodwin Chat";
            await f.Controller.MonitorAsync();
            Check("cancelling the picker during title tracking preserves the connection and observes the assigned title",
                f.Controller.CanDisconnect && f.Controller.State == ConnectionState.Idle &&
                f.Store.Load().ConversationTitle == "Hoodwin Chat" && f.Browser.Requests.Count == 1);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            await f.Controller.OpenChatPickerAsync();
            await f.Controller.CloseChatPickerAsync();
            Check("ending metadata browsing releases its browser and keeps the connected session idle",
                f.Controller.State == ConnectionState.Idle && f.Picker.Releases == 1 && f.Browser.Releases == 1);
        }
        await CheckSilentAttachAsync(directory, Check);
        } catch (Exception ex) when (lastIoFailure != null) { throw new IOException(lastIoFailure, ex); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= ioTrace; }
    }
    static async Task CheckSilentAttachAsync(string directory, Action<string, bool> check)
    {
        // Production Attach rejects its own process. Give the hotkey handler a separate fixture window.
        using var target = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"), "attachment-window") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        try {
            var handle = new IntPtr(long.Parse((await target.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!));
            using var f = new Fixture(directory);
            f.Processes.Process = new(target.Id, 1, "fixture-game");
            using var overlay = new OverlayController(f.Controller, f.Processes, _ => { });
            using var launcher = new LauncherForm(f.Controller, () => { }, hotkeys: overlay.Shortcuts);
            await launcher.StartAsync();
            var view = LauncherChecks.Content(launcher);
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var hotkey = typeof(OverlayController).GetMethod("OnHotkey", fields)!;
            var chat = (ChatOverlay)typeof(OverlayController).GetField("chat", fields)!.GetValue(overlay)!;
            var toast = (StatusToast)typeof(OverlayController).GetField("toast", fields)!.GetValue(overlay)!;
            var expiry = typeof(OverlayController).GetField("toastUntil", fields)!;
            var messages = new List<string>();
            f.Controller.Changed += () => messages.Add(view.Status.Text);
            f.Browser.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Gameplay.PageGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            LauncherChecks.Invoke(view.Primary);
            await Wait(() => f.Controller.State == ConnectionState.CheckingExchange);
            check("the launcher reports handshake progress and offers Cancel while waiting for acknowledgement",
                ShowsConnectionPhases(messages) && view.Status.Text == "The connection check was received. Waiting for ChatGPT's completed response…" &&
                Equals(view.Primary.Content, "Cancel") && view.Primary.IsEnabled);
            Native.SetForegroundWindow(handle);
            hotkey.Invoke(overlay, [OverlayHotkeys.AttachId, handle]);
            await Wait(() => VisualText(toast).Contains("Hoodwin attached · fixture-game"));
            var attachedUntil = (DateTime)expiry.GetValue(overlay)!;
            hotkey.Invoke(overlay, [OverlayHotkeys.ChatId, handle]);
            var composer = MemorySelfTest.Visuals(chat).OfType<ComposerText>().Single();
            await Wait(() => chat.IsVisible && composer.IsKeyboardFocusWithin);
            var send = MemorySelfTest.Visuals(chat).OfType<System.Windows.Controls.Button>()
                .Single(b => b.Content is string caption && caption.StartsWith("Send "));
            check("Send is enabled on opening the chat while both readiness gates are closed", send.IsEnabled);
            composer.AppendText("Early question");
            check("Attach confirmation permits immediate focused chat input during the handshake",
                !composer.IsReadOnly && f.Conversation.Draft == "Early question" && f.Conversation.History.Count == 0 &&
                f.Gameplay.UserCalls == 0 && VisualText(chat).Any(s => s.Contains("Shift+Enter inserts a newline")));
            send.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            composer.AppendText("Independent draft");
            await chat.SendComposerAsync();
            check("composer queues one explicit Send and keeps the next draft editable",
                !send.IsEnabled && VisualText(chat).Contains("Message queued.") && f.Conversation.Waiting?.Turn.Text == "Early question" &&
                f.Conversation.Draft == "Independent draft" && f.Gameplay.UserCalls == 0);
            f.Browser.HandshakeGate.SetResult(true);
            await Wait(() => f.Controller.LauncherConnected && !f.Controller.ConnectingFromLauncher);
            check("silent connection acknowledgement still waits for the gameplay page",
                f.Gameplay.UserCalls == 0 && f.Controller.HasQueuedMessage && Equals(view.Primary.Content, "Disconnect"));
            f.Gameplay.User.UploadReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Gameplay.User.Pause = true;
            f.Gameplay.PageGate.SetResult(true);
            await Wait(() => f.Gameplay.UserCalls == 1);
            check("dispatch keeps the connected destination locked and Disconnect available",
                !view.Conversation.IsEnabled && Equals(view.Primary.Content, "Disconnect") && view.Primary.IsEnabled);
            f.Gameplay.User.UploadReady.SetResult(true);
            await Wait(() => f.Conversation.History.Single().Response.Length > 0);
            check("the launcher stays connected while its game receives a partial reply",
                view.Status.Text == "Connected to ChatGPT" && !f.Conversation.History.Single().Complete);
            f.Gameplay.User.Release.SetResult(true);
            await Wait(() => !f.Controller.Busy && !f.Controller.HasQueuedMessage);
            check("gameplay readiness sends only the submitted turn and produces no completion toast",
                f.Gameplay.UserCalls == 1 && f.Gameplay.User.Sends == 1 &&
                f.Conversation.History.Single().Text == "Early question" && f.Conversation.Draft == "Independent draft" &&
                (DateTime)expiry.GetValue(overlay)! == attachedUntil);
            f.Gameplay.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitor = f.Controller.MonitorAsync();
            f.Conversation.RefreshPresentation();
            check("background page monitoring preserves the connected launcher status and action",
                !monitor.IsCompleted && f.Controller.Busy && Equals(view.Primary.Content, "Disconnect") &&
                view.Status.Text == "Connected to ChatGPT");
            f.Gameplay.ReadGate.SetResult(true);
            await monitor;
            f.Processes.Alive = false;
            await f.Controller.MonitorAsync();
            check("game exit leaves the launcher connected and ready for the next attachment",
                view.Status.Text == "Connected to ChatGPT" && Equals(view.Primary.Content, "Disconnect") &&
                f.Controller.CanAttach && f.Controller.CanDisconnect);
        } finally {
            if (!target.HasExited) {
                target.CloseMainWindow();
                if (!target.WaitForExit(2000)) target.Kill();
            }
        }
    }

    static async Task CheckLauncherConfirmationAsync(string directory, bool create, Action<string, bool> check)
    {
        using var f = new Fixture(directory);
        using var launcherShortcuts = new OverlayHotkeys();
        using var launcher = new LauncherForm(f.Controller, () => { }, hotkeys: launcherShortcuts);
        await launcher.StartAsync();
        var view = LauncherChecks.Content(launcher);
        LauncherChecks.Toggle(view.Startup);
        if (create) LauncherChecks.Toggle(view.NewChat);
        else
        {
            view.Conversation.SelectedIndex = view.Conversation.Items.Count - 1;
            view.Manual.Text = "https://chatgpt.com/c/" + Other;
        }
        string destination = create ? "New chat" : "Manual URL";
        string expectedId = create ? Chat : Other;
        f.Browser.HandshakeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LauncherChecks.Invoke(view.Primary);
        await Wait(() => f.Browser.Requests.Any(request => request.Kind == "connection"));
        check(destination + " starts a handshake for the confirmed ID and releases the metadata browser",
            launcher.Visible && !view.Conversation.IsEnabled && Equals(view.Primary.Content, "Cancel") &&
            f.Controller.BackgroundHandshake && f.Store.Load().ConversationId == expectedId && f.Picker.Releases == 1);
        f.Browser.HandshakeGate.SetResult(true);
        await Wait(() => !f.Controller.ConnectingFromLauncher && !f.Controller.Busy);
        string[] expected = create ? ["introduction", "connection"] : ["connection"];
        check(destination + " completes exactly one handshake on FOX IT!",
            Equals(view.Primary.Content, "Disconnect") && f.Controller.HandshakeStatus == "Verified · Fixture" &&
            f.Browser.Requests.Select(r => r.Kind).SequenceEqual(expected));
        await f.Controller.PrepareExitAsync();
        using var restarted = new Fixture(directory);
        File.Copy(Path.Combine(f.Folder, "settings.json"), Path.Combine(restarted.Folder, "settings.json"), overwrite: true);
        using var restoredLauncherShortcuts = new OverlayHotkeys();
        using var restoredLauncher = new LauncherForm(restarted.Controller, () => { }, hotkeys: restoredLauncherShortcuts);
        await restoredLauncher.StartAsync();
        var restored = LauncherChecks.Content(restoredLauncher);
        var displayedId = restored.Manual.IsVisible ? HoodwinSettings.ParseConversation(restored.Manual.Text) :
            (restored.Conversation.SelectedItem as ChatChoice)?.Id;
        var saved = restarted.Store.Load();
        check($"{destination} restores and connects once on the next launch (displayed {displayedId}, action {restored.Primary.Content}, exchanges {restarted.Browser.Requests.Count})",
            saved.Scope == ChatGptProvider.SignedInAccount && saved.ConversationId == expectedId &&
            displayedId == expectedId && !restored.Conversation.IsEnabled && Equals(restored.Primary.Content, "Disconnect") &&
            restarted.Browser.Requests.Select(r => (r.Kind, r.ConversationId)).SequenceEqual([("connection", expectedId)]) &&
            restarted.Controller.CanAttach);
    }

    static async Task CheckMessagePrefixesAsync(string directory, Action<string, bool> check)
    {
        const string prefix = "[Hoodwin | game=Cyberpunk2077]";
        const string literal = "[Hoodwin | game=other]\n  Player text 🦊  ";
        using var f = new Fixture(directory);
        f.Processes.Process = f.Processes.Process with { Executable = "Cyberpunk2077" };
        await f.Controller.StartAsync();
        var handshake = f.Browser.Requests.Single();
        check("connection handshake explains the prefix inside its service envelope",
            handshake.SubmittedText.StartsWith("[Hoodwin service ", StringComparison.Ordinal) &&
            handshake.SubmittedText.Contains("[Hoodwin | game=<process name>]"));
        await f.Controller.AttachAsync(f.Processes.Process);
        using var settingsShortcuts = new OverlayHotkeys();
        using var settings = new PreferencesForm(f.Controller, settingsShortcuts);
        settings.Show();
        var preferences = LauncherChecks.PreferencesContent(settings);
        preferences.OverlayTab.IsSelected = true;
        var option = preferences.HidePrefix;
        check("prefix is hidden by default", option.IsChecked == true && f.Store.Load().HideGamePrefix);
        using var bitmap = new Bitmap(2, 2);
        using var bytes = new MemoryStream();
        bitmap.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        var image = new ImageSelection(bytes.ToArray(), "fixture.png", "image/png", "fixture");
        foreach (bool hide in new[] { true, false }) {
            if (option.IsChecked != hide) LauncherChecks.Toggle(option);
            check($"prefix preference {hide} persists", f.Store.Load().HideGamePrefix == hide);
            await f.Controller.SendTextAsync(literal);
            check($"text payload and literal history with hide={hide}",
                f.Gameplay.User.LastRequest?.SubmittedText == prefix + " " + literal &&
                f.Conversation.History.Last().DisplayText(hide) == (hide ? literal : prefix + " " + literal));
            foreach (var caption in new[] { "", literal }) {
                await f.Controller.SendImageAsync(Chat, caption, image);
                var expected = caption.Length == 0 ? prefix : prefix + " " + literal;
                var request = f.Gameplay.User.LastRequest!;
                check($"image payload and history with caption length {caption.Length}, hide={hide}",
                    request.SubmittedText == expected && ReferenceEquals(request.ImageBytes, image.Bytes) &&
                    f.Conversation.History.Last().DisplayText(hide) == (hide ? caption : expected));
                if (hide && caption.Length == 0) {
                    var window = new ChatOverlay(f.Controller) { ShowActivated = false, Left = -2000 };
                    try {
                        window.Show(); window.UpdateLayout();
                        var row = MemorySelfTest.Visuals(window).OfType<TurnView>().Last();
                        var question = row.Children.OfType<SelectableHistoryText>().Single();
                        check("uncaptioned image hides its empty text row", question.Visibility == System.Windows.Visibility.Collapsed);
                        LauncherChecks.Toggle(option);
                        check("showing the prefix updates that image in the open chat",
                            question.IsVisible && question.Text == prefix && f.Gameplay.User.Sends == 2);
                        LauncherChecks.Toggle(option);
                    } finally { window.Close(); }
                }
            }
        }
        using var restoredBuffer = await ArchivedTurnsFixture.LoadAsync(f.Conversation.Archive, 6);
        var restored = restoredBuffer.Turns;
        check("archived image without caption keeps its original text and exact prefix",
            restored.Count == 6 && restored[1].DisplayText(true) == "" && restored[1].DisplayText(false) == prefix &&
            restored[1].SentImage != null && restored[2].DisplayText(true) == literal);
        f.Conversation.WaitForHandshake(Chat, "fixture-attachment", literal, null, null, new(Game: "Cyberpunk2077"));
        f.Conversation.CancelWaitingAtGameExit();
        check("game exit returns only the literal player input to an empty draft", f.Conversation.Draft == literal);
    }

    static async Task CheckGameJournalRecoveryAsync(string directory, Action<string, bool> check)
    {
        foreach (var problem in new[] { "invalid JSON", "null row", "invalid process key", "locked file" })
        {
            using var f = new Fixture(directory);
            var file = Path.Combine(f.Folder, "game.json");
            var games = new GameSessions(f.Processes, file);
            games.Attach(f.Processes.Process);
            var valid = File.ReadAllText(file);
            var bad = problem switch {
                "invalid JSON" => "{",
                "null row" => """{"Sessions":[null]}""",
                "invalid process key" => valid.Replace(f.Processes.Process.Key, f.Processes.Process.Pid + ":invalid"),
                _ => valid
            };
            File.WriteAllText(file, bad);
            var original = File.ReadAllBytes(file);
            bool locked = problem == "locked file";
            using (var block = locked ? File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            {
                await f.Controller.StartAsync(browseOnly: locked);
                var status = f.Controller.Message;
                await f.Controller.MonitorAsync();
                await f.Controller.MonitorAsync();
                check($"game journal ({problem}) reports the same error through startup and consecutive monitor ticks",
                    f.Controller.State == ConnectionState.Error && f.Controller.Message == status && status.Contains("Invalid game-session file.") &&
                    !f.Controller.CanAttach && f.Controller.Games?.Current == null && f.Browser.Requests.Count == 0 && f.Gameplay.UserCalls == 0);
            }
            check($"game journal ({problem}) leaves the original bytes intact", File.ReadAllBytes(file).SequenceEqual(original));
            if (!locked) File.WriteAllText(file, valid);
            await f.Controller.MonitorAsync();
            await f.Controller.MonitorAsync();
            check($"game journal ({problem}) restores a disconnected, usable launcher without a provider exchange",
                f.Controller.State == ConnectionState.Disconnected && f.Controller.CanConnect && (!locked || f.Controller.PickerReady) &&
                f.Controller.Games?.Current == null && f.Browser.Requests.Count == 0 && f.Gameplay.UserCalls == 0);
            f.Controller.Games!.Attach(f.Processes.Process);
            check($"game journal ({problem}) retains the restored process lifetime", f.Controller.Games.Current?.Id == games.Current!.Id);
        }
    }

    static async Task CheckExitOrderingAsync(string directory, Action<string, bool> check)
    {
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            var previousRevision = f.Conversation.SessionHistory.ArchiveRevision;
            Task? latePoll = null;
            void LoseTargetDuringFinalSave()
            {
                if (!f.Conversation.SessionHistory.HistoryBusy) return;
                f.Conversation.Changed -= LoseTargetDuringFinalSave;
                f.Processes.Alive = false;
                latePoll = f.Controller.CheckLostWindowAsync();
            }
            f.Conversation.Changed += LoseTargetDuringFinalSave;
            await f.Controller.PrepareExitAsync();
            if (latePoll != null) await latePoll;
            check("an overlay target loss during the final save cannot start a second history close or queue a session ending",
                latePoll != null && f.Conversation.SessionHistory.ArchiveRevision == previousRevision + 1 &&
                f.ResourcesReleased == 0 && !f.Services.HasEndings && !f.Conversation.SessionHistory.HistoryBusy);
        }
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            await f.Controller.OpenChatPickerAsync();
            var releaseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Picker.OnRelease = () =>
            {
                releaseStarted.SetResult();
                return allowRelease.Task;
            };
            var closePicker = f.Controller.CloseChatPickerAsync();
            await Task.WhenAny(releaseStarted.Task, closePicker);
            if (!releaseStarted.Task.IsCompleted)
            {
                await closePicker;
                throw new InvalidOperationException("Closing the picker did not enter browser release.");
            }
            var previousRevision = f.Conversation.SessionHistory.ArchiveRevision;
            var exit = f.Controller.PrepareExitAsync();
            bool waited = !exit.IsCompleted && f.Conversation.SessionHistory.ArchiveRevision == previousRevision;
            allowRelease.SetResult();
            await Task.WhenAll(closePicker, exit);
            check("Exit waits for the idle browser release before saving history",
                waited && f.Conversation.SessionHistory.ArchiveRevision == previousRevision + 1);
        }
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            int releasesBeforeReset = f.Browser.Releases;
            int initializationsBeforeReset = f.Browser.Initializations;
            f.Conversation.Draft = "Draft before cold reset";
            const string nextDraft = "Draft edited during cold reset";
            Task? exit = null;
            bool waited = false;
            void ExitDuringHistoryReset()
            {
                if (!f.Conversation.SessionHistory.HistoryBusy) return;
                f.Conversation.Changed -= ExitDuringHistoryReset;
                f.Conversation.Draft = nextDraft;
                exit = f.Controller.PrepareExitAsync();
                waited = !exit.IsCompleted;
            }
            f.Conversation.Changed += ExitDuringHistoryReset;
            await f.Controller.ReconnectAsync();
            if (exit != null) await exit;
            check("Exit waits for cold history reset, preserves intervening draft edits and prevents browser recreation",
                waited && f.Conversation.Draft == nextDraft && f.ResourcesReleased == 1 &&
                f.Browser.Releases == releasesBeforeReset && f.Browser.Initializations == initializationsBeforeReset &&
                f.Browser.Requests.Count == 1);
        }
    }

    static bool ShowsConnectionPhases(List<string> messages)
    {
        string[] expected = ["Checking the ChatGPT session…", "Initializing the ChatGPT browser…", "Opening the selected ChatGPT page…",
            "Waiting for the ChatGPT session and message composer…", "Preparing the connection check…",
            "Preparing the connection check: waiting for ChatGPT's Send button…", "Sending the connection check…",
            "Confirming that ChatGPT received the connection check…", "The connection check was received. Waiting for ChatGPT's completed response…"];
        int next = 0;
        foreach (var message in messages) {
            if (message != expected[next]) continue;
            next++;
            if (next == expected.Length) return true;
        }
        return false;
    }
    static IEnumerable<string> VisualText(System.Windows.DependencyObject parent)
    {
        if (parent is System.Windows.Controls.TextBlock block) yield return block.Text;
        if (parent is SelectableHistoryText selectable) yield return selectable.Text;
        if (parent is RichResponseText rich) yield return rich.Text;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var value in VisualText(System.Windows.Media.VisualTreeHelper.GetChild(parent, i))) yield return value;
    }
    static async Task Wait(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready()) { if (Environment.TickCount64 > deadline) throw new TimeoutException("Lifecycle fixture did not settle."); await Task.Delay(10); }
    }
    sealed class Fixture : IDisposable
    {
        public readonly FakeBrowser Browser = new(), Gameplay = new(), Picker = new();
        public readonly Stage3SelfTest.FakeProcesses Processes = new();
        public readonly SettingsStore Store;
        public readonly ServiceCoordinator Services;
        public readonly UserConversation Conversation;
        public readonly SetupController Controller;
        public readonly string Folder;
        public int ResourcesReleased;
        public Fixture(string root, string? existingFolder = null)
        {
            var folder = Folder = existingFolder ?? Path.Combine(root, "lifecycle-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            Store = new(Path.Combine(folder, "settings.json")); if (!File.Exists(Path.Combine(folder, "settings.json"))) Store.Save(new() { ConversationId = Chat });
            Services = new(Browser, Path.Combine(folder, "service.json"));
            Conversation = new(Gameplay, TestProfile.Create(folder));
            var games = new GameSessions(Processes, Path.Combine(folder, "game.json"));
            Controller = ControllerFixture.Create(Browser, Store, services: Services, games: games, conversation: Conversation, gameplayBrowser: Gameplay, picker: () => Picker);
            Controller.SessionResourcesReleased += () => ResourcesReleased++;
        }
        public void Dispose() => Controller.Dispose();
    }
    internal sealed class FakeBrowser : ISetupBrowser, IServiceBrowser, IUserBrowser, IIdleBrowser, IRecoverableBrowser
    {
        public readonly Stage3SelfTest.FakeBrowser User = new();
        public readonly List<ServiceRequest> Requests = [];
        public readonly List<HandshakeDeadline> ConnectionDeadlines = [];
        public readonly List<string> RecoveredIds = [], Events = [];
        public int Initializations, Releases, UserCalls;
        public string State = "signedIn";
        public string SavedTitle = "Saved conversation";
        public bool Unavailable, FailHandshake;
        public string? RefuseCreation;
        public TaskCompletionSource<bool>? IntroductionGate;
        public TaskCompletionSource<bool>? HandshakeGate, PageGate, ReadGate, DelayedReceipt, MissingBeforeSend;
        public Func<Task>? OnRelease;
        string path = "/";
        public Task InitializeAsync(CancellationToken token) { Initializations++; return Task.CompletedTask; }
        public async Task NavigateAsync(string url, CancellationToken token) { if (PageGate != null) await PageGate.Task.WaitAsync(token); path = Unavailable ? "/" : new Uri(url).AbsolutePath; }
        public async Task<PageSnapshot> ReadAsync(CancellationToken token)
        {
            if (ReadGate != null) await ReadGate.Task.WaitAsync(token);
            return new(State, [new(Chat, SavedTitle), new(Other, "Another conversation")], path);
        }
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public void Dispose() { }
        public bool NeedsRecovery { get; private set; }
        public event Action? Failed;
        public void Fail() { NeedsRecovery = true; Failed?.Invoke(); }
        public Task RecreateAsync(CancellationToken token) => ReleaseAsync(token);
        public Task ReleaseAsync(CancellationToken token)
        {
            Releases++;
            NeedsRecovery = false;
            Events.Add("release");
            return OnRelease?.Invoke() ?? Task.CompletedTask;
        }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (request.Kind == "connection" && deadline != null) ConnectionDeadlines.Add(deadline);
            if (request.Kind == "introduction" && RefuseCreation != null) throw new IOException(RefuseCreation);
            if (MissingBeforeSend != null && request.ConversationId == Chat)
            {
                await MissingBeforeSend.Task.WaitAsync(token);
                throw new SavedChatUnavailableException();
            }
            if (!request.MayHaveSent) { Requests.Add(request); Events.Add(request.Kind); } else RecoveredIds.Add(request.Id);
            foreach (var phase in new[] { ServicePhase.Preparing, ServicePhase.WaitingForSend, ServicePhase.Sending,
                ServicePhase.ConfirmingSubmission, ServicePhase.WaitingForResponse })
                progress?.Invoke(new(request.Kind, phase));
            if (DelayedReceipt != null) await DelayedReceipt.Task; // Deliberately deliver even after cancellation.
            if (request.Kind == "introduction" && IntroductionGate != null)
            {
                checkpoint(request with { MayHaveSent = true });
                await IntroductionGate.Task.WaitAsync(token);
            }
            checkpoint(request with { MayHaveSent = true, MessageId = "message-" + request.Id, ConversationId = request.ConversationId ?? Chat });
            if (request.Kind == "connection" && HandshakeGate != null) await HandshakeGate.Task.WaitAsync(token);
            if (request.Kind == "connection" && FailHandshake) { FailHandshake = false; throw new IOException("Local handshake failure"); }
            return new(request.ConversationId ?? Chat, "message-" + request.Id, "Fixture");
        }
        public TaskCompletionSource<bool>? DelayedUser;
        public Action? LateUserUpdate;
        public async Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token)
        {
            UserCalls++;
            if (DelayedUser == null) return await User.SendUserAsync(request, checkpoint, progress, token);
            var receipt = request with { MayHaveSent = true, MessageId = "owned-user" };
            checkpoint(receipt);
            progress("Owned fragment");
            LateUserUpdate = () => { checkpoint(receipt); progress("Late reply"); };
            await DelayedUser.Task;
            // Simulate a queued provider callback after local cancellation.
            LateUserUpdate();
            return new(request.ConversationId!, receipt.MessageId!);
        }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => User.DiscardUserDraftAsync(request, token);
    }
}
