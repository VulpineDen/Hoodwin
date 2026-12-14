using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using C = System.Windows.Controls;

// Synthetic input and injected clipboard data only; no system clipboard access.
internal static class ComposerSelfTest
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        string? copied = null;
        var editor = new ComposerText(value => copied = value) { FontSize = 18, Foreground = System.Windows.Media.Brushes.White,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 45, 60)) };
        var window = new Window { Content = editor, Width = 540, Height = 170, Left = -2000, ShowActivated = false };
        IEnumerable<ComposerGlyph> Glyphs() => ((Paragraph)editor.Document.Blocks.FirstBlock!).Inlines.OfType<ComposerGlyph>();
        void Check(string name, bool pass) => check("composer: " + name, pass);
        void Paste(string value) {
            var data = new System.Windows.DataObject();
            data.SetData(System.Windows.DataFormats.UnicodeText, value);
            data.SetData(System.Windows.DataFormats.Rtf, "{\\rtf1 SHOULD NOT BE IMPORTED}");
            editor.RaiseEvent(new DataObjectPastingEventArgs(data, false, System.Windows.DataFormats.Rtf));
        }
        try {
            window.Show(); window.UpdateLayout();
            const string sample = "  # Literal **text**\t🦊 ❤️ ♥\uFE0E 👍🏽 👩🏽‍💻 :fox:\n\nEnd\r\n";
            Paste(sample); window.UpdateLayout();
            Check("plain paste preserves Unicode, spacing, newlines and literal markup", editor.Text == sample && Glyphs().Count() == 4);
            Check("standard mode displays monochrome text", Glyphs().All(g => !g.IsColor));
            editor.Select(sample.IndexOf("🦊", StringComparison.Ordinal), "🦊 ❤️".Length);
            ApplicationCommands.Copy.Execute(null, editor);
            Check("partial Copy exports original Unicode", copied == "🦊 ❤️");
            int start = editor.SelectionStart, length = editor.SelectionLength;
            editor.SetExperimentalRender(true); window.UpdateLayout();
            Check("switch retains draft and selection with untinted color images", editor.Text == sample && editor.SelectionStart == start && editor.SelectionLength == length &&
                Glyphs().All(g => g.IsColor && g.Child.Effect == null));
            Save(editor, Path.Combine(directory, "composer-color.png"));
            editor.Undo();
            Check("Undo after mode switch reverses the paste, not the renderer", editor.Text == "");
            editor.Redo();
            Check("Redo restores exact text and color inlines", editor.Text == sample && Glyphs().Count() == 4);
            editor.SetExperimentalRender(false); window.UpdateLayout();
            editor.Undo(); editor.Redo(); window.UpdateLayout();
            Check("mode stays standard across Undo/Redo", editor.Text == sample && Glyphs().All(g => !g.IsColor));
            Save(editor, Path.Combine(directory, "composer-standard.png"));

            editor.Text = "Prefix "; editor.Select(editor.Text.Length, 0); editor.SetExperimentalRender(true);
            foreach (var part in new[] { "👩", "🏽", "\u200D", "💻" }) editor.InsertPlainText(part);
            Check("incremental joined emoji is one glyph with exact Unicode and caret", editor.Text == "Prefix 👩🏽‍💻" && Glyphs().Single().Text == "👩🏽‍💻" && editor.SelectionStart == editor.Text.Length);
            editor.Undo();
            Check("Undo of joined suffix retains the incomplete source", editor.Text == "Prefix 👩🏽‍" && !Glyphs().Any());
            editor.Redo();
            Check("Redo restores the joined glyph", editor.Text == "Prefix 👩🏽‍💻" && Glyphs().Single().Text == "👩🏽‍💻");
            EditingCommands.Backspace.Execute(null, editor);
            Check("Backspace deletes the adjacent emoji without phantom text", editor.Text == "Prefix ");
            editor.Undo();
            Check("Undo restores a deleted emoji with its source", editor.Text == "Prefix 👩🏽‍💻");
            editor.Select(7, "👩🏽‍💻".Length); Paste("🦊\nNext");
            Check("selection replacement preserves surrounding text and pasted newline", editor.Text == "Prefix 🦊\nNext");
            EditingCommands.EnterParagraphBreak.Execute(null, editor); editor.InsertPlainText("Tail 👍🏽");
            Check("Enter stays plain text and excludes synthetic paragraph endings", editor.Text == "Prefix 🦊\nNext\r\nTail 👍🏽");
            editor.SelectAll(); ApplicationCommands.Cut.Execute(null, editor);
            Check("Cut copies the exact draft and clears it", copied == "Prefix 🦊\nNext\r\nTail 👍🏽" && editor.Text == "");
            editor.Undo();
            Check("Undo restores a cut draft including emoji and newlines", editor.Text == copied);
            await CheckTextInputAsync(color: false);
            await CheckTextInputAsync(color: true);
        } finally { window.Close(); }
        await SendChecks(directory, check);
        await DelayedAdmissionChecks(directory, check);

        async Task CheckTextInputAsync(bool color)
        {
            editor.Text = "Typed ";
            editor.Select(editor.Text.Length, 0);
            editor.SetExperimentalRender(color);

            var input = new TextComposition(InputManager.Current, editor, "🦊");
            var preview = new TextCompositionEventArgs(Keyboard.PrimaryDevice, input) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
            var typing = new TextCompositionEventArgs(Keyboard.PrimaryDevice, input) { RoutedEvent = TextCompositionManager.TextInputEvent };
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object sender, C.TextChangedEventArgs e) => changed.TrySetResult();

            var elapsed = Stopwatch.StartNew();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            bool timedOut = false;
            editor.TextChanged += OnChanged;
            try {
                // Earlier native windows can leave keyboard focus on a different HWND.
                editor.RaiseEvent(preview);
                editor.RaiseEvent(typing);
                // RichTextBox can defer insertion at Background priority. Let queued edits
                // finish before checking the final document, even on synchronous input.
                await changed.Task.WaitAsync(deadline.Token);
                await editor.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ContextIdle, deadline.Token);
            } catch (OperationCanceledException) when (deadline.IsCancellationRequested) {
                timedOut = true;
            } finally {
                editor.TextChanged -= OnChanged;
            }

            string text = editor.Text;
            int caret = editor.SelectionStart;
            var glyphs = Glyphs().ToArray();
            bool pass = !timedOut && text == "Typed 🦊" && caret == 8 && editor.SelectionLength == 0 &&
                glyphs.Length == 1 && glyphs[0].Text == "🦊" && glyphs[0].IsColor == color;
            string name = $"text input uses the chosen mode: {color} ({text}; {caret}; {glyphs.Length})";
            if (!pass) {
                string details = string.Join(", ", glyphs.Select(g => $"'{g.Text}' color={g.IsColor}"));
                name += $" elapsed={elapsed.ElapsedMilliseconds}ms timedOut={timedOut} handled={typing.Handled}" +
                    $" textChanged={changed.Task.IsCompleted} selectionLength={editor.SelectionLength} glyphs=[{details}]";
            }
            Check(name, pass);
        }
    }
    static async Task SendChecks(string directory, Action<string, bool> check)
    {
        const string chat = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser(); var processes = new Stage3SelfTest.FakeProcesses();
        var store = new SettingsStore(Path.Combine(directory, "composer-settings.json")); store.Save(new() { ConversationId = chat, ExperimentalTextRender = true });
        var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "composer-user")));
        using var controller = ControllerFixture.Create(browser, store,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "composer-services.json")),
            games: new GameSessions(processes, Path.Combine(directory, "composer-games.json")), conversation: conversation);
        await controller.StartAsync(); await controller.AttachAsync(processes.Process);
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        try {
            window.Show(); window.UpdateLayout();
            var editor = MemorySelfTest.Visuals(window).OfType<ComposerText>().Single();
            const string sent = "Literal **text** 🦊\nLine 👩🏽‍💻";
            editor.InsertPlainText(sent); browser.Pause = true;
            var sending = window.SendComposerAsync();
            check("composer: sending clears the draft while preserving exact Unicode payload", editor.Text == "" && browser.LastRequest?.SubmittedText == "[Hoodwin | game=fixture-game] " + sent);
            editor.InsertPlainText("Next 👍🏽\r\n");
            browser.Release.TrySetResult(true); await sending;
            check("composer: response completion preserves the independent next draft", editor.Text == "Next 👍🏽\r\n" && conversation.Draft == editor.Text && browser.Sends == 1);
        } finally { window.Close(); }
    }
    static async Task DelayedAdmissionChecks(string directory, Action<string, bool> check)
    {
        const string chat = "12345678-1234-1234-1234-123456789abc";
        var readStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRead = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var browser = new Stage3SelfTest.FakeBrowser();
        var delayedProfile = TestProfile.Create(Path.Combine(directory, "composer-delayed-user"));
        using var user = new UserConversation(browser, delayedProfile, readImage: file => {
            readStarted.TrySetResult(true);
            return finishRead.Task;
        });
        using var bitmap = new Bitmap(12, 12);
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var image = new ResponseImage("held", "ready", png.ToArray());
        user.Buffer.Add(new("earlier-turn", chat, "Earlier image") { Complete = true, ResponseImages = [image] });
        await user.Buffer.Images.SetLimitAsync(1);
        await user.Buffer.Images.SetLimitAsync(1024 * 1024);
        using var lease = user.Buffer.Images.Acquire(image, () => { });
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        user.Draft = "First text";
        var sending = user.SendAsync(chat, user.Draft, CancellationToken.None, new(Game: "fixture-game"));
        try
        {
            check("composer: text admission clears immediately while media I/O holds trimming",
                user.Draft.Length == 0 && user.Pending?.Text == "First text" && browser.Sends == 0);
            user.Draft = "New text typed during trimming";
        }
        finally { finishRead.TrySetResult(png.ToArray()); }
        await sending;
        check("composer: delayed trimming preserves the next draft and the accepted text",
            user.Draft == "New text typed during trimming" && browser.LastRequest?.SubmittedText == "[Hoodwin | game=fixture-game] First text" && browser.Sends == 1);

        Directory.CreateDirectory(delayedProfile.UserJournal + ".tmp");
        bool failed = false;
        try { await user.SendAsync(chat, user.Draft, CancellationToken.None, new(Game: "fixture-game")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
        check("composer: journal admission failure keeps the editable draft and does not send",
            failed && user.Draft == "New text typed during trimming" && user.Pending == null && browser.Sends == 1);
    }

    static void Save(ComposerText editor, string path)
    {
        editor.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)editor.ActualWidth, (int)editor.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(editor);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
