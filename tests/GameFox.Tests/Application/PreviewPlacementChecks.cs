using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using C = System.Windows.Controls;
using Color = System.Drawing.Color;
using W = System.Windows;

internal static class PreviewPlacementChecks
{
    const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        await RunPlacementAsync(directory, check);
        await CaptionDragChecks.RunAsync(directory, check);
    }

    static async Task RunPlacementAsync(string directory, Action<string, bool> check)
    {
        var fullHd = new Rectangle(0, 0, 1920, 1080);
        check("preview: full HD centers a 1358 by 764 pixel outer frame",
            ScreenshotPreview.Frame(fullHd) == new Rectangle(281, 158, 1358, 764));
        check("preview: a partially visible client uses its own center and size",
            ScreenshotPreview.Frame(new(-2300, 120, 1000, 600)) == new Rectangle(-2154, 208, 707, 424));
        check("preview: an empty client has no frame", ScreenshotPreview.Frame(Rectangle.Empty) == null);

        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "preview-placement-fixture") };
        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new() { ConversationId = chatId });
        using var conversation = new UserConversation(browser, Path.Combine(directory, "conversation.json"));
        using var controller = ControllerFixture.Create(browser, settings, conversation: conversation,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "games.json")));
        await controller.StartAsync();
        await controller.AttachAsync(processes.Process);
        controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20), region: new(7, (int)Keys.F23));

        var work = Screen.PrimaryScreen!.WorkingArea;
        using var game = new Form { Text = "GameFox preview placement fixture", StartPosition = FormStartPosition.Manual,
            Bounds = new(work.Left + 70, work.Top + 60, 890, 650) };
        using var peer = new Form { Text = "GameFox background placement peer", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Bounds = new(work.Left + 80, work.Top + 60, 128, 112) };
        using var wide = new Bitmap(400, 160);
        using var tall = new Bitmap(120, 300);
        Paint(wide, Color.SteelBlue);
        Paint(tall, Color.DarkOliveGreen);
        using var owner = new OverlayController(controller, processes, _ => { });
        T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, PrivateInstance)!.GetValue(owner)!;
        var target = typeof(OverlayController).GetField("target", PrivateInstance)!;
        var measure = typeof(OverlayController).GetMethod("PreviewFrame", PrivateInstance)!;
        var refresh = typeof(OverlayController).GetMethod("TrackVisibility", PrivateInstance)!;
        Rectangle? MeasurePreview() => (Rectangle?)measure.Invoke(owner, null);
        var preview = Field<ScreenshotPreview>("preview");
        var chat = Field<ChatOverlay>("chat");
        var shield = Field<GameInputShield>("inputShield");
        preview.ShowActivated = false;
        chat.ShowActivated = false;
        // All changes after the initial show are delivered by the production observer.
        Field<System.Windows.Forms.Timer>("timer").Stop();
        void PlacePanels() => refresh.Invoke(owner, null);
        bool ShieldPositioned() => shield.IsVisible && Native.WindowBounds(shield.Handle) == Native.ClientBounds(game.Handle);

        bool Positioned()
        {
            if (!preview.IsVisible || Native.WindowBounds(preview.Handle) is not { } actual || Native.ClientBounds(game.Handle) is not { } client)
                return false;
            return client.Contains(actual) && Math.Abs(actual.Width - client.Width * Math.Sqrt(0.5)) <= 1 &&
                Math.Abs(actual.Height - client.Height * Math.Sqrt(0.5)) <= 1 &&
                Math.Abs(actual.Left + actual.Right - client.Left - client.Right) <= 1 &&
                Math.Abs(actual.Top + actual.Bottom - client.Top - client.Bottom) <= 1;
        }

        await FixtureForeground.ShowAndActivateAsync(peer);
        await FixtureForeground.ShowAndActivateAsync(game);
        var attached = new AttachedWindow(game.Handle, processes.Process);
        target.SetValue(owner, attached);
        chat.Show();
        PlacePanels();
        var originalGame = game.Bounds;
        var previousChat = Native.WindowBounds(chat.Handle);
        var foreground = Native.GetForegroundWindow();
        game.SetBounds(originalGame.Left + 22, originalGame.Top + 18, originalGame.Width - 55, originalGame.Height - 36);
        bool ChatFollowed()
        {
            var client = Native.ClientBounds(game.Handle)!.Value;
            var expected = ChatPlacement.Frame(client, Native.GetDpiForWindow(game.Handle) / (double)Native.DipsPerInch, controller.Settings.ChatPosition);
            return chat.IsVisible && ShieldPositioned() && expected != previousChat && Native.WindowBounds(chat.Handle) == expected;
        }
        await WaitFor(ChatFollowed);
        check("chat and input shield follow a move and resize via WinEvents without polling or activation",
            ChatFollowed() && foreground == game.Handle && Native.GetForegroundWindow() == foreground);
        var beforeOffscreen = Native.WindowBounds(chat.Handle)!.Value;
        var beforeMove = game.Location;
        game.Left = work.Left - game.Width / 2;
        beforeOffscreen.Offset(game.Left - beforeMove.X, 0);
        await WaitFor(() => Native.WindowBounds(chat.Handle) == beforeOffscreen);
        check("chat keeps its game-relative position, width and height when moved partly off screen",
            Native.WindowBounds(chat.Handle) == beforeOffscreen);
        game.Location = beforeMove;
        await WaitFor(ChatFollowed);
        conversation.Draft = "Half-written fixture draft";
        var frame = Native.WindowBounds(chat.Handle)!.Value;
        peer.Location = new(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
        Native.SetForegroundWindow(peer.Handle);
        var obscured = new Point(peer.Left + 14, peer.Top + 14);
        var exposed = new Point(frame.Left + 55, frame.Top + 80);
        bool BehindPeer() => chat.IsVisible && Native.GetForegroundWindow() == peer.Handle &&
            !shield.IsVisible && WindowFromPoint(obscured) == peer.Handle && WindowFromPoint(exposed) == chat.Handle;
        await WaitFor(BehindPeer);
        check("background chat remains visible on exposed pixels and yields covered pixels and mouse input to the peer", BehindPeer());
        await FixtureForeground.ShowAndActivateAsync(game);
        await WaitFor(ShieldPositioned);
        FixtureForeground.AltTabFrom(game);
        await WaitFor(BehindPeer);
        check("one system Alt+Tab from the fixture game brings the prior peer over the open chat and releases the shield",
            BehindPeer() && conversation.Draft == "Half-written fixture draft");
        bool clicked = false;
        peer.MouseDown += (_, _) => clicked = true;
        FixtureForeground.Click(peer, obscured);
        await WaitFor(() => clicked);
        check("a real peer click leaves the draft and background chat open", clicked && BehindPeer() && conversation.Draft == "Half-written fixture draft");
        const int minimize = 6, showWithoutActivation = 4;
        ShowWindow(game.Handle, minimize);
        await WaitFor(() => !chat.IsVisible);
        check("minimizing the background game hides its chat and shield", Native.IsIconic(game.Handle) && !chat.IsVisible && !shield.IsVisible);
        ShowWindow(game.Handle, showWithoutActivation);
        await WaitFor(() => chat.IsVisible && !Native.IsIconic(game.Handle));
        check("restoring the game in the background restores the chat and draft without stealing focus", chat.IsVisible &&
            !shield.IsVisible && conversation.Draft == "Half-written fixture draft" && Native.GetForegroundWindow() == peer.Handle);
        Native.SetForegroundWindow(game.Handle);
        await WaitFor(ShieldPositioned);
        check("returning to the game restores its outside-click shield without taking keyboard focus", ShieldPositioned() && Native.GetForegroundWindow() == game.Handle);
        chat.Hide();
        shield.Hide();
        game.Bounds = originalGame;

        var capture = ScreenshotEncoding.Encode(wide, "fixture");
        preview.SetDraft(new ScreenshotDraft(capture, chatId, attached, new ScreenshotSource(capture)));
        preview.Present(true, "");
        preview.SetCorrection(false, false);
        preview.ShowAt(MeasurePreview()!.Value);
        PlacePanels();
        check("preview: capture is centered in the windowed client at first show", Positioned());
        CheckContent(preview, capture: true, ratio: 2.5, check);
        Save(preview, directory, "capture-windowed.png");

        game.Bounds = new(work.Left - 160, work.Top + 120, 480, 360);
        await WaitFor(() => Positioned() && ShieldPositioned());
        check("preview: capture and input shield follow a resize and a partially off-screen move without polling", Positioned() && ShieldPositioned());
        CheckContent(preview, capture: true, ratio: 2.5, check);
        Save(preview, directory, "capture-compact.png");
        preview.Hide();

        game.FormBorderStyle = FormBorderStyle.None;
        game.Bounds = new(work.Left + 110, work.Top + 75, 710, 540);
        var image = new ResponseImage("portrait", "ready", ScreenshotEncoding.Encode(tall, "fixture").Bytes);
        var turn = new ChatTurn("history", chatId, "A portrait from local history") { Complete = true, ResponseImages = [image] };
        conversation.Buffer.Add(turn);
        attached = new AttachedWindow(game.Handle, processes.Process);
        target.SetValue(owner, attached);
        preview.SetHistoryImage(image, conversation.Buffer.Images);
        bool ready = await preview.WaitForHistoryImageAsync();
        preview.ShowAt(MeasurePreview()!.Value);
        PlacePanels();
        check("preview: opening the history portrait centers the same frame in a borderless client", ready && preview.ViewingHistory && Positioned());
        CheckContent(preview, capture: false, ratio: 0.4, check);
        Save(preview, directory, "history-borderless.png");

        game.Bounds = new(work.Left + 190, work.Top + 125, 580, 420);
        await WaitFor(() => Positioned() && ShieldPositioned());
        check("preview: history image and input shield follow the latest client size and position without polling",
            preview.ViewingHistory && Positioned() && ShieldPositioned());
        game.WindowState = FormWindowState.Minimized;
        check("preview: a minimized target has no frame", MeasurePreview() == null);
    }

    static async Task WaitFor(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 100 && !ready(); attempt++) await Task.Delay(10);
    }

    static void CheckContent(ScreenshotPreview preview, bool capture, double ratio, Action<string, bool> check)
    {
        preview.UpdateLayout();
        var visuals = MemorySelfTest.Visuals(preview).OfType<W.FrameworkElement>().Where(control => control.IsVisible).ToArray();
        var view = new W.Rect(preview.RenderSize);
        var image = visuals.OfType<C.Image>().Single(control => control.Stretch == Stretch.Uniform && control.Source is BitmapSource { PixelWidth: 400 or 120 });
        var buttons = visuals.OfType<C.Button>().ToArray();
        var info = visuals.OfType<C.TextBlock>().Single(control => control.Text.Contains("MiB"));
        W.Rect Bounds(W.FrameworkElement control) => control.TransformToAncestor(preview).TransformBounds(new W.Rect(control.RenderSize));
        check($"preview: {(capture ? "capture" : "history")} fits its image, actions and metadata in {view.Width:F0} by {view.Height:F0} DIP",
            buttons.Length == (capture ? 2 : 1) && buttons.All(button => view.Contains(Bounds(button))) &&
            view.Contains(Bounds(info)) && view.Contains(Bounds(image)) &&
            Math.Abs(Bounds(image).Width / Bounds(image).Height - ratio) < 0.02);
    }

    static void Paint(Bitmap bitmap, Color color)
    {
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(color);
    }

    static void Save(ScreenshotPreview preview, string directory, string file)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(preview.ActualWidth), (int)Math.Ceiling(preview.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(preview);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(directory, file));
        encoder.Save(output);
    }
}
