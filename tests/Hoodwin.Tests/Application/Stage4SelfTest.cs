using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Stage4SelfTest
{
    const string Chat = "12345678-1234-1234-1234-123456789abc";
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, uint command);

    static bool Above(nint upper, nint lower)
    {
        const uint previousWindow = 3;
        var seen = new HashSet<nint>();
        for (nint window = GetWindow(lower, previousWindow); window != 0 && seen.Add(window); window = GetWindow(window, previousWindow))
            if (window == upper) return true;
        return false;
    }

    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("stage 4: " + name, pass);
        var state = new ResponseNotification();
        List<ChatTurn> turns = [];
        double now = 0;
        string? selected = Chat, target = "game-a";
        bool open = false, visible = true;
        ChatTurn? View() => state.Update(turns, selected, target, open, visible, 12, TimeSpan.FromSeconds(now));
        Check("service-only history never notifies", View() == null);
        var first = new ChatTurn("first", Chat, "Repeated question"); turns.Add(first);
        Check("closing chat during the wait keeps the response popup hidden", View() == null);
        first.AgentName = "Sol";
        first.ApplyResponse(new("", []) { Activity = new(AgentActivity.SearchingWeb, "search") }, []);
        Check("confirmed pre-content activity uses the turn name and keeps the popup hidden",
            first.ActivityText("Nova") == "Sol is searching the web…" && View() == null);
        first.ApplyResponse(new("", []) { Activity = ActivitySignal.End("older-tool") }, []);
        Check("an older tool completion preserves the current activity", first.Activity.Kind == AgentActivity.SearchingWeb);
        first.Submitted = true; first.SentImage = new("sent", "ready"); first.Response = " \r\n";
        Check("submission, outgoing media and whitespace do not reveal a response popup", View() == null);
        first.Response = "Я";
        Check("one visible character reveals the same waiting turn", View() == first);
        first.Response = "Line one\nLine two"; now = 600;
        Check("long pause in text does not start dismissal", View() == first);
        open = true;
        Check("opening chat hides notification without changing turn", View() == null && !first.Complete);
        first.Response += "\nMore text while chat is open"; open = false;
        Check("closing chat during generation restores the same evolving turn", View() == first && View()!.Response.Contains("More text"));
        first.GenerationComplete = true; first.ResponseImages = [new("loading", "loading")]; now = 900;
        Check("generation completion alone does not expire a loading image", View() == first);
        now = 600;
        visible = false; first.Complete = true;
        Check("completion while hidden does not display", View() == null);
        now = 611; visible = true;
        Check("return before deadline preserves remaining time", View() == first);
        now = 612;
        Check("deadline expires from confirmed completion including hidden time", View() == null);
        now = 620; visible = false; View(); visible = true;
        Check("off/on never resurrects expired response", View() == null);
        var second = new ChatTurn("second", Chat, "Repeated question"); turns.Add(second);
        Check("an identical new question starts hidden", View() == null);
        second.ResponseImages = [new("river", "loading")];
        Check("image-only response stays hidden while the image is being generated", View() == null);
        second.ResponseImages = [new("river", "ready")];
        Check("the first received image reveals its own turn without a text caption", View() == second);
        now = 900;
        Check("old deadline cannot hide next streaming response", View() == second);
        second.Complete = true; View(); open = true; View(); open = false;
        Check("viewing completed response in chat consumes notification", View() == null);
        var third = new ChatTurn("third", Chat, "Third"); turns.Add(third); View();
        third.ResponseImages = [new("map", "unavailable") { UnavailableReason = "View this image in the provider." }];
        Check("a final image availability notice can be displayed on its own", View() == third);
        open = true; third.Complete = true; View(); open = false;
        Check("completion in open chat is not replayed on close", View() == null);
        var fourth = new ChatTurn("fourth", Chat, "Fourth") { Response = "Partial answer" }; turns.Add(fourth); View(); target = "game-b";
        Check("target change drops unrelated notification without altering history", View() == null && turns.Count == 4);
        target = "game-a";
        Check("returning to prior target does not replay old turn", View() == null);
        selected = "other-chat"; View(); selected = Chat;
        Check("selected-chat round trip does not replay history", View() == null);
        target = null; View(); target = "game-a";
        Check("target exit and explicit reattachment do not resurrect old turn", View() == null);
        var empty = new ChatTurn("empty", Chat, "Question"); turns.Add(empty); View();
        empty.GenerationComplete = empty.Complete = true;
        Check("completion alone never creates a popup", View() == null);

        var browser = new Stage3SelfTest.FakeBrowser();
        var connection = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "fixture-game") };
        var store = new SettingsStore(Path.Combine(directory, "stage4-settings.json"));
        Check("new settings show response notifications for seven seconds", store.Load().ResponseNotificationSeconds == 7);
        Check("new settings place the popup at bottom right", store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomRight);
        Check("new settings animate response popups", store.Load().AnimateResponsePopup);
        // Existing settings without the new property must retain a valid default.
        File.WriteAllText(Path.Combine(directory, "stage4-settings.json"), "{\"ConversationId\":\"" + Chat + "\"}");
        Check("legacy settings default to twelve seconds", store.Load().ResponseNotificationSeconds == 12);
        Check("upgraded profiles animate response popups", store.Load().AnimateResponsePopup);
        Check("legacy settings place the popup at bottom right", store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomRight);
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "stage4-user")));
        using var controller = ControllerFixture.Create(connection, store, gameplayBrowser: browser,
            services: new ServiceCoordinator(connection, Path.Combine(directory, "stage4-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "stage4-game.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        controller.SetHotkeys(controller.Settings.AttachHotkey, controller.Settings.ChatHotkey, false, 25);
        Check("duration persists with overlay preferences", store.Load().ResponseNotificationSeconds == 25);
        foreach (int invalid in new[] { 0, 2, 121 }) {
            bool rejected = false;
            try { controller.SetHotkeys(controller.Settings.AttachHotkey, controller.Settings.ChatHotkey, false, invalid); }
            catch (InvalidDataException) { rejected = true; }
            Check("invalid duration rejected: " + invalid, rejected && store.Load().ResponseNotificationSeconds == 25);
        }

        var chat = new ChatOverlay(controller) { ShowActivated = false };
        var notification = new ResponseToast();
        var model = new ResponseNotification();
        ChatTurn? shown = null;
        void Observe() => shown = model.Update(conversation.History, Chat, "game", chat.IsVisible,
            controller.Settings.OverlayEnabled, 12, TimeSpan.FromSeconds(now));
        conversation.Changed += Observe; controller.Changed += Observe; Observe();
        try {
            browser.Pause = true; chat.Show();
            var sending = controller.SendTextAsync("Stream this response");
            // Submission may await asynchronous history IO before the fake browser
            // publishes its first increment. Observe that milestone, not call timing.
            for (int i = 0; i < 200 && !sending.IsCompleted &&
                !conversation.History.Any(t => t.Response == "First increment"); i++) await Task.Delay(10);
            conversation.Draft = "Keep my draft\nsecond line";
            chat.Hide(); Observe();
            Check("real ordinary progress reaches closed-chat presentation", shown == conversation.History.Single() && shown.Response == "First increment");
            chat.Show(); Observe();
            Check("opening chat retains active receipt and draft", shown == null && controller.Busy && conversation.Draft.Contains("second line"));
            var writingTurn = conversation.History.Single();
            notification.Present(writingTurn, true, "F9", 1920, 1080, "Other agent", conversation.Buffer);
            notification.Show(); notification.UpdateLayout(); chat.UpdateLayout();
            string writing = (writingTurn.AgentName ?? controller.AgentName) + " is writing…";
            bool ShowsWriting(System.Windows.DependencyObject window) => MemorySelfTest.Visuals(window)
                .OfType<System.Windows.Controls.TextBlock>().Any(label => label.Text == writing);
            Check("the visible chat and popup share the turn's writing label and keep its answer",
                ShowsWriting(chat) && ShowsWriting(notification) && writingTurn.Response == "First increment");
            notification.Hide();
            chat.Hide(); Observe();
            controller.SetOverlay(false);
            Check("Off hides presentation while same operation continues", shown == null && controller.Busy && browser.Sends == 1);
            controller.SetOverlay(true);
            Check("On resumes current partial response", shown == conversation.History.Single());
            browser.Release.TrySetResult(true); await sending;
            Check("completed response shares history without new send or handshake", shown?.Complete == true && browser.Sends == 1 && browser.Services == 0 && connection.Services == 1 && conversation.Draft.Contains("second line"));

            var foreground = Native.GetForegroundWindow();
            using var layoutBuffer = new HistoryBuffer(Path.Combine(directory, "popup-layout-buffer"));
            var firstMarkdown = new ChatTurn("first-markdown", Chat, "Question") { Response = "Я", ResponseMarkdown = true };
            layoutBuffer.Add(firstMarkdown);
            notification.Present(firstMarkdown, true, "F9", 1920, 1080, AgentIdentity.Fallback, layoutBuffer);
            notification.Show(); notification.UpdateLayout();
            Check("the first Markdown character is present on initial layout",
                MemorySelfTest.Visuals(notification).OfType<RichResponseText>().Single().Text == "Я");
            notification.Present(shown!, false, "Ctrl+Alt+F9", 1920, 1080, AgentIdentity.Fallback, conversation.Buffer);
            await Task.Delay(40); notification.UpdateLayout();
            var styles = Native.GetWindowLong(notification.Handle, -20);
            Check("response window preserves focus and native passthrough styles", Native.GetForegroundWindow() == foreground && (styles & 0x08000020) == 0x08000020 &&
                !notification.ShowActivated && !notification.IsHitTestVisible && !notification.Focusable && notification.Opacity == 1);
            Render(notification, Path.Combine(directory, "stage4-response-short.png"));
            double shortHeight = notification.Height;
            var longTurn = new ChatTurn("layout", Chat, "Long response") { Response = string.Join("\n", Enumerable.Range(1, 80).Select(i => $"Step {i}: Preserve the current response and continue playing. Unicode: Привет — 世界.")) };
            layoutBuffer.Add(longTurn);
            notification.Present(longTurn, true, "Ctrl+Alt+F9", 1920, 1080, AgentIdentity.Fallback, layoutBuffer);
            await Task.Delay(40); notification.UpdateLayout();
            Check("long text grows to bounded height and follows latest text", notification.Height > shortHeight && notification.Height <= 480 && notification.ShowingTail);
            Render(notification, Path.Combine(directory, "stage4-response-long.png"));
            notification.Present(longTurn, false, "Ctrl+Alt+F9", 640, 480, AgentIdentity.Fallback, layoutBuffer);
            await Task.Delay(40); notification.UpdateLayout();
            Check("small screen bounds contain long response", notification.Width <= 592 && notification.Height <= 264 && notification.ShowingTail);
            Render(notification, Path.Combine(directory, "stage4-response-small.png"));
            using var mediaBitmap = new Bitmap(320, 180);
            using (var graphics = Graphics.FromImage(mediaBitmap)) graphics.Clear(System.Drawing.Color.CornflowerBlue);
            using var mediaStream = new MemoryStream(); mediaBitmap.Save(mediaStream, System.Drawing.Imaging.ImageFormat.Png);
            shown!.Response = "Image and text response";
            shown.ResponseImages = [new("ready", "ready", mediaStream.ToArray()), new("failed", "unavailable")];
            conversation.Buffer.Images.Observe(shown);
            conversation.Draft += " "; // Notify the existing chat view.
            notification.Present(shown, false, "Ctrl+Alt+F9", 1920, 1080, AgentIdentity.Fallback, conversation.Buffer);
            var mediaSlot = MemorySelfTest.Visuals(notification).OfType<HistoryImageSlot>().First();
            for (int attempt = 0; attempt < 200 && !mediaSlot.ShowingImage; attempt++) {
                notification.UpdateLayout();
                await Task.Delay(10);
            }
            var lease = (HistoryImageCache.Lease?)typeof(HistoryImageSlot).GetField("lease", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(mediaSlot);
            Check("the visible popup holds a turn pin and the cached image lease",
                lease?.Bitmap != null && typeof(ResponseToast).GetField("historyPin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(notification) != null);
            Check("media presentation preserves decoded pixels and bounded notification", mediaSlot.ShowingImage && notification.Height <= 480);
            Render(notification, Path.Combine(directory, "incoming-notification.png"));
            var mediaRender = new RenderTargetBitmap((int)notification.ActualWidth, (int)notification.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            mediaRender.Render(notification); var mediaPixel = new byte[4];
            mediaRender.CopyPixels(new System.Windows.Int32Rect(220, 160, 1, 1), mediaPixel, 4, 0);
            Check("notification actually renders received image after long-answer scrolling", mediaPixel[0] == 237 && mediaPixel[1] == 149 && mediaPixel[2] == 100);
            chat.Show(); chat.UpdateLayout(); Render(chat, Path.Combine(directory, "incoming-chat.png")); chat.Hide();
            notification.Hide();
            Check("hiding the popup releases its image lease and turn pin", lease != null && lease.Bitmap == null &&
                typeof(ResponseToast).GetField("historyPin", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(notification) == null);

            browser.Pause = false; browser.Interrupt = true;
            await controller.SendTextAsync("Recover this"); now += 600; Observe();
            browser.LastProgress!(new("Late answer", []) { Activity = new(AgentActivity.SearchingWeb) });
            Check("interruption retains the last owned content and rejects late activity with its receipt still pending",
                shown is { Complete: false, Response: "First increment", Activity.Kind: AgentActivity.Waiting } &&
                conversation.Pending != null && controller.State == ConnectionState.ServiceError);
            var interrupted = shown; int sends = browser.Sends, calls = browser.UserCalls;
            browser.Interrupt = false; await controller.ReconnectAsync();
            Check("Reconnect retires the interrupted notification without reading or resending its response",
                shown == null && interrupted is { Complete: false } && conversation.Pending == null &&
                !controller.GameReady && controller.Games?.Current == null && controller.LastRecoveryRecord != null &&
                browser.UserCalls == calls && browser.Sends == sends && browser.Services == 0 && connection.Services == 2);
        } finally {
            conversation.Changed -= Observe; controller.Changed -= Observe; chat.Close(); notification.Close();
        }
        // Exercise the actual owner using only fixture windows from this test process.
        await PopupMotionChecks.RunAsync(directory, Check);
        await controller.AttachAsync(processes.Process);
        // Seed attachment after capture: production capture intentionally rejects our own HWND.
        controller.SetHotkeys(new(7, (int)Keys.F21), new(7, (int)Keys.F22), false);
        using var game = new Form { Text = "Hoodwin local target fixture", FormBorderStyle = FormBorderStyle.None, Size = new Size(800, 600) };
        using var other = new Form { Text = "Hoodwin local Alt+Tab fixture", Size = new Size(300, 200) };
        using var owner = new OverlayController(controller, processes, _ => { });
        T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)!;
        void Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(owner, args);
        var ownerChat = Field<ChatOverlay>("chat"); var ownerResponse = Field<ResponseToast>("response"); var ownerStatus = Field<StatusToast>("toast");
        await FixtureForeground.ShowAndActivateAsync(game);
        typeof(OverlayController).GetField("target", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(owner, new AttachedWindow(game.Handle, processes.Process));
        Call("TrackVisibility");
        browser.Pause = true; browser.Release = new(); browser.FirstReplyReady = new();
        var active = controller.SendTextAsync("Owner integration response");
        for (int i = 0; i < 200 && conversation.History.LastOrDefault() is not { Text: "Owner integration response", Submitted: true }; i++) await Task.Delay(10);
        Call("TrackTarget");
        Check("confirmed thinking reaches the ordinary turn while its popup stays hidden until first content",
            conversation.History.Last() is { Submitted: true, Response: "", Activity.Kind: AgentActivity.Thinking } &&
            controller.Busy && !ownerResponse.IsVisible);
        browser.FirstReplyReady.SetResult(true);
        for (int i = 0; i < 200 && !ownerResponse.IsVisible; i++) await Task.Delay(10);
        Check($"owner displays stream on foreground target without taking focus (game foreground={Native.GetForegroundWindow() == game.Handle}, " +
            $"response visible={ownerResponse.IsVisible})", ownerResponse.IsVisible && Native.GetForegroundWindow() == game.Handle);
        Call("Notify", Hoodwin.Tests.TestProgram.OverlayNotice("Synthetic in-game notice"), 2);
        var client = Native.ClientBounds(game.Handle)!.Value;
        Check("owner places both notices inside the full attached client before reveal",
            ownerStatus.IsVisible && Native.WindowBounds(ownerStatus.Handle) is { } statusFrame && client.Contains(statusFrame) &&
            Native.WindowBounds(ownerResponse.Handle) is { } responseFrame && client.Contains(responseFrame));
        var preferences = new Hoodwin.Desktop.PreferencesView(controller, () => { }, owner.Shortcuts);
        try {
            preferences.OverlayTab.IsSelected = true;
            var group = (System.Windows.Controls.StackPanel)preferences.AutoScroll.Parent;
            Check("popup animation follows Auto-scroll in Chat and capture",
                group.Children.OfType<System.Windows.Controls.CheckBox>().Take(2)
                    .SequenceEqual([preferences.AutoScroll, preferences.AnimatePopup]) && preferences.AnimatePopup.IsChecked == true);
            preferences.AnimatePopup.IsChecked = false;
            Check("Preferences disables and saves animation on the live response", !ownerResponse.Animate &&
                ownerResponse.IsVisible && !store.Load().AnimateResponsePopup && conversation.Pending != null);
            preferences.AnimatePopup.IsChecked = true;
            Check("Preferences re-enables popup animation in the same game", ownerResponse.Animate && store.Load().AnimateResponsePopup);
            var selector = preferences.PopupPosition;
            var choices = selector.Items.Cast<System.Windows.Controls.ComboBoxItem>().ToArray();
            Check("Preferences starts with Bottom right and offers three positions",
                selector.SelectedItem is System.Windows.Controls.ComboBoxItem { Tag: ResponsePopupPosition.BottomRight } &&
                choices.Select(choice => choice.Content)
                    .SequenceEqual(["Bottom left", "Bottom center", "Bottom right"]));
            var usable = PassiveOverlayPlacement.Inset(client, Native.GetDpiForWindow(ownerResponse.Handle) / 96d);
            var targetBefore = Field<AttachedWindow>("target");
            var gameBefore = controller.Games!.Current;
            var pendingBefore = conversation.Pending;
            var windowBefore = ownerResponse.Handle;
            int callsBefore = connection.Services;
            int sendsBefore = browser.Sends;
            selector.SelectedItem = choices.Single(choice => choice.Tag is ResponsePopupPosition.BottomLeft);
            Check("Preferences moves an active response to the left without reconnecting or reattaching",
                Native.WindowBounds(windowBefore) is { } left && left.Left == usable.Left && left.Bottom == usable.Bottom &&
                ownerResponse.IsVisible && ownerResponse.Handle == windowBefore && Native.GetForegroundWindow() == game.Handle &&
                store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomLeft && pendingBefore != null &&
                conversation.Pending == pendingBefore && controller.Busy && controller.Games.Current == gameBefore &&
                Field<AttachedWindow>("target") == targetBefore && connection.Services == callsBefore && browser.Services == 0 && browser.Sends == sendsBefore);
            selector.SelectedItem = choices.Single(choice => choice.Tag is ResponsePopupPosition.BottomCenter);
            Check("Preferences centers the same response and saves the choice for restart",
                Native.WindowBounds(windowBefore) is { } middle && Math.Abs(middle.Left + middle.Right - usable.Left - usable.Right) <= 1 &&
                middle.Bottom == usable.Bottom && ownerResponse.IsVisible && conversation.Pending == pendingBefore &&
                store.Load().ResponsePopupPosition == ResponsePopupPosition.BottomCenter);
        } finally { preferences.Release(); }
        var fallbackTimer = Field<System.Windows.Forms.Timer>("timer");
        var priorBounds = Native.WindowBounds(ownerResponse.Handle);
        fallbackTimer.Stop();
        try {
            game.SetBounds(game.Left + 22, game.Top + 17, game.Width - 87, game.Height - 63);
            bool Followed()
            {
                var newClient = Native.ClientBounds(game.Handle)!.Value;
                return ownerResponse.IsVisible && ownerStatus.IsVisible &&
                    Native.WindowBounds(ownerResponse.Handle) is { } reply && reply != priorBounds && newClient.Contains(reply) &&
                    Native.WindowBounds(ownerStatus.Handle) is { } notice && newClient.Contains(notice);
            }
            for (int attempt = 0; attempt < 30 && !Followed(); attempt++) await Task.Delay(10);
            Check("owner follows a move and resize with fallback polling disabled", Followed());
        } finally { fallbackTimer.Start(); }
        Call("OnHotkey", 2, game.Handle);
        Check("chat hotkey immediately transfers presentation without stopping receipt", ownerChat.IsVisible && !ownerResponse.IsVisible && controller.Busy);
        conversation.Draft = "Preserve this draft across Alt+Tab";
        var inputShield = Field<GameInputShield>("inputShield");
        void OutsideClick() => inputShield.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Right)
            { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseUpEvent });
        OutsideClick();
        Check("chat outside click preserves draft and ongoing response", !ownerChat.IsVisible && !inputShield.IsVisible && ownerResponse.IsVisible && controller.Busy && conversation.Draft.Contains("across Alt+Tab") && Native.GetForegroundWindow() == game.Handle);
        Call("OnHotkey", 2, game.Handle);
        other.Show(); Native.SetForegroundWindow(other.Handle); Call("TrackVisibility");
        Check("the open chat follows its game into the background while its response continues", ownerChat.IsVisible && !inputShield.IsVisible && !ownerResponse.IsVisible && controller.Busy && Native.GetForegroundWindow() == other.Handle);
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("return restores chat draft without taking game focus", ownerChat.IsVisible && !ownerResponse.IsVisible && Native.GetForegroundWindow() == game.Handle && conversation.Draft.Contains("across Alt+Tab") && controller.Busy);
        ownerChat.FocusComposer();
        // A restored feed prepares the layered window before granting requested focus.
        for (int i = 0; i < 100 && !ownerChat.IsKeyboardFocusWithin; i++) await Task.Delay(20);
        Check("restored chat can receive input on explicit activation", Native.GetForegroundWindow() == ownerChat.Handle && ownerChat.IsKeyboardFocusWithin);
        owner.CloseChat();
        Check("closing chat returns focus and resumes mini window", !ownerChat.IsVisible && ownerResponse.IsVisible && Native.GetForegroundWindow() == game.Handle);
        other.Show(); Native.SetForegroundWindow(other.Handle); Call("TrackVisibility");
        Call("Notify", Hoodwin.Tests.TestProgram.OverlayNotice("Synthetic background notice"), 2);
        Check("the background game keeps live response and newly shown status below the other window", !ownerChat.IsVisible &&
            ownerResponse.IsVisible && ownerStatus.IsVisible && controller.Busy && Native.GetForegroundWindow() == other.Handle &&
            Above(other.Handle, ownerResponse.Handle) && Above(ownerResponse.Handle, game.Handle) &&
            Above(other.Handle, ownerStatus.Handle) && Above(ownerStatus.Handle, game.Handle));
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("return to target restores response without opening chat", ownerResponse.IsVisible && !ownerChat.IsVisible);
        controller.SetOverlay(false);
        Check("owner Off hides all windows and retains pending receipt", !ownerResponse.IsVisible && !ownerChat.IsVisible && !ownerStatus.IsVisible && conversation.Pending != null);
        controller.SetOverlay(true);
        Check("owner On restores current response", ownerResponse.IsVisible && controller.Busy);
        // Keep foreground ownership inside this fixture while minimizing the target.
        Native.SetForegroundWindow(other.Handle);
        game.WindowState = FormWindowState.Minimized; Call("TrackVisibility");
        Check("minimized target hides notification", !ownerResponse.IsVisible);
        game.WindowState = FormWindowState.Normal; await Task.Delay(250); Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        Check("restoring the target resumes its live response", !Native.IsIconic(game.Handle) && Native.HasClientArea(game.Handle) && ownerResponse.IsVisible && controller.Busy);
        Native.SetWindowPos(game.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0416); Call("TrackVisibility");
        Check("zero-size target cannot show overlays", !Native.HasClientArea(game.Handle) && !ownerResponse.IsVisible && !ownerStatus.IsVisible);
        game.ClientSize = new Size(800, 600); Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        int ownerSends = browser.Sends, ownerServices = connection.Services;
        browser.Release.TrySetResult(true); await active;
        Check("owner transitions preserve one send and service count", browser.Sends == ownerSends && connection.Services == ownerServices && browser.Services == 0 && conversation.History.Last().Complete);
        var completed = conversation.History.Where(t => t.Complete).Select(t => t.Id).ToArray();
        game.Close(); Call("TrackTarget");
        while (conversation.SessionHistory.HistoryBusy) await Task.Delay(10);
        Check("target destruction hides overlays and keeps completed unsaved turns in the process feed",
            !ownerResponse.IsVisible && !ownerChat.IsVisible && !ownerStatus.IsVisible && controller.Games?.Current == null &&
            completed.Length > 0 && conversation.History.Select(t => t.Id).SequenceEqual(completed) && await conversation.SessionHistory.SavedHistorySizeAsync() == 0);
    }
    static void Render(System.Windows.Window window, string path)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
