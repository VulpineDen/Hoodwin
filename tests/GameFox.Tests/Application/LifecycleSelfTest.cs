// Offline lifecycle fixtures: no real page, game, clipboard or user profile.
internal static class LifecycleSelfTest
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
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            f.Browser.PageGate = new(); f.Browser.GameGate = new(); f.Browser.User.UploadReady = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            Check("page loading is not early Ready", !f.Controller.GameReady && !f.Controller.CanSend);
            f.Browser.PageGate.SetResult(true);
            await Wait(() => f.Controller.BackgroundHandshake);
            Check("validated page is Ready while handshake owns browser", f.Controller.GameReady && f.Controller.CanSend && f.Controller.Busy && f.Controller.AgentName == "agent");
            f.Conversation.Draft = "First waiting question";
            await f.Controller.SendTextAsync(f.Conversation.Draft);
            var turn = f.Conversation.History.Single();
            Check("Send immediately clears text and creates one unsent waiting row", f.Conversation.Draft == "" && f.Controller.HasQueuedMessage && !turn.Submitted && f.Conversation.Pending == null && f.Controller.WaitingText(turn) == "Waiting for agent…" && f.Browser.User.Sends == 0);
            var chatWindow = new ChatOverlay(f.Controller) { Opacity = 0, ShowActivated = false };
            try {
            chatWindow.Show(); chatWindow.UpdateLayout(); await Task.Delay(60);
            Check("rendered queued response uses generic agent label before acknowledgement", VisualText(chatWindow).Contains("Waiting for agent…"));
            await f.Controller.SendTextAsync("Must not become a second queued message");
            f.Conversation.Draft = "Next independent draft";
            Check("queue is bounded to one message", !f.Controller.CanSend && f.Conversation.History.Count == 1);
            f.Browser.GameGate.SetResult(true);
            await Wait(() => f.Browser.User.LastRequest != null);
            Check("acknowledged name replaces agent before the first ordinary response", f.Controller.AgentName == "Fixture" && turn.AgentName == "Fixture" && f.Controller.WaitingText(turn) == "Waiting for Fixture…");
            chatWindow.UpdateLayout(); await Task.Delay(60);
            Check("rendered waiting label changes to acknowledged agent name", VisualText(chatWindow).Contains("Waiting for Fixture…") && !VisualText(chatWindow).Contains("Waiting for agent…"));
            f.Browser.User.UploadReady.SetResult(true); await attach;
            Check("handshake drains one message with the same row and keeps next draft", f.Browser.User.Sends == 1 && f.Browser.Requests.Count == 1 && f.Conversation.History.Single() == turn && turn.Complete && !f.Controller.HasQueuedMessage && f.Conversation.Draft == "Next independent draft");
            } finally { chatWindow.Close(); }
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.OpenChatPickerAsync(); await f.Controller.NewChatAsync(); await f.Controller.CloseChatPickerAsync();
            f.Browser.GameGate = new(); f.Browser.DelayGameAssignment = true; f.Browser.User.UploadReady = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.BackgroundHandshake);
            var scope = f.Controller.InteractionChat!;
            using var pixels = new Bitmap(8, 8); using var bytes = new MemoryStream(); pixels.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            var data = new DataObject(); data.SetData("PNG", false, new MemoryStream(bytes.ToArray()));
            var chatWindow = new ChatOverlay(f.Controller, () => data);
            try {
            const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var attachmentField = typeof(ChatOverlay).GetField("attachment", fields)!;
            f.Conversation.Draft = "Frozen comment";
            chatWindow.TryPasteImage(); await chatWindow.PasteOperation;
            var image = (ImageSelection)attachmentField.GetValue(chatWindow)!;
            await chatWindow.SendComposerAsync();
            var turn = f.Conversation.History.Single();
            Check("new-chat intent accepts an image before receiving a remote chat ID", f.Controller.Settings.NewChatPending && f.Controller.HasQueuedMessage && turn.Chat == f.Controller.HistoryChat && f.Browser.User.Sends == 0);
            f.Conversation.Draft = "Keep new text";
            chatWindow.TryPasteImage(); await chatWindow.PasteOperation;
            var nextImage = attachmentField.GetValue(chatWindow);
            Check("image send clears attachment immediately and permits another paste during handshake", nextImage != null && !ReferenceEquals(nextImage, image) && f.Controller.HasQueuedMessage && f.Browser.User.Sends == 0);
            f.Browser.GameGate.SetResult(true); await Wait(() => f.Browser.User.LastRequest != null);
            Check("new-chat ID assignment preserves the next pasted image", ReferenceEquals(nextImage, attachmentField.GetValue(chatWindow)));
            f.Browser.User.UploadReady.SetResult(true); await attach;
            Check("remote chat assignment preserves image scope and exact payload", f.Controller.InteractionChat == scope && f.Controller.Settings.ConversationId == Chat && turn.Chat == Chat && f.Browser.User.LastRequest?.ConversationId == Chat && f.Browser.User.LastRequest?.Text == "Frozen comment" && f.Browser.User.LastRequest?.ImageBytes?.SequenceEqual(image.Bytes) == true && f.Conversation.Draft == "Keep new text");
            } finally { chatWindow.Close(); }
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); f.Browser.GameGate = new(); f.Browser.FailGame = true;
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.BackgroundHandshake);
            await f.Controller.SendTextAsync("Keep through handshake failure");
            var turn = f.Conversation.History.Single(); f.Conversation.Draft = "New draft survives reconnect";
            f.Browser.GameGate.SetResult(true); await attach;
            Check("handshake failure leaves a visible unsent row without ordinary Send", f.Controller.HasQueuedMessage && f.Controller.State == ConnectionState.ServiceError && turn.SubmissionError?.StartsWith("Not sent.") == true && f.Browser.User.Sends == 0);
            await f.Controller.RefreshAsync();
            Check("explicit reconnect retires the failed handshake and queued send without reading or resending", f.Controller.State == ConnectionState.Idle && f.Controller.Games?.Current == null && !f.Controller.HasQueuedMessage && f.Services.Pending == null && f.Browser.Requests.Count == 1 && f.Browser.RecoveredIds.Count == 0 && f.Browser.User.Sends == 0 && !turn.Complete && f.Conversation.Draft == "New draft survives reconnect");
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("only a new explicit attachment restarts the handshake after failure", f.Controller.CanSend && f.Browser.Requests.Count == 2 && f.Browser.RecoveredIds.Count == 0 && f.Browser.User.Sends == 0 && f.Conversation.Draft == "New draft survives reconnect");
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); f.Browser.GameGate = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.BackgroundHandshake);
            f.Browser.User.FailPreparation = true;
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Retain queued image on upload failure", new([1], "retry.png", "image/png", "fixture"));
            f.Browser.GameGate.SetResult(true); await attach;
            Check("failed upload after handshake retains the unsent queued image until an explicit action", f.Controller.HasQueuedMessage && f.Conversation.Pending is { MayHaveSent: false, ImageName: not null } && f.Browser.User.Sends == 0);
            f.Browser.User.FailPreparation = false; await f.Controller.RefreshAsync();
            Check("reconnect archives an unsent screenshot locally without sending or inspecting its browser draft", f.Controller.State == ConnectionState.Idle && !f.Controller.HasQueuedMessage && f.Conversation.Pending == null && f.Conversation.History.Count == 0 && f.Browser.UserCalls == 1 && f.Browser.User.Sends == 0 && f.Browser.User.Discards == 0 && f.Controller.LastRecoveryRecord != null);
        }
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            f.Browser.GameGate = new();
            f.Browser.User.Uncertain = true;
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Controller.BackgroundHandshake);
            const string queuedText = "Excluded while the handshake owns the browser";
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, queuedText, new([1], "excluded.png", "image/png", "fixture"));
            var id = f.Conversation.Waiting!.Turn.Id;
            await f.Conversation.ClearSavedHistoryAsync();
            f.Browser.GameGate.SetResult(true);
            await attach;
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
            await f.Controller.StartAsync(); f.Browser.GameGate = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process); await Wait(() => f.Controller.BackgroundHandshake);
            await f.Controller.SendImageAsync(f.Controller.InteractionChat!, "Do not send after exit", new([1], "cancelled.png", "image/png", "fixture"));
            f.Conversation.Draft = "Do not overwrite";
            f.Processes.Alive = false; await f.Controller.MonitorAsync();
            Check("game exit cancels queued payload without replacing next draft", !f.Controller.HasQueuedMessage && f.Browser.User.Sends == 0 && f.Conversation.Draft == "Do not overwrite");
            f.Browser.GameGate.SetResult(true); await attach; await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("late handshake cannot submit cancelled message", f.Browser.User.Sends == 0 && f.Browser.Requests.Select(r => r.Kind).SequenceEqual(["game", "game_end"]) && f.Browser.Releases == 2);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            Check("startup verifies page without agent exchange then releases browser", f.Controller.State == ConnectionState.Idle && f.Browser.Initializations == 1 && f.Browser.Releases == 1 && f.Browser.Requests.Count == 0);
            Check("saved active title survives idle release", f.Controller.Settings.ConversationTitle == "Saved conversation" && f.Controller.Chats.Count == 0 && !f.Controller.CanSend);
            await f.Controller.OpenChatPickerAsync();
            Check("picker alone recreates browser and lists chats without a handshake", f.Browser.Initializations == 2 && f.Controller.Chats.Count == 2 && f.Browser.Requests.Count == 0);
            f.Browser.PageGate = new();
            var selecting = f.Controller.SelectAsync(Other);
            f.Controller.SetChatAutoScroll(false);
            f.Controller.SetHandshakeTimeoutSeconds(27);
            f.Browser.PageGate.SetResult(true);
            await selecting;
            var saved = f.Store.Load();
            Check("chat selection keeps preferences changed during navigation", saved.ConversationId == Other &&
                !saved.ChatAutoScrollEnabled && saved.HandshakeTimeoutSeconds == 27);
            await f.Controller.CloseChatPickerAsync();
            Check("picker saves active chat and releases browser", f.Store.Load().ConversationId == Other && f.Store.Load().ConversationTitle == "Another conversation" && f.Browser.Releases == 2);
            await f.Controller.OpenChatPickerAsync(); await f.Controller.CloseChatPickerAsync();
            Check("cancelled picker preserves selection without sending", f.Store.Load().ConversationId == Other && f.Browser.Releases == 3 && f.Browser.Requests.Count == 0);
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("cold F8 sends one combined game check", f.Controller.GameReady && f.Browser.Requests.Count == 1 && f.Browser.Requests[0].Kind == "game");
            Check("chat switching is unavailable in an attached session", !f.Controller.CanOpenChatPicker);
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("explicit repeated F8 updates context once", f.Browser.Requests.Count == 2 && f.Browser.Requests.All(r => r.Kind == "game"));
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("process exit reports the old session before releasing browser", f.Browser.Requests.Count == 3 && f.Browser.Requests[^1].Kind == "game_end" && f.Browser.Events.TakeLast(2).SequenceEqual(["game_end", "release"]) && !f.Services.HasEndings);
            await f.Controller.MonitorAsync(); await f.Controller.MonitorAsync();
            Check("repeated exit polling does not repeat report", f.Browser.Requests.Count == 3 && f.ResourcesReleased == 1);
            f.Processes.Alive = true; f.Processes.Process = f.Processes.Process with { StartedUtc = 2 };
            await f.Controller.AttachAsync(f.Processes.Process);
            Check("next game recreates and sends only its game check", f.Controller.GameReady && f.Browser.Requests.Count == 4 && f.Browser.Requests[^1].Kind == "game");
        }
        using (var f = new Fixture(directory)) {
            f.Browser.State = "signIn"; await f.Controller.StartAsync();
            Check("expired startup login retains direct manual sign-in without sending", f.Controller.State == ConnectionState.SignInRequired && f.Controller.CanSignIn && f.Browser.Requests.Count == 0 && f.Browser.Releases == 0);
            await f.Controller.OpenChatPickerAsync();
            Check("picker retains manual sign-in access", f.Controller.CanSignIn);
            f.Browser.State = "signedIn"; await f.Controller.OpenChatPickerAsync(); await f.Controller.NewChatAsync(); await f.Controller.CloseChatPickerAsync();
            Check("new chat choice is persisted without a service message", f.Store.Load().NewChatPending && f.Browser.Requests.Count == 0);
            f.Browser.GameGate = new();
            var attach = f.Controller.AttachAsync(f.Processes.Process);
            await Wait(() => f.Services.Pending?.Kind == "game");
            f.Processes.Alive = false; await f.Controller.MonitorAsync();
            Check("exit during game handshake keeps browser and queues ending", f.Services.HasEndings && f.Controller.Busy && f.Browser.Releases == 1);
            f.Browser.GameGate.SetResult(true); await attach; await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("new-chat receipt binds end notice to the created conversation", f.Browser.Requests.Count == 2 && f.Browser.Requests[^1].Kind == "game_end" && f.Browser.Requests[^1].ConversationId == Chat && !f.Store.Load().NewChatPending);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.User.Pause = true;
            var send = f.Controller.SendTextAsync("A local in-flight message");
            await Wait(() => f.Conversation.Pending?.MayHaveSent == true);
            f.Processes.Alive = false; await f.Controller.MonitorAsync();
            Check("exit during streaming preserves original receipt until completion", f.Conversation.Pending != null && f.Browser.Releases == 1 && f.Browser.Requests.Count == 1);
            f.Browser.User.Release.SetResult(true); await send; await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("late response is discarded by unchanged history policy before end report", f.Conversation.Pending == null && f.Conversation.History.Count == 0 && f.Browser.User.Sends == 1 && f.Browser.Requests[^1].Kind == "game_end");
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.FailEnd = true; f.Processes.Alive = false;
            await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy);
            var original = f.Services.Pending;
            Check("uncertain ending retains durable receipt and browser", f.Controller.State == ConnectionState.ServiceError && original is { Kind: "game_end", MayHaveSent: true } && f.Browser.Releases == 1);
            await f.Controller.RefreshAsync();
            if (f.Controller.State != ConnectionState.Idle) throw new IOException("End reconnect did not reach idle: " + f.Controller.State + "; " + f.Controller.Message + "; " + string.Join(",", f.Browser.Events) + "; " + lastIoFailure);
            Check("reconnect archives an uncertain ending without reading or repeating it", f.Controller.State == ConnectionState.Idle && f.Services.Pending == null && !f.Services.HasEndings && f.Browser.Requests.Count == 2 && f.Browser.RecoveredIds.Count == 0 && f.Controller.LastRecoveryRecord != null && File.ReadAllText(f.Controller.LastRecoveryRecord).Contains(original!.Id));
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.User.Uncertain = true; await f.Controller.SendTextAsync("Uncertain local receipt");
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy);
            Check("failed ordinary request is not automatically resent on exit", f.Conversation.Pending != null && f.Browser.Requests.Count == 1 && f.Browser.Releases == 1);
            f.Browser.State = "signIn"; await f.Controller.RefreshAsync();
            Check("signed-out reconnect retires pending receipts locally and unlocks chat selection", f.Controller.State == ConnectionState.SignInRequired && f.Controller.CanSignIn && f.Conversation.Pending == null && !f.Services.HasEndings && f.Controller.CanOpenChatPicker && f.Browser.UserCalls == 1 && f.Browser.User.Sends == 1 && f.Browser.Requests.Count == 1);
            f.Browser.State = "signedIn";
            f.Browser.User.Uncertain = false; await f.Controller.RefreshAsync();
            Check("signed-in reconnect only checks readiness without an old response or ending", f.Controller.State == ConnectionState.Idle && f.Browser.UserCalls == 1 && f.Browser.User.Sends == 1 && f.Browser.Requests.Count == 1 && f.Browser.RecoveredIds.Count == 0);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.User.FailPreparation = true;
            await f.Controller.SendImageAsync(Chat, "Unsent image", new ImageSelection([1, 2, 3], "fixture.png", "image/png", "fixture"));
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy);
            Check("known-unsent attachment remains explicitly discardable without idle chat", f.Controller.CanDiscardIdleImage && !f.Controller.CanSend && f.Browser.User.Sends == 0);
            await f.Controller.DiscardIdleImageAsync();
            Check("explicit discard clears owned draft and completes ending", f.Controller.State == ConnectionState.Idle && f.Browser.User.Discards == 1 && f.Conversation.Pending == null && f.Browser.User.Sends == 0);
        }
        using (var f = new Fixture(directory)) {
            f.Browser.Unavailable = true; await f.Controller.StartAsync();
            Check("unavailable saved chat is reported without handshake", f.Controller.State == ConnectionState.Unavailable && f.Browser.Requests.Count == 0 && f.Browser.Releases == 1);
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            await f.Controller.SetSaveHistoryAsync(true); await f.Controller.SendTextAsync("Preserve completed history");
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("saved-history setting and archive survive browser release", f.Store.Load().SaveHistoryEnabled && await f.Conversation.SavedHistorySizeAsync() > 0 && f.Conversation.History.Count == 0);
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
            var screenshotField = typeof(OverlayController).GetField("screenshot", flags)!;
            var preview = (ScreenshotPreview)typeof(OverlayController).GetField("preview", flags)!.GetValue(overlay)!;
            var chat = (ChatOverlay)typeof(OverlayController).GetField("chat", flags)!.GetValue(overlay)!;
            using var pixels = new Bitmap(8, 8); using var bytes = new MemoryStream(); pixels.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
            var image = new ImageSelection(bytes.ToArray(), "local-draft.png", "image/png", "fixture");
            var draft = new ScreenshotDraft(image, Chat, new(IntPtr.Zero, f.Processes.Process), new ScreenshotSource(image));
            screenshotField.SetValue(overlay, draft); preview.SetDraft(draft);
            typeof(ChatOverlay).GetField("attachment", flags)!.SetValue(chat, image);
            f.Conversation.Draft = "Preserve my text";
            f.Processes.Alive = false; await f.Controller.MonitorAsync(); await Wait(() => f.Controller.State == ConnectionState.Idle);
            Check("game exit releases screenshot and pasted-image roots even with overlay off", screenshotField.GetValue(overlay) == null && typeof(ChatOverlay).GetField("attachment", flags)!.GetValue(chat) == null);
            Check("resource cleanup preserves text draft and hides preview", f.Conversation.Draft == "Preserve my text" && !preview.IsVisible);
        }
        await CheckExitOrderingAsync(directory, Check);
        string durableFolder, receiptId;
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync(); await f.Controller.AttachAsync(f.Processes.Process);
            f.Browser.FailEnd = true; f.Processes.Alive = false;
            await f.Controller.MonitorAsync(); await Wait(() => !f.Controller.Busy && f.Services.Pending != null);
            durableFolder = f.Folder; receiptId = f.Services.Pending!.Id;
        }
        using (var restarted = new Fixture(directory, durableFolder)) {
            await restarted.Controller.StartAsync();
            Check("restart archives a durable ending without reading its old receipt or sending", restarted.Controller.State == ConnectionState.Idle && !restarted.Services.HasEndings && restarted.Services.Pending == null && restarted.Browser.Requests.Count == 0 && restarted.Browser.RecoveredIds.Count == 0 && restarted.Controller.LastRecoveryRecord != null && File.ReadAllText(restarted.Controller.LastRecoveryRecord).Contains(receiptId));
        }
        using (var f = new Fixture(directory)) {
            await f.Controller.StartAsync();
            using var settings = new SettingsPreview(f.Controller); settings.Show(); await Task.Delay(30);
            using var bitmap = new Bitmap(settings.Width, settings.Height);
            settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, settings.Size));
            bitmap.Save(Path.Combine(directory, "lifecycle-settings.png"));
            Check("idle settings show saved title without a persistent chat list", Descendants(settings).OfType<Label>().Any(l => l.Text == "Saved conversation") && !Descendants(settings).OfType<ListBox>().Any());
            using var picker = new PickerPreview(f.Controller); picker.Show(); await Wait(() => !f.Controller.Busy && f.Controller.State == ConnectionState.ChooseChat);
            using var pickerBitmap = new Bitmap(picker.Width, picker.Height);
            picker.DrawToBitmap(pickerBitmap, new Rectangle(Point.Empty, picker.Size));
            pickerBitmap.Save(Path.Combine(directory, "lifecycle-picker.png"));
            Check("separate picker displays available conversations", Descendants(picker).OfType<ListBox>().Single().Items.Count == 2);
            picker.Close(); await Wait(() => picker.IsDisposed);
            Check("closing picker window releases its browser and returns to idle", f.Controller.State == ConnectionState.Idle && f.Browser.Releases == 2);
        }
        } catch (Exception ex) when (lastIoFailure != null) { throw new IOException(lastIoFailure, ex); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= ioTrace; }
    }
    static async Task CheckExitOrderingAsync(string directory, Action<string, bool> check)
    {
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            await f.Controller.AttachAsync(f.Processes.Process);
            var previousRevision = f.Conversation.ArchiveRevision;
            Task? latePoll = null;
            void LoseTargetDuringFinalSave()
            {
                if (!f.Conversation.HistoryBusy) return;
                f.Conversation.Changed -= LoseTargetDuringFinalSave;
                f.Processes.Alive = false;
                latePoll = f.Controller.CheckLostWindowAsync();
            }
            f.Conversation.Changed += LoseTargetDuringFinalSave;
            await f.Controller.PrepareExitAsync();
            if (latePoll != null) await latePoll;
            check("an overlay target loss during the final save cannot start a second history close or queue a session ending",
                latePoll != null && f.Conversation.ArchiveRevision == previousRevision + 1 &&
                f.ResourcesReleased == 0 && !f.Services.HasEndings && !f.Conversation.HistoryBusy);
        }
        using (var f = new Fixture(directory))
        {
            await f.Controller.StartAsync();
            await f.Controller.OpenChatPickerAsync();
            var releaseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Browser.OnRelease = () =>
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
            var previousRevision = f.Conversation.ArchiveRevision;
            var exit = f.Controller.PrepareExitAsync();
            bool waited = !exit.IsCompleted && f.Conversation.ArchiveRevision == previousRevision;
            allowRelease.SetResult();
            await Task.WhenAll(closePicker, exit);
            check("Exit waits for the idle browser release before saving history",
                waited && f.Conversation.ArchiveRevision == previousRevision + 1);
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
                if (!f.Conversation.HistoryBusy) return;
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

    static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
    static IEnumerable<string> VisualText(System.Windows.DependencyObject parent)
    {
        if (parent is System.Windows.Controls.TextBlock block) yield return block.Text;
        if (parent is SelectableHistoryText selectable) yield return selectable.Text;
        if (parent is RichResponseText rich) yield return rich.Text;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var value in VisualText(System.Windows.Media.VisualTreeHelper.GetChild(parent, i))) yield return value;
    }
    sealed class SettingsPreview(SetupController controller) : MainSettingsForm(controller)
    {
        protected override bool ShowWithoutActivation => true;
        protected override void OnLoad(EventArgs e) { Opacity = 0; ShowInTaskbar = false; base.OnLoad(e); }
    }
    sealed class PickerPreview(SetupController controller) : ChatPickerForm(controller)
    {
        protected override bool ShowWithoutActivation => true;
        protected override void OnLoad(EventArgs e) { Opacity = 0; ShowInTaskbar = false; base.OnLoad(e); }
    }
    static async Task Wait(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready()) { if (Environment.TickCount64 > deadline) throw new TimeoutException("Lifecycle fixture did not settle."); await Task.Delay(10); }
    }
    sealed class Fixture : IDisposable
    {
        public readonly FakeBrowser Browser = new();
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
            Conversation = new(Browser, Path.Combine(folder, "user.json"));
            var games = new GameSessions(Processes, Path.Combine(folder, "game.json"));
            Controller = new(Browser, Store, services: Services, games: games, conversation: Conversation, manageLifecycle: true);
            Controller.SessionResourcesReleased += () => ResourcesReleased++;
        }
        public void Dispose() => Controller.Dispose();
    }
    sealed class FakeBrowser : ISetupBrowser, IServiceBrowser, IUserBrowser, IIdleBrowser
    {
        public readonly Stage3SelfTest.FakeBrowser User = new();
        public readonly List<ServiceRequest> Requests = [];
        public readonly List<string> RecoveredIds = [], Events = [];
        public int Initializations, Releases, UserCalls;
        public string State = "signedIn";
        public bool Unavailable, FailEnd, FailGame, DelayGameAssignment;
        public TaskCompletionSource<bool>? GameGate, PageGate;
        public Func<Task>? OnRelease;
        string path = "/";
        public Task InitializeAsync(CancellationToken token) { Initializations++; return Task.CompletedTask; }
        public async Task NavigateAsync(string url, CancellationToken token) { if (PageGate != null) await PageGate.Task.WaitAsync(token); path = Unavailable ? "/" : new Uri(url).AbsolutePath; }
        public Task<PageSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new PageSnapshot(State, [new(Chat, "Saved conversation"), new(Other, "Another conversation")], path));
        public void ShowSignIn() { }
        public void HideSignIn() { }
        public void Dispose() { }
        public Task ReleaseAsync(CancellationToken token)
        {
            Releases++;
            Events.Add("release");
            return OnRelease?.Invoke() ?? Task.CompletedTask;
        }
        public async Task<ServiceReceipt> ExchangeAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, CancellationToken token, Action<ServiceProgress>? progress = null, HandshakeDeadline? deadline = null)
        {
            if (!request.MayHaveSent) { Requests.Add(request); Events.Add(request.Kind); } else RecoveredIds.Add(request.Id);
            if (request.Kind == "game" && DelayGameAssignment && GameGate != null) await GameGate.Task.WaitAsync(token);
            checkpoint(request with { MayHaveSent = true, MessageId = "message-" + request.Id, ConversationId = request.ConversationId ?? Chat });
            if (request.Kind == "game" && GameGate != null) await GameGate.Task.WaitAsync(token);
            if (request.Kind == "game_end" && FailEnd) { FailEnd = false; throw new IOException("Local uncertain end receipt"); }
            if (request.Kind == "game" && FailGame) { FailGame = false; throw new IOException("Local handshake failure"); }
            return new(request.ConversationId ?? Chat, "message-" + request.Id, "Fixture");
        }
        public Task<ServiceReceipt> SendUserAsync(ServiceRequest request, Action<ServiceRequest> checkpoint, Action<ResponseContent> progress, CancellationToken token) { UserCalls++; return User.SendUserAsync(request, checkpoint, progress, token); }
        public Task DiscardUserDraftAsync(ServiceRequest request, CancellationToken token) => User.DiscardUserDraftAsync(request, token);
    }
}
