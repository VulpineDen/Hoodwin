using System.Windows.Media;
using System.Windows.Media.Imaging;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using P = System.Windows.Controls.Primitives;
using W = System.Windows;
using Color = System.Windows.Media.Color;

internal static class OverlayPaletteChecks
{
    static readonly Color Orange = Color.FromRgb(0xFF, 0x9D, 0x43);
    static readonly Color Graphite = Color.FromRgb(0x38, 0x3C, 0x45);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses();
        var settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new() { ConversationId = chatId });
        var feed = new UserConversation(browser, TestProfile.Create(directory));
        using var controller = ControllerFixture.Create(browser, settings, conversation: feed,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "game.json")));
        await controller.StartAsync();
        await controller.AttachAsync(processes.Process);
        for (int i = 0; i < 8; i++) {
            feed.Buffer.Add(new ChatTurn("earlier-" + i, chatId, "Is this the right trail?") {
                Response = "Follow the trail to the river.", Complete = true, AgentName = "Astra"
            });
        }
        var turn = new ChatTurn("palette", chatId, "Where should I go next?") {
            Response = "Follow the path along the river.", Complete = true, AgentName = "Astra"
        };
        feed.Buffer.Add(turn);
        feed.Draft = "I can see the bridge.";
        var chat = new ChatOverlay(controller);
        var preview = new ScreenshotPreview();
        var popup = new ResponseToast();
        var status = new StatusToast();
        try {
            using var picture = new Bitmap(320, 180);
            using (var graphics = Graphics.FromImage(picture)) {
                graphics.Clear(System.Drawing.Color.SteelBlue);
                graphics.FillEllipse(System.Drawing.Brushes.Cornsilk, 48, 36, 64, 64);
            }
            using var thumbnail = new Bitmap(picture, new System.Drawing.Size(96, 54));
            var imageBytes = ScreenshotEncoding.Encode(thumbnail, "fixture").Bytes;
            var historyImage = new ResponseImage("map", "ready", imageBytes);
            feed.Buffer.Add(new ChatTurn("palette-images", chatId, "") {
                ImageName = "bridge.png", SentImage = new("sent", "ready", imageBytes),
                ResponseImages = [historyImage], Complete = true, AgentName = "Astra"
            });
            var capture = ScreenshotEncoding.Encode(picture, "fixture");
            preview.SetDraft(new ScreenshotDraft(capture, chatId, new AttachedWindow(IntPtr.Zero, processes.Process),
                new ScreenshotSource(capture), correction: true));
            preview.Present(true, "");
            preview.SetCorrection(true, false);
            popup.Present(turn, false, "Ctrl+Alt+F9", 1920, 1080, turn.AgentName ?? AgentIdentity.Fallback, feed.Buffer);
            status.SetText("Hoodwin attached · fixture-game");
            foreach (var (name, window, show) in new (string, W.Window, Action)[] {
                ("chat", chat, chat.Show), ("preview", preview, preview.Show),
                ("response", popup, popup.Show), ("status", status, status.Show)
            }) {
                window.ShowActivated = false;
                window.Left = SystemInformation.VirtualScreen.Left - window.Width;
                show();
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (window == chat) {
                    bool ImagesReady() => MemorySelfTest.Visuals(chat).OfType<HistoryImageSlot>().Count(slot => slot.ShowingImage) == 2;
                    for (int attempt = 0; attempt < 100 && !ImagesReady(); attempt++) await Task.Delay(20);
                    check("chat: sent and received gallery images are visible", ImagesReady());
                    MemorySelfTest.Visuals(chat).OfType<ComposerText>().Single().Select(2, 3);
                    chat.UpdateLayout();
                }
                var rendered = Render(name, window, directory, check);
                if (window == chat) {
                    CheckMessageColors(chat, rendered, translucent: true, check);
                    CheckHistoryScrollBar(chat, rendered, controller, check);
                    controller.SetTranslucentMessageBackgrounds(false);
                    await chat.Dispatcher.InvokeAsync(chat.UpdateLayout, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    CheckMessageColors(chat, Render("chat-opaque-messages", chat, directory, check), translucent: false, check);
                    controller.SetTranslucentMessageBackgrounds(true);
                    await chat.Dispatcher.InvokeAsync(chat.UpdateLayout, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    CheckMessageColors(chat, Render("chat-restored-translucency", chat, directory, check), translucent: true, check);
                    await CheckScrolledMessageAsync(chat, controller, check);
                }
                if (window == chat || window == preview) {
                    var buttons = MemorySelfTest.Visuals(window).OfType<C.Button>().Where(b => b.IsVisible && b.IsEnabled).ToArray();
                    check($"{name}: both normal actions are available", buttons.Length >= 2);
                    var dismiss = buttons.Single(button => button.Content?.ToString()?.StartsWith(window == chat ? "Close" : "Cancel") == true);
                    CheckDismissButton(name, dismiss, check);
                    var fox = CheckHeader(window, window == chat ? "Hoodwin" : "Screenshot preview", check);
                    if (window == chat) {
                        var drag = MemorySelfTest.Visuals(chat).OfType<P.Thumb>().Single(thumb => thumb.Name == "ChatDragHeader");
                        W.DependencyObject? Hit(W.FrameworkElement element) => chat.InputHitTest(
                            element.TranslatePoint(new W.Point(element.ActualWidth / 2, element.ActualHeight / 2), chat)) as W.DependencyObject;
                        var foxHit = Hit(fox);
                        var closeHit = Hit(dismiss);
                        check("chat: the fox is inside the drag target and Close is a separate hit target",
                            foxHit != null && drag.IsAncestorOf(foxHit) && closeHit != null && dismiss.IsAncestorOf(closeHit));
                    }
                    foreach (var button in buttons.Where(button => button != dismiss)) {
                        check($"{name}: {button.Content} has the FOX IT! gradient, orange edge and white label", HasFoxItFill(button.Background) &&
                            ColorOf(button.BorderBrush) == Orange && ColorOf(button.Foreground) == Colors.White);
                    }
                }
            }
            CheckOptionsAndAvailability(chat, preview, controller, capture, check);
            await CheckInputFeedbackAsync(preview, check);
            preview.SetHistoryImage(historyImage, feed.Buffer.Images);
            await preview.WaitForHistoryImageAsync();
            preview.UpdateLayout();
            var close = MemorySelfTest.Visuals(preview).OfType<C.Button>().Single(button => button.Content?.ToString()?.StartsWith("Close") == true);
            CheckDismissButton("history preview", close, check);
            CheckHeader(preview, "Image preview", check);
        } finally { status.Close(); popup.Close(); preview.Close(); chat.Close(); }
    }

    static Color? ColorOf(System.Windows.Media.Brush brush) => (brush as SolidColorBrush)?.Color;

    static C.Image CheckHeader(W.Window window, string label, Action<string, bool> check)
    {
        var fox = MemorySelfTest.Visuals(window).OfType<C.Image>().Single(image => image.Name == "TitleFox");
        var header = (C.DockPanel)VisualTreeHelper.GetParent(fox);
        var text = header.Children.OfType<C.TextBlock>().Single();
        var foxRight = fox.TranslatePoint(new W.Point(fox.ActualWidth, 0), header).X;
        var textLeft = text.TranslatePoint(new W.Point(), header).X;
        check($"{label}: heading uses the launcher fox followed by the shared white title",
            fox.Source is BitmapSource { PixelWidth: 294, PixelHeight: 261 } && fox.IsVisible &&
            fox.Width == 32 && fox.Height == 30 && text.Text == label && ColorOf(text.Foreground) == Colors.White &&
            text.FontSize == 24 && text.FontWeight == W.FontWeights.SemiBold && textLeft > foxRight);
        return fox;
    }

    static void CheckDismissButton(string window, C.Button button, Action<string, bool> check) =>
        check($"{window}: {button.Content} is graphite with a white label", button.IsVisible && button.IsEnabled &&
            ColorOf(button.Background) == Graphite && ColorOf(button.Foreground) == Colors.White);

    internal static bool HasFoxItFill(System.Windows.Media.Brush brush) => brush is LinearGradientBrush fill &&
        fill.StartPoint == new W.Point(0, 0) && fill.EndPoint == new W.Point(0, 1) &&
        fill.GradientStops.Count == 2 && fill.GradientStops[0].Offset == 0 && fill.GradientStops[1].Offset == 1 &&
        fill.GradientStops[0].Color == Color.FromRgb(0xFF, 0x97, 0x22) && fill.GradientStops[1].Color == Color.FromRgb(0xFA, 0x71, 0x13);

    internal static void CompareLauncherFill(C.Button launcher, Action<string, bool> check)
    {
        var size = launcher.RenderSize;
        var overlay = new C.Button { Style = (W.Style)OverlayChrome.ControlStyles()[typeof(C.Button)], Content = "Send" };
        overlay.Measure(size);
        overlay.Arrange(new W.Rect(size));
        overlay.UpdateLayout();
        byte[] FillColumn(C.Button button)
        {
            var frame = (C.Border)button.Template.FindName("Frame", button);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            // Same physical height and column, inside the border and clear of both labels.
            var column = new W.Int32Rect(12, 2, 1, bitmap.PixelHeight - 4);
            var pixels = new byte[column.Height * 4];
            bitmap.CopyPixels(column, pixels, 4, 0);
            return pixels;
        }
        var reference = FillColumn(launcher);
        var sample = FillColumn(overlay);
        int rows = reference.Length / 4;
        int matches = Enumerable.Range(0, rows).Count(y => reference.AsSpan(y * 4, 4).SequenceEqual(sample.AsSpan(y * 4, 4)));
        check("launcher: reference is the enabled white-label FOX IT! action", launcher.IsEnabled && Equals(launcher.Content, "FOX IT!") &&
            HasFoxItFill(launcher.Background) && ColorOf(launcher.Foreground) == Colors.White);
        check($"overlay: FOX IT! gradient has {matches}/{rows} identical rendered rows", matches == rows &&
            reference[1] > reference[^3] && ColorOf(overlay.Foreground) == Colors.White);
    }

    static void CheckOptionsAndAvailability(ChatOverlay chat, ScreenshotPreview preview, SetupController controller, ImageSelection image, Action<string, bool> check)
    {
        var options = MemorySelfTest.Visuals(chat).OfType<C.CheckBox>().ToDictionary(box => box.Content.ToString()!);
        var auto = options["Auto-scroll"];
        var experimental = options["Coloured emoji"];
        var hdr = MemorySelfTest.Visuals(preview).OfType<C.CheckBox>().Single();
        C.Border Mark(C.CheckBox option) => (C.Border)option.Template.FindName(option == hdr ? "Mark" : "SwitchTrack", option);
        Color? KnobColor(C.CheckBox option) => ColorOf(((W.Shapes.Ellipse)option.Template.FindName("SwitchKnob", option)).Fill);
        var hdrTick = (W.Shapes.Path)hdr.Template.FindName("Tick", hdr);
        check("chat: Auto-scroll on is orange and Coloured emoji off is graphite, with white knobs",
            HasFoxItFill(Mark(auto).Background) && ColorOf(Mark(experimental).Background) == Graphite &&
            KnobColor(auto) == Colors.White && KnobColor(experimental) == Colors.White);
        auto.IsChecked = false;
        experimental.IsChecked = true;
        chat.UpdateLayout();
        check("chat: switching options exchanges the active and inactive fills and keeps both knobs white",
            ColorOf(Mark(auto).Background) == Graphite && HasFoxItFill(Mark(experimental).Background) &&
            KnobColor(auto) == Colors.White && KnobColor(experimental) == Colors.White);
        check("preview: checked HDR has an orange box and a white tick", HasFoxItFill(Mark(hdr).Background) &&
            hdrTick.Visibility == W.Visibility.Visible && ColorOf(hdrTick.Stroke) == Colors.White);
        preview.SetCorrection(false, false);
        check("preview: unchecked HDR has a graphite box and no tick", ColorOf(Mark(hdr).Background) == Graphite &&
            hdrTick.Visibility == W.Visibility.Hidden);
        chat.AttachScreenshot(image, controller.InteractionChat!, controller.Games!.Current!.ContextKey);
        var remove = MemorySelfTest.Visuals(chat).OfType<C.Button>().Single(button => Equals(button.ToolTip, "Remove image"));
        CheckDismissButton("chat attachment", remove, check);
        var discard = MemorySelfTest.Visuals(chat).OfType<C.Button>().Single(button => Equals(button.Content, "Discard previous image"));
        check("chat: discarding a previous image or queued message shares the attachment removal style",
            ReferenceEquals(remove.Style, discard.Style));
        controller.SetPreparingComposerImage(true);
        var send = MemorySelfTest.Visuals(chat).OfType<C.Button>().Single(button => button.Content?.ToString()?.StartsWith("Send ") == true);
        var sendFrame = (C.Border)send.Template.FindName("Frame", send);
        check("chat: blocked Send retains the full Fox It fill while removal stays graphite", !send.IsEnabled && !remove.IsEnabled &&
            HasFoxItFill(sendFrame.Background) && sendFrame.Opacity == 1 && ColorOf(remove.Background) == Graphite);
        check("chat: a disabled checked switch keeps its orange fill and white knob", !experimental.IsEnabled && experimental.IsChecked == true &&
            HasFoxItFill(Mark(experimental).Background) && KnobColor(experimental) == Colors.White &&
            ((W.FrameworkElement)experimental.Template.FindName("SwitchKnob", experimental)).HorizontalAlignment == W.HorizontalAlignment.Right);
        preview.SetCorrection(true, true);
        var attach = MemorySelfTest.Visuals(preview).OfType<C.Button>().Single(button => button.Content?.ToString()?.StartsWith("Attach to chat") == true);
        check("preview: processing makes Attach and HDR unavailable and neutral", !attach.IsEnabled && !hdr.IsEnabled &&
            ColorOf(attach.Background) == Graphite && ColorOf(Mark(hdr).Background) == Color.FromRgb(0x30, 0x32, 0x37));
        controller.SetPreparingComposerImage(false);
        preview.SetCorrection(true, false);
        preview.Present(true, "");
    }

    static async Task CheckInputFeedbackAsync(ScreenshotPreview preview, Action<string, bool> check)
    {
        var button = MemorySelfTest.Visuals(preview).OfType<C.Button>().Single(b => b.Content?.ToString()?.StartsWith("Attach to chat") == true);
        var hdr = MemorySelfTest.Visuals(preview).OfType<C.CheckBox>().Single();
        var original = System.Windows.Forms.Cursor.Position;
        var work = W.SystemParameters.WorkArea;
        preview.Left = work.Left;
        preview.Top = work.Top;
        try {
            preview.Activate();
            I.Keyboard.Focus(hdr);
            var center = button.PointToScreen(new W.Point(button.ActualWidth / 2, button.ActualHeight / 2));
            System.Windows.Forms.Cursor.Position = new((int)center.X, (int)center.Y);
            for (int attempt = 0; attempt < 30 && !button.IsMouseOver; attempt++) await Task.Delay(20);
            var frame = (C.Border)button.Template.FindName("Frame", button);
            check("preview: pointer hover preserves the FOX IT! fill and highlights its outline", button.IsMouseOver &&
                HasFoxItFill(frame.Background) && ColorOf(frame.BorderBrush) == Color.FromRgb(0xF3, 0xC4, 0x92));
            check("preview: focused checkbox has a white outline", hdr.IsKeyboardFocused && ColorOf(hdr.BorderBrush) == Colors.White);
            I.Keyboard.Focus(button);
            check("preview: keyboard focus remains distinct while the action is hovered", button.IsKeyboardFocused && ColorOf(frame.BorderBrush) == Colors.White);
            var cancel = MemorySelfTest.Visuals(preview).OfType<C.Button>().Single(b => b.Content?.ToString()?.StartsWith("Cancel") == true);
            center = cancel.PointToScreen(new W.Point(cancel.ActualWidth / 2, cancel.ActualHeight / 2));
            System.Windows.Forms.Cursor.Position = new((int)center.X, (int)center.Y);
            for (int attempt = 0; attempt < 30 && !cancel.IsMouseOver; attempt++) await Task.Delay(20);
            var cancelFrame = (C.Border)cancel.Template.FindName("Frame", cancel);
            check("preview: hovering Cancel keeps a neutral outline", cancel.IsMouseOver && ColorOf(cancelFrame.Background) == Graphite &&
                ColorOf(cancelFrame.BorderBrush) == Color.FromRgb(0xA0, 0xA7, 0xB3));
        } finally { System.Windows.Forms.Cursor.Position = original; }
    }

    static RenderTargetBitmap Snapshot(W.Window window)
    {
        var rendered = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(window);
        return rendered;
    }

    static RenderTargetBitmap Render(string name, W.Window window, string directory, Action<string, bool> check)
    {
        var rendered = Snapshot(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        using var file = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(file);

        // Sample plain panel fill inside the left edge, away from the border and text.
        var bgra = new byte[4];
        rendered.CopyPixels(new W.Int32Rect(5, rendered.PixelHeight / 2, 1, 1), bgra, 4, 0);
        // The launcher reference panel is RGB(48, 50, 55). Premultiplied pixels can
        // be composited directly on black and white to bound the effect of any game scene.
        foreach (var backdrop in new[] { 0, 255 }) {
            int Composite(byte channel) => channel + (255 - bgra[3]) * backdrop / 255;
            const int tolerance = 10;
            check($"{name}: graphite panel over {(backdrop == 0 ? "black" : "white")}",
                Math.Abs(Composite(bgra[2]) - 48) <= tolerance && Math.Abs(Composite(bgra[1]) - 50) <= tolerance &&
                Math.Abs(Composite(bgra[0]) - 55) <= tolerance);
        }
        return rendered;
    }

    static void CheckMessageColors(ChatOverlay chat, RenderTargetBitmap rendered, bool translucent, Action<string, bool> check)
    {
        var rows = MemorySelfTest.Visuals(chat).OfType<TurnView>().ToDictionary(row => ((ChatTurn)row.DataContext).Id);
        var textRow = rows["palette"];
        var imageRow = rows["palette-images"];
        var headings = textRow.Children.OfType<C.TextBlock>().ToArray();
        var galleries = imageRow.Children.OfType<ResponseImagesView>().ToArray();
        var player = System.Windows.Media.Color.FromRgb(66, 87, 105);
        var agent = System.Windows.Media.Color.FromRgb(0x44, 0x4A, 0x4F);
        var panelPixel = new byte[4];
        rendered.CopyPixels(new W.Int32Rect(5, rendered.PixelHeight / 2, 1, 1), panelPixel, 4, 0);
        check("chat: panel keeps its original alpha", panelPixel[3] == 246);
        CheckFill("player heading", headings.First(), player);
        CheckFill("agent heading", headings.Last(), agent);
        CheckFill("player text", textRow.Children.OfType<SelectableHistoryText>().Single(), player);
        CheckFill("agent text", textRow.Children.OfType<RichResponseText>().Single(), agent);
        CheckFill("sent image", galleries.First(), player);
        CheckFill("received image", galleries.Last(), agent);
        var editor = MemorySelfTest.Visuals(chat).OfType<ComposerText>().Single();
        CheckFill("input field", editor, Graphite);
        check("chat: the draft and its selection survive background changes",
            editor.Text == "I can see the bridge." && editor.SelectedText == "can" && editor.SelectionStart == 2);
        CheckInk("message", textRow.Children.OfType<RichResponseText>().Single());
        CheckInk("input field", editor);
        var image = MemorySelfTest.Visuals(galleries.Last()).OfType<C.Image>().First(i => i.IsVisible && i.Source != null);
        var center = image.TranslatePoint(new W.Point(image.ActualWidth / 2, image.ActualHeight / 2), chat);
        check("chat: the attachment keeps its original opaque pixels", HasColor(rendered, center, Colors.SteelBlue));

        void CheckInk(string sample, W.FrameworkElement element)
        {
            var origin = element.TranslatePoint(new W.Point(), chat);
            var area = new W.Int32Rect((int)origin.X + 2, (int)origin.Y + 2, (int)element.ActualWidth - 4, (int)element.ActualHeight - 4);
            var stride = area.Width * 4;
            var ink = new byte[stride * area.Height];
            rendered.CopyPixels(area, ink, stride, 0);
            check($"chat: the {sample} glyphs retain opaque light ink", Enumerable.Range(0, ink.Length / 4)
                .Any(i => ink[i * 4 + 3] == 255 && ink[i * 4 + 2] >= 235));
        }

        void CheckFill(string sample, W.FrameworkElement element, System.Windows.Media.Color expected)
        {
            // Read the message surface inside the content bounds, clear of the short fixture text or centered image.
            var point = element.TranslatePoint(new W.Point(element.ActualWidth - 12, element.ActualHeight / 2), chat);
            byte alpha = translucent ? panelPixel[3] : byte.MaxValue;
            var pixel = new byte[4];
            rendered.CopyPixels(new W.Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            bool Matches(byte channel, byte reference) => Math.Abs(channel - reference * alpha / 255.0) <= 1;
            check($"chat: {sample} has its role color at alpha {alpha} (BGRA {string.Join(",", pixel)})",
                element.ActualHeight > 0 && pixel[3] == alpha && Matches(pixel[0], expected.B) &&
                Matches(pixel[1], expected.G) && Matches(pixel[2], expected.R));
        }
    }

    static async Task CheckScrolledMessageAsync(ChatOverlay chat, SetupController controller, Action<string, bool> check)
    {
        var history = MemorySelfTest.Visuals(chat).OfType<ChatHistoryView>().Single();
        var scroll = MemorySelfTest.Visuals(history).OfType<C.ScrollViewer>().First();
        double height = chat.Height;
        controller.SetChatAutoScroll(false);
        try {
            chat.Height += 75;
            chat.UpdateLayout();
            var oldest = controller.Conversation!.History.First(turn => turn.Id.StartsWith("earlier-"));
            history.ReadTurn(oldest);
            var viewport = (C.ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            W.Point? VisibleHeading() {
                var visible = new W.Rect(viewport.TranslatePoint(new W.Point(), chat), viewport.RenderSize);
                var row = MemorySelfTest.Visuals(history).OfType<TurnView>().FirstOrDefault(view => view.DataContext == oldest);
                var label = row?.Children.OfType<C.TextBlock>().FirstOrDefault();
                if (label == null || label.ActualHeight == 0) return null;
                var point = label.TranslatePoint(new W.Point(label.ActualWidth - 12, label.ActualHeight / 2), chat);
                return visible.Contains(point) ? point : null;
            }
            for (int attempt = 0; attempt < 50 && VisibleHeading() == null; attempt++) {
                await Task.Delay(20);
                chat.UpdateLayout();
            }
            var heading = VisibleHeading() ?? throw new InvalidOperationException("The selected older heading did not enter the test viewport.");
            var pixels = Snapshot(chat);
            var sample = new byte[4];
            pixels.CopyPixels(new W.Int32Rect((int)heading.X, (int)heading.Y, 1, 1), sample, 4, 0);
            check("chat: an older row keeps its slate background aligned after scrolling and resizing",
                sample[3] == 246 && Math.Abs(sample[0] - 105 * 246 / 255.0) <= 1);
            var editor = MemorySelfTest.Visuals(chat).OfType<ComposerText>().Single();
            var bottom = editor.TranslatePoint(new W.Point(editor.ActualWidth / 2, editor.ActualHeight - 5), chat);
            pixels.CopyPixels(new W.Int32Rect((int)bottom.X, (int)bottom.Y, 1, 1), sample, 4, 0);
            check("chat: the translucent input background follows the editor's bottom edge after resize",
                sample[3] == 246 && Math.Abs(sample[0] - Graphite.B * 246 / 255.0) <= 1);
        } finally {
            chat.Height = height;
            controller.SetChatAutoScroll(true);
            await chat.Dispatcher.InvokeAsync(chat.UpdateLayout, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
    }

    static void CheckHistoryScrollBar(ChatOverlay chat, RenderTargetBitmap rendered, SetupController controller, Action<string, bool> check)
    {
        var history = MemorySelfTest.Visuals(chat).OfType<ChatHistoryView>().Single();
        var scroll = MemorySelfTest.Visuals(history).OfType<C.ScrollViewer>().First();
        var bar = (P.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        var thumb = bar.Track!.Thumb;
        var thumbCenter = thumb.TranslatePoint(new W.Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), chat);
        var trackEdge = bar.TranslatePoint(new W.Point(1, bar.ActualHeight / 2), chat);
        using var hotkeys = new OverlayHotkeys();
        var preferences = new Hoodwin.Desktop.PreferencesView(controller, () => { }, hotkeys);
        try {
            preferences.OverlayTab.IsSelected = true;
            var size = new W.Size(820, 480);
            preferences.Measure(size);
            preferences.Arrange(new W.Rect(size));
            preferences.UpdateLayout();
            var reference = (P.ScrollBar)preferences.OverlayScroll.Template.FindName("PART_VerticalScrollBar", preferences.OverlayScroll);
            check($"chat: scrollbar and thumb match Preferences widths ({reference.ActualWidth}, {reference.Track!.Thumb.ActualWidth} DIP)",
                bar.IsVisible && reference.ActualWidth > 0 && reference.Track.Thumb.ActualWidth > 0 &&
                bar.ActualWidth == reference.ActualWidth && thumb.ActualWidth == reference.Track.Thumb.ActualWidth);
        } finally { preferences.Release(); }
        check("chat: scrollbar track matches Preferences", HasColor(rendered, trackEdge, System.Windows.Media.Color.FromRgb(0x1B, 0x20, 0x27)));
        check("chat: scrollbar thumb matches Preferences", HasColor(rendered, thumbCenter, System.Windows.Media.Color.FromRgb(0x65, 0x6B, 0x76)));
    }

    static bool HasColor(RenderTargetBitmap rendered, W.Point point, System.Windows.Media.Color expected)
    {
        var pixel = new byte[4];
        rendered.CopyPixels(new W.Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
        return pixel[0] == expected.B && pixel[1] == expected.G && pixel[2] == expected.R && pixel[3] == 255;
    }
}
