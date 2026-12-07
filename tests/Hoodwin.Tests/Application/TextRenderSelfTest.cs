using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using C = System.Windows.Controls;

// Synthetic presentation fixtures only. Copy output is injected, never read from the clipboard.
internal static class TextRenderSelfTest
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out Native.RECT rect);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        if (Environment.GetCommandLineArgs().Contains("--color-only")) { await ColorChecks(directory, check); return; }
        if (Environment.GetCommandLineArgs().Contains("--focus-only")) { await FocusChecks(directory, check); return; }
        if (Environment.GetCommandLineArgs().Contains("--composer-only")) { await ComposerSelfTest.RunAsync(directory, check); return; }
        string? copied = null;
        var text = new SelectableHistoryText(value => copied = value) { FontSize = 15 };
        var baseline = new C.TextBox { FontSize = 15, FontFamily = new("Segoe UI"), IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Padding = new(0),
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled };
        var panel = new C.StackPanel(); panel.Children.Add(text); panel.Children.Add(baseline);
        var window = new Window { Content = panel, Width = 400, Height = 700, Left = -2000, ShowActivated = false };
        try {
            window.Show();
            foreach (var value in new[] { "  # Literal **bold**\t spaced  \n\nLast\n", "CRLF\r\n\r\n tail\r\n", "", new string('W', 110) }) {
                baseline.Text = value; text.UpdateText(value); window.UpdateLayout();
                text.SelectAll(); ApplicationCommands.Copy.Execute(null, text);
                check("text render: literal source and exact Copy including terminal newline: " + value.Length, text.Text == value && (value.Length == 0 || copied == value));
                check($"text render: standard row height matches TextBox ({text.ActualHeight}/{baseline.ActualHeight})", Math.Abs(text.ActualHeight - baseline.ActualHeight) < 1);
                text.Select(0, 0);
            }
        } finally { text.ReleaseText(); window.Close(); }
        await ColorChecks(directory, check);
        await PopupChecks(directory, check);
        await SwitchChecks(directory, check);
        await ComposerSelfTest.RunAsync(directory, check);
    }
    static IEnumerable<DependencyObject> Elements(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) foreach (var item in Elements(child)) yield return item;
    }
    static IEnumerable<Inline> Glyphs(ReadOnlyMessageText text) => Elements(text.Document).OfType<Inline>().Where(i => i.GetValue(MessageInlineText.SourceTextProperty) is string);
    static async Task ColorChecks(string directory, Action<string, bool> check)
    {
        const string sample = "  # Literal **text**\t🦊 ❤️ ♥\uFE0E 👍🏽 👩🏽‍💻 :fox: \u0378\n\nEnd\r\n";
        string? copied = null;
        var literal = new SelectableHistoryText(value => copied = value) { FontSize = 18 };
        var rich = new RichResponseText(copy: value => copied = value);
        var panel = new C.StackPanel(); panel.Children.Add(literal); panel.Children.Add(rich);
        var window = new Window { Content = panel, Width = 620, Height = 700, Left = -2000, ShowActivated = false,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 23, 34)) };
        literal.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(152, 204, 255));
        try {
            window.Show(); literal.UpdateText(sample); literal.SetExperimentalRender(true); window.UpdateLayout();
            literal.SelectAll(); ApplicationCommands.Copy.Execute(null, literal);
            check("text render: color literal Copy preserves exact Unicode and terminal newlines", copied == sample && Glyphs(literal).Count() == 4);
            literal.Select(sample.IndexOf("🦊", StringComparison.Ordinal), "🦊 ❤️".Length); ApplicationCommands.Copy.Execute(null, literal);
            check("text render: partial color Copy selects original Unicode", copied == "🦊 ❤️" && Glyphs(literal).All(i => i.FontSize == 18));
            literal.FinishInteraction();
            const string markdown = "# Heading 🦊\n\n**Bold 👍🏽** and `code 🦊`\n\n| A 🦊 | B |\n| --- | --- |\n| 👩🏽‍💻 | line ❤️ |\n\nTail";
            rich.UpdateText(markdown, true); await MarkdownSelfTest.Ready(rich); window.UpdateLayout(); rich.SelectAll(); ApplicationCommands.Copy.Execute(null, rich); string standard = copied!;
            var table = rich.Document.Blocks.OfType<Table>().Single();
            var a = ((Paragraph)table.RowGroups[0].Rows[0].Cells[0].Blocks.FirstBlock!).Inlines.OfType<Run>().First();
            var b = ((Paragraph)table.RowGroups[0].Rows[1].Cells[1].Blocks.FirstBlock!).Inlines.OfType<Run>().First();
            var partStart = a.ContentStart.GetPositionAtOffset(1)!; var partEnd = b.ContentStart.GetPositionAtOffset(3)!;
            string tableSelection = new TextRange(partStart, partEnd).Text;
            rich.FinishInteraction(); rich.SetExperimentalRender(true); window.UpdateLayout(); rich.SelectAll(); ApplicationCommands.Copy.Execute(null, rich);
            File.WriteAllText(Path.Combine(directory, "copy-comparison.json"), System.Text.Json.JsonSerializer.Serialize(new { standard, color = copied, glyphs = Glyphs(rich).Count() }));
            check("text render: rich cross-table Copy matches standard semantics exactly", copied == standard && Glyphs(rich).Count() == 5 && Elements(rich.Document).OfType<Run>().Any(r => r.Text == "code 🦊"));
            check("text render: heading and body glyph metrics follow actual styles", Glyphs(rich).First().FontSize == 20 && Glyphs(rich).Skip(1).All(i => i.FontSize == 16));
            check("text render: white and role-colored text cannot tint native color glyphs", Glyphs(rich).Concat(Glyphs(literal)).OfType<Emoji.Wpf.EmojiInline>().All(g => g.Child.Effect == null));
            table = rich.Document.Blocks.OfType<Table>().Single();
            a = ((Paragraph)table.RowGroups[0].Rows[0].Cells[0].Blocks.FirstBlock!).Inlines.OfType<Run>().First();
            b = ((Paragraph)table.RowGroups[0].Rows[1].Cells[1].Blocks.FirstBlock!).Inlines.OfType<Run>().First();
            rich.Selection.Select(a.ContentStart.GetPositionAtOffset(1)!, b.ContentStart.GetPositionAtOffset(3)!); ApplicationCommands.Copy.Execute(null, rich);
            check("text render: partial color table selection retains WPF cell semantics and Unicode", copied == tableSelection);
            var heading = (Paragraph)rich.Document.Blocks.FirstBlock!;
            rich.Selection.Select(((Run)heading.Inlines.FirstInline!).ContentStart.GetPositionAtOffset(1)!, heading.Inlines.LastInline!.ContentEnd); ApplicationCommands.Copy.Execute(null, rich);
            check("text render: partial rich Copy spans text and glyph exactly", copied == "eading 🦊");
            rich.FinishInteraction(); SaveImage(window, Path.Combine(directory, "color-render.png"));
            rich.FinishInteraction(); var leading = rich.Document.Blocks.FirstBlock;
            foreach (string suffix in new[] { "👩", "👩🏽", "👩🏽‍", "👩🏽‍💻" }) {
                rich.UpdateText(markdown + " " + suffix, true); await MarkdownSelfTest.Ready(rich);
            }
            check("text render: incremental joined emoji retains leading blocks and Unicode", ReferenceEquals(leading, rich.Document.Blocks.FirstBlock) && rich.Text.EndsWith("Tail 👩🏽‍💻"));
            rich.SetExperimentalRender(false); literal.SetExperimentalRender(false); window.UpdateLayout();
            literal.SelectAll(); ApplicationCommands.Copy.Execute(null, literal);
            check("text render: disabling restores Runs and exact literal Copy", !Glyphs(rich).Any() && !Glyphs(literal).Any() && copied == sample);
            literal.FinishInteraction(); SaveImage(window, Path.Combine(directory, "standard-render.png"));
            rich.UpdateText(markdown + " late", true); rich.ReleaseText(); await Task.Delay(160);
            check("text render: released parser callbacks cannot restore content", rich.Document.Blocks.Count == 0 && !rich.HasPendingUpdate);
        } finally { literal.ReleaseText(); rich.ReleaseText(); window.Close(); }
    }
    static void SaveImage(Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
    static async Task PopupChecks(string directory, Action<string, bool> check)
    {
        var popup = new ResponseToast { Left = -2000, Top = 100 };
        try {
            var available = popup.FitIn(new Rectangle(-2000, 100, 800, 600));
            popup.ApplyPlacement(); popup.Show(); popup.UpdateLayout();
            var handle = popup.Handle; GetWindowRect(handle, out var rect);
            int bottom = rect.Bottom;
            int samples = 0, drift = 0;
            void Sample(object? sender, EventArgs e) { if (GetWindowRect(handle, out var bounds)) { samples++; drift = Math.Max(drift, Math.Abs(bounds.Bottom - bottom)); } }
            System.Windows.Media.CompositionTarget.Rendering += Sample;
            try {
                var turn = new ChatTurn("emoji-popup", "synthetic", "Question") { ResponseMarkdown = true };
                foreach (bool color in new[] { false, true }) {
                    turn.Response = "## Heading 🦊\n\n**Advice 👍🏽**";
                    popup.Present(turn, true, "F9", available.Width, available.Height, experimentalTextRender: color);
                    var text = MemorySelfTest.Visuals(popup).OfType<RichResponseText>().Single();
                    await MarkdownSelfTest.Ready(text);
                    for (int i = 0; i < 3; i++) { turn.Response += "\n\nMore text 👩🏽‍💻 " + new string('w', 60); popup.Present(turn, true, "F9", available.Width, available.Height, experimentalTextRender: color); await MarkdownSelfTest.Ready(text); await Task.Delay(50); }
                    check("text render: popup streams in mode " + color, text.Text.Contains("More text 👩🏽‍💻") && Glyphs(text).Any() == color && popup.ShowingTail);
                    SaveImage(popup, Path.Combine(directory, color ? "color-popup.png" : "standard-popup.png"));
                }
            } finally { System.Windows.Media.CompositionTarget.Rendering -= Sample; }
            check($"text render: popup bottom remains fixed during streamed frames ({samples} samples, {drift}px)", samples > 5 && drift == 0);
        } finally { popup.Close(); }
    }
    static async Task SwitchChecks(string directory, Action<string, bool> check)
    {
        const string chat = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser(); var source = new Stage3SelfTest.FakeProcesses();
        var settingsPath = Path.Combine(directory, "render-settings.json");
        var store = new SettingsStore(settingsPath); store.Save(new() { ConversationId = chat, ChatAutoScrollEnabled = false });
        var oldPath = Path.Combine(directory, "old-render-settings.json"); File.WriteAllText(oldPath, "{}");
        check("text render: upgraded settings without the field default off", !new SettingsStore(oldPath).Load().ExperimentalTextRender);
        var conversation = new UserConversation(browser, Path.Combine(directory, "render-user.json"));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "render-services.json")),
            games: new GameSessions(source, Path.Combine(directory, "render-games.json")), conversation: conversation, manageLifecycle: true);
        using var settings = new MainSettingsForm(controller);
        var mainOption = Controls(settings).OfType<System.Windows.Forms.CheckBox>().Single(c => c.Text == "Experimental Text Render");
        var overlayOption = Controls(settings).OfType<System.Windows.Forms.CheckBox>().Single(c => c.Text == "Enable overlay and hotkeys");
        var storedBeforeStart = File.ReadAllText(settingsPath);
        mainOption.Checked = true;
        check("text render: Settings rejects changes before loading saved preferences", !mainOption.Enabled && !mainOption.Checked && File.ReadAllText(settingsPath) == storedBeforeStart);
        await controller.StartAsync();

        void CheckSettingsToggle(string scenario)
        {
            var previous = (browser.Navigations, browser.Services, browser.UserCalls, browser.Sends);
            foreach (bool enabled in new[] { true, false }) {
                mainOption.Checked = enabled;
                check($"text render: Settings saves mode={enabled} {scenario} without enabling Send or touching transport",
                    mainOption.Enabled && mainOption.Checked == enabled && store.Load().ExperimentalTextRender == enabled &&
                    !controller.CanSend && previous == (browser.Navigations, browser.Services, browser.UserCalls, browser.Sends));
            }
        }

        check("text render: startup reaches idle with the default mode off and one connection check",
            controller.State == ConnectionState.Idle && !mainOption.Checked && browser.Services == 1 && browser.UserCalls == 0);
        CheckSettingsToggle("before attachment");
        await controller.AttachAsync(source.Process);
        overlayOption.Checked = false;
        CheckSettingsToggle("with Overlay disabled during an attached game");
        overlayOption.Checked = true;
        using var pixel = new System.Drawing.Bitmap(24, 16);
        using (var graphics = System.Drawing.Graphics.FromImage(pixel)) graphics.Clear(System.Drawing.Color.Orange);
        using var encoded = new MemoryStream(); pixel.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
        for (int i = 0; i < 45; i++) conversation.Buffer.Add(new("render-" + i, chat, "Question " + i + " 🦊\nLiteral **text**") {
            Response = "## Answer " + i + " 🦊\n\n" + string.Join("\n", Enumerable.Repeat("Some **rich** text 👩🏽‍💻", 5)),
            ResponseMarkdown = true, Complete = true, SentImage = i == 20 ? new("sent", "ready", encoded.ToArray()) : null });
        conversation.Draft = "Unsent draft 🦊";
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        var preferences = new Hoodwin.Desktop.PreferencesView(controller, () => { });
        int hides = 0; window.IsVisibleChanged += (_, _) => { if (!window.IsVisible) hides++; };
        try {
            window.Show(); await Settle(window);
            var attachment = new ImageSelection(encoded.ToArray(), "render-fixture.png", "image/png", "synthetic");
            if (!window.AttachScreenshot(attachment, chat, controller.Games!.Current!.ContextKey)) throw new InvalidOperationException("Synthetic attachment was rejected");
            var history = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            history.ReadTurn(conversation.History[20]); await Settle(window);
            var rows = MemorySelfTest.Visuals(history).OfType<TurnView>().ToArray();
            var visible = rows.Single(v => ReferenceEquals(v.DataContext, conversation.History[20]));
            var readingTurn = (ChatTurn)visible.DataContext;
            var siblings = visible.Children.OfType<ResponseImagesView>().ToArray();
            var imageSlot = MemorySelfTest.Visuals(visible).OfType<HistoryImageSlot>().Single();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            object? Lease() => typeof(HistoryImageSlot).GetField("lease", flags)!.GetValue(imageSlot);
            var lease = Lease(); var cache = conversation.Buffer.Images;
            int imageReads = cache.ReadCount, imageCount = cache.Count;
            long textBytes = conversation.Buffer.TextBytes;
            int sends = browser.Sends, services = browser.Services;
            check("text render: Preferences exposes Coloured emoji visually and to accessibility tools",
                Equals(preferences.Experimental.Content, "Coloured emoji") &&
                System.Windows.Automation.AutomationProperties.GetName(preferences.Experimental) == "Coloured emoji");
            preferences.Experimental.IsChecked = true; await Settle(window);
            var chatOption = MemorySelfTest.Visuals(window).OfType<C.CheckBox>().Single(c => Equals(c.Content, "Coloured emoji"));
            var composer = MemorySelfTest.Visuals(window).OfType<ComposerText>().Single();
            check("text render: Preferences applies one saved mode and hide/rebuild/show", preferences.Experimental.IsChecked == true &&
                mainOption.Checked && chatOption.IsChecked == true && store.Load().ExperimentalTextRender && hides == 1 && window.IsVisible && !history.HoldingTextPresentation);
            var current = MemorySelfTest.Visuals(history).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, readingTurn));
            check("text render: refresh preserves reading turn, image siblings, draft and auto-scroll", current != null && current.TranslatePoint(new(), history).Y < history.ActualHeight && current.TranslatePoint(new(), history).Y + current.ActualHeight > 0 &&
                current.Children.OfType<ResponseImagesView>().SequenceEqual(siblings) && composer.Text == "Unsent draft 🦊" && !controller.Settings.ChatAutoScrollEnabled && browser.Sends == sends && browser.Services == services);
            check("text render: realized roles use color", current != null && current.Children.OfType<ReadOnlyMessageText>().All(t => Glyphs(t).Any()));
            check("text render: switching retains image lease and application cache residency", lease != null && ReferenceEquals(lease, Lease()) && imageSlot.ShowingImage && cache.ReadCount == imageReads && cache.Count == imageCount && conversation.Buffer.TextBytes == textBytes);
            check("text render: switching preserves the exact unsent composer attachment", ReferenceEquals(attachment, typeof(ChatOverlay).GetField("attachment", flags)!.GetValue(window)));
            using (var reopened = new MainSettingsForm(controller)) check("text render: recreated Settings reads current mode", Controls(reopened).OfType<System.Windows.Forms.CheckBox>().Single(c => c.Text == "Experimental Text Render").Checked);
            chatOption.IsChecked = false; await Settle(window);
            check("text render: chat control synchronizes Preferences and restores standard", preferences.Experimental.IsChecked == false &&
                !mainOption.Checked && !store.Load().ExperimentalTextRender && hides == 2 && MemorySelfTest.Visuals(history).OfType<ReadOnlyMessageText>().All(t => !Glyphs(t).Any()));
            Action revoke = () => controller.SetPreparingComposerImage(true);
            controller.TextRenderChanging += revoke;
            try {
                bool changed = controller.SetExperimentalTextRender(true);
                check("text render: image preparation starting during apply rejects the switch without save or hide",
                    controller.PreparingComposerImage && !changed && !mainOption.Enabled && !chatOption.IsEnabled && !store.Load().ExperimentalTextRender && hides == 2);
            } finally { controller.TextRenderChanging -= revoke; controller.SetPreparingComposerImage(false); }
            browser.Pause = true; var sending = controller.SendTextAsync("Synthetic pending request");
            check("text render: pending response disables both controls and rejects changes", !mainOption.Enabled && !chatOption.IsEnabled && !controller.SetExperimentalTextRender(true) && !store.Load().ExperimentalTextRender && hides == 2);
            browser.Release.TrySetResult(true); await sending; await Settle(window);
            check("text render: rejected mode never applies after completion", !store.Load().ExperimentalTextRender && !mainOption.Checked && chatOption.IsChecked == false && mainOption.Enabled && chatOption.IsEnabled);
            controller.SetExperimentalTextRender(true); window.Hide(); await Settle(window);
            check("text render: external hide cancels deferred reveal", !window.IsVisible && !history.HoldingTextPresentation);
            window.Show(); await Settle(window);
            check("text render: reopening keeps saved mode without sending", window.IsVisible && MemorySelfTest.Visuals(history).OfType<ReadOnlyMessageText>().Any(t => Glyphs(t).Any()) && store.Load().ExperimentalTextRender);
            controller.SetChatAutoScroll(true); history.ReadTurn(conversation.History[20]); await Settle(window);
            window.Hide();
            window.RestoreTextPresentationAllowed = () => true;
            bool reopenedWhileClosed = false;
            void ObserveVisibility(object sender, DependencyPropertyChangedEventArgs e) { if (window.IsVisible) reopenedWhileClosed = true; }
            window.IsVisibleChanged += ObserveVisibility;
            try { mainOption.Checked = false; await Settle(window); }
            finally { window.IsVisibleChanged -= ObserveVisibility; }
            check("text render: Settings saves the mode without reopening a dismissed chat even when reveal is allowed",
                !store.Load().ExperimentalTextRender && !reopenedWhileClosed && !window.IsVisible && !history.HoldingTextPresentation);
            window.Show(); await Settle(window);
            var returned = MemorySelfTest.Visuals(history).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, readingTurn));
            check("text render: hidden mode change retains older reading turn with auto-scroll enabled", returned != null && returned.TranslatePoint(new(), history).Y < history.ActualHeight && returned.TranslatePoint(new(), history).Y + returned.ActualHeight > 0 && controller.Settings.ChatAutoScrollEnabled);
            bool allowed = true; window.RestoreTextPresentationAllowed = () => allowed;
            controller.SetExperimentalTextRender(true); allowed = false; await Settle(window);
            check("text render: reveal rechecks target availability after preparation", !window.IsVisible && !history.HoldingTextPresentation);
            allowed = true; window.Show(); await Settle(window);
            controller.SetExperimentalTextRender(false); controller.SetExperimentalTextRender(true); await conversation.ClearSavedHistoryAsync(); await Settle(window);
            check("text render: newer mode and clear history invalidate obsolete visuals", window.IsVisible && store.Load().ExperimentalTextRender && conversation.History.Count == 0 && !MemorySelfTest.Visuals(history).OfType<ReadOnlyMessageText>().Any(t => t.Text.Length > 0));
        } finally { preferences.Release(); window.Close(); }
    }
    static IEnumerable<System.Windows.Forms.Control> Controls(System.Windows.Forms.Control root)
    {
        yield return root;
        foreach (System.Windows.Forms.Control child in root.Controls) foreach (var item in Controls(child)) yield return item;
    }
    static async Task Settle(Window window) { for (int i = 0; i < 25; i++) { window.UpdateLayout(); await Task.Delay(20); } }

    // Opt-in native focus check. Only this process's synthetic windows receive activation.
    static async Task FocusChecks(string directory, Action<string, bool> check)
    {
        const string chat = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser(); var source = new Stage3SelfTest.FakeProcesses();
        var store = new SettingsStore(Path.Combine(directory, "focus-settings.json")); store.Save(new() { ConversationId = chat });
        using var conversation = new UserConversation(browser, Path.Combine(directory, "focus-user.json"));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "focus-services.json")),
            games: new GameSessions(source, Path.Combine(directory, "focus-games.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(source.Process);
        conversation.Buffer.Add(new("focus-turn", chat, "Synthetic question 🦊") { Response = "**Synthetic answer** 🦊", ResponseMarkdown = true, Complete = true });
        conversation.Draft = "Keep this draft";
        using var target = new System.Windows.Forms.Form { Text = "Hoodwin local focus target", Width = 900, Height = 760 };
        using var outside = new System.Windows.Forms.Form { Text = "Hoodwin local outside-window fixture", Width = 320, Height = 180 };
        target.Deactivate += (_, _) => target.Capture = false;
        var window = new ChatOverlay(controller) { Left = 60, Top = 60 };
        window.RestoreTextPresentationAllowed = () => controller.Settings.OverlayEnabled && !Native.IsIconic(target.Handle);
        window.MayFocusAfterPresentation = () => Native.GetForegroundWindow() == window.Handle || Native.GetForegroundWindow() == target.Handle;
        void FocusTarget() { target.Activate(); Native.SetForegroundWindow(target.Handle); target.Capture = true; }
        async Task FocusChat() {
            await FixtureForeground.ShowAndActivateAsync(target);
            window.Show(); Native.SetForegroundWindow(window.Handle); window.FocusComposer(); await Settle(window);
            if (Native.GetForegroundWindow() != window.Handle) throw new InvalidOperationException("The owned chat fixture could not acquire foreground; no external input was sent.");
        }
        try {
            await FocusChat();
            var option = MemorySelfTest.Visuals(window).OfType<C.CheckBox>().Single(c => Equals(c.Content, "Coloured emoji"));
            var composer = MemorySelfTest.Visuals(window).OfType<ComposerText>().Single();
            foreach (bool enabled in new[] { true, false }) {
                option.Focus(); option.IsChecked = enabled;
                FocusTarget(); await Settle(window);
                check("text render focus: explicit switch restores native chat input, mode=" + enabled,
                    window.IsVisible && Native.GetForegroundWindow() == window.Handle && composer.IsKeyboardFocused && !target.Capture && conversation.Draft == "Keep this draft" && browser.Sends == 0);
            }
            option.IsChecked = true;
            outside.Show(); outside.Activate(); Native.SetForegroundWindow(outside.Handle); await Settle(window);
            check("text render focus: finishing a background reveal preserves the other window's focus", window.IsVisible && Native.GetForegroundWindow() == outside.Handle);
            FocusTarget(); window.ShowActivated = false; window.Show(); await Settle(window);
            check("text render focus: passive return does not replay canceled focus", window.IsVisible && Native.GetForegroundWindow() == target.Handle);
            await FocusChat(); option.IsChecked = false; window.Hide(); FocusTarget(); await Settle(window);
            check("text render focus: explicit dismissal cancels pending input restoration", !window.IsVisible && Native.GetForegroundWindow() == target.Handle);
        } finally { target.Capture = false; window.Close(); }
    }

    // Explicit opt-in only: read a bounded saved text page into a fake-transport chat.
    // Never included in the ordinary suite; reports contain counts and glyph-only crops.
    internal static async Task ReplaySavedAsync(string directory, Action<string, bool> check)
    {
        var privateRoot = Path.Combine(Hoodwin.Tests.ManualProbes.ArtifactsRoot, "private");
        var selected = new SettingsStore(Path.Combine(privateRoot, "settings.json")).Load();
        var saved = await Hoodwin.Tests.ManualProbes.ReadSavedTurnsAsync(privateRoot, selected, loadText: true, maximumTurns: DurableHistory.PageSize);
        if (saved.Count == 0) throw new InvalidOperationException("The selected local archive has no completed text to replay.");
        var browser = new Stage3SelfTest.FakeBrowser(); var source = new Stage3SelfTest.FakeProcesses();
        var store = new SettingsStore(Path.Combine(directory, "replay-settings.json"));
        store.Save(new() { ConversationId = selected.ConversationId, ChatAutoScrollEnabled = false });
        using var conversation = new UserConversation(browser, Path.Combine(directory, "replay-user.json"));
        using var controller = ControllerFixture.Create(browser, store, services: new ServiceCoordinator(browser, Path.Combine(directory, "replay-services.json")),
            games: new GameSessions(source, Path.Combine(directory, "replay-games.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(source.Process);
        // Keep exact source text/format; saved image pixels are unrelated to this diagnosis.
        foreach (var turn in saved) conversation.Buffer.Add(new(turn.Id, turn.Chat, turn.Text) {
            Response = turn.Response, ResponseMarkdown = turn.ResponseMarkdown, AgentName = turn.AgentName, Complete = true });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = 50, Top = 50 };
        var observations = new List<object>();
        int glyphCount = 0, tintCount = 0, crops = 0;
        try {
            window.Show(); await Settle(window);
            var history = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var option = MemorySelfTest.Visuals(window).OfType<C.CheckBox>().Single(c => Equals(c.Content, "Coloured emoji"));
            option.IsChecked = true; await Settle(window);
            foreach (var turn in conversation.History) {
                history.ReadTurn(turn); await Settle(window);
                var row = MemorySelfTest.Visuals(history).OfType<TurnView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, turn));
                if (row == null) continue;
                var glyphs = row.Children.OfType<ReadOnlyMessageText>().SelectMany(Glyphs).OfType<Emoji.Wpf.EmojiInline>().ToArray();
                glyphCount += glyphs.Length; tintCount += glyphs.Count(g => g.Child.Effect != null);
                foreach (var glyph in glyphs) {
                    if (crops >= 6) break;
                    var child = glyph.Child;
                    var position = child.TranslatePoint(new(), history);
                    if (child.ActualWidth < 1 || child.ActualHeight < 1 || position.Y < 0 || position.Y + child.ActualHeight > history.ActualHeight || position.X < 0 || position.X + child.ActualWidth > history.ActualWidth) continue;
                    var screen = child.PointToScreen(new());
                    var scale = System.Windows.Media.VisualTreeHelper.GetDpi(child);
                    int width = Math.Max(1, (int)Math.Ceiling(child.ActualWidth * scale.DpiScaleX));
                    int height = Math.Max(1, (int)Math.Ceiling(child.ActualHeight * scale.DpiScaleY));
                    using var pixels = new System.Drawing.Bitmap(width, height);
                    using (var graphics = System.Drawing.Graphics.FromImage(pixels)) graphics.CopyFromScreen((int)screen.X, (int)screen.Y, 0, 0, pixels.Size);
                    pixels.Save(Path.Combine(directory, "saved-glyph-" + crops + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    observations.Add(new { crop = crops, width, height, foreground = glyph.Foreground.ToString(), effect = child.Effect?.GetType().Name });
                    crops++;
                }
            }
            File.WriteAllText(Path.Combine(directory, "saved-render-observations.json"), System.Text.Json.JsonSerializer.Serialize(new {
                turns = saved.Count, glyphCount, tintCount, crops, observations, realTransport = false, sourceArchiveReadOnly = true }));
            check($"saved text render: read-only page replay ({saved.Count} turns, {glyphCount} glyphs, {tintCount} tinted, {crops} native crops)", glyphCount > 0 && tintCount == 0 && crops > 0 && browser.Sends == 0);
        } finally { window.Close(); }
    }
}
