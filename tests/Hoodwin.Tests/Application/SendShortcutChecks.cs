using System.Reflection;
using System.Runtime.InteropServices;
using Hoodwin.Desktop;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using W = System.Windows;

internal static class SendShortcutChecks
{
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    static readonly MethodInfo SetRepeat = typeof(I.KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!;

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        const string label = "Use Ctrl+Enter to send";
        const string draft = "Keep this draft";
        var path = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(path);
        check("send shortcut: a new profile defaults to Enter", !store.Load().UseCtrlEnterToSend);
        File.WriteAllText(path, $$"""{"ConversationId":"{{chatId}}"}""");
        check("send shortcut: a settings file predating the preference defaults to Enter", !store.Load().UseCtrlEnterToSend);

        var browser = new Stage3SelfTest.FakeBrowser();
        var processes = new Stage3SelfTest.FakeProcesses();
        using var conversation = new UserConversation(browser, TestProfile.Create(directory));
        using var controller = ControllerFixture.Create(browser, store, conversation: conversation,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "games.json")));
        await controller.StartAsync();
        await controller.AttachAsync(processes.Process);
        using var preferencesShortcuts = new OverlayHotkeys();
        var preferences = new PreferencesView(controller, () => { }, preferencesShortcuts);
        var chat = new ChatOverlay(controller) { Left = -2000, ShowActivated = false };
        var preview = new ScreenshotPreview { Left = -2000, ShowActivated = false };
        try {
            chat.Show();
            chat.UpdateLayout();
            var editor = MemorySelfTest.Visuals(chat).OfType<ComposerText>().Single();
            var send = MemorySelfTest.Visuals(chat).OfType<C.Button>().Single(button => button.Content?.ToString()?.StartsWith("Send ") == true);
            var option = preferences.CtrlEnterToSend;
            check("send shortcut: Preferences exposes the option with its accessible name and it starts off",
                Equals(option.Content, label) && W.Automation.AutomationProperties.GetName(option) == label && option.IsChecked == false);

            using var bitmap = new Bitmap(24, 16);
            using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.SteelBlue);
            var image = ScreenshotEncoding.Encode(bitmap, "fixture");
            var attached = new AttachedWindow(IntPtr.Zero, processes.Process);
            int attachedByEnter = 0;
            preview.AttachRequested += fromEnter => {
                if (chat.AttachScreenshot(image, chatId, controller.Games!.Current!.ContextKey, fromEnter) && fromEnter) attachedByEnter++;
                preview.Hide();
            };

            foreach (bool ctrlMode in new[] { false, true }) {
                option.IsChecked = ctrlMode;
                var mode = ctrlMode ? "Ctrl+Enter" : "Enter";
                var sendModifiers = ctrlMode ? I.ModifierKeys.Control : I.ModifierKeys.None;
                var lineModifiers = ctrlMode ? I.ModifierKeys.None : I.ModifierKeys.Shift;
                int sends = browser.Sends, attachments = attachedByEnter;
                check($"{mode}: the saved preference and live Send hint agree",
                    store.Load().UseCtrlEnterToSend == ctrlMode && Equals(send.Content, "Send  ·  " + mode));
                editor.Text = draft;
                editor.Select(draft.Length, 0);
                Press(editor, lineModifiers);
                check($"{mode}: the newline gesture edits the composer without sending", editor.Text == draft + "\r\n" && browser.Sends == sends);
                if (ctrlMode) {
                    Press(editor, I.ModifierKeys.Shift);
                    check("Ctrl+Enter: Shift+Enter also inserts a newline", editor.Text == draft + "\r\n\r\n" && browser.Sends == sends);
                } else {
                    Press(editor, I.ModifierKeys.Control);
                    check("Enter: Ctrl+Enter leaves the draft unchanged", editor.Text == draft + "\r\n" && browser.Sends == sends);
                }

                editor.Text = draft;
                controller.SetPreparingComposerImage(true);
                Press(editor, sendModifiers);
                check($"{mode}: shortcut and button share the blocked send state",
                    !send.IsEnabled && editor.Text == draft && browser.Sends == sends);
                controller.SetPreparingComposerImage(false);

                preview.SetDraft(new ScreenshotDraft(image, chatId, attached));
                preview.Present(true, "");
                preview.Show();
                preview.HandleKey(I.Key.Enter, I.ModifierKeys.Control);
                preview.HandleKey(I.Key.Enter, I.ModifierKeys.Shift);
                preview.HandleKey(I.Key.Enter, I.ModifierKeys.None, repeat: true);
                check($"{mode}: preview ignores modified and repeated Enter", preview.IsVisible && attachedByEnter == attachments && browser.Sends == sends);
                preview.HandleKey(I.Key.Enter, I.ModifierKeys.None);
                const int keyDown = 0x0100, enterScanCode = 0x001C0000, previouslyPressed = 1 << 30;
                SendMessage(chat.Handle, keyDown, new IntPtr((int)Keys.Enter), new IntPtr(previouslyPressed | enterScanCode | 1));
                Press(editor, I.ModifierKeys.None, repeat: true);
                Press(editor, I.ModifierKeys.Control, repeat: true);
                var release = Event(editor, I.ModifierKeys.None, I.Keyboard.PreviewKeyUpEvent);
                editor.RaiseEvent(release);
                check($"{mode}: preview Enter attaches once and its held repeats and release preserve the draft",
                    !preview.IsVisible && attachedByEnter == attachments + 1 && release.Handled &&
                    editor.Text == draft && browser.Sends == sends && conversation.Pending == null);
                check($"{mode}: the next deliberate shortcut is handled", Press(editor, sendModifiers));
                for (int attempt = 0; attempt < 75 && (browser.Sends == sends || controller.Busy); attempt++) await Task.Delay(20);
                check($"{mode}: the next deliberate shortcut sends the pending attachment exactly once",
                    browser.Sends == sends + 1 && browser.LastRequest?.SubmittedText.EndsWith(draft) == true &&
                    browser.LastRequest?.ImageName != null && editor.Text.Length == 0);
                editor.Text = "Next draft";
                Press(editor, sendModifiers, repeat: true);
                check($"{mode}: a repeated send key preserves the next draft", editor.Text == "Next draft" && browser.Sends == sends + 1);
            }

            using var restarted = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), new SettingsStore(path));
            await restarted.StartAsync();
            check("send shortcut: a restarted controller loads the chosen mode", restarted.Settings.UseCtrlEnterToSend);
        } finally { preview.Close(); chat.Close(); preferences.Release(); }
    }

    static I.KeyEventArgs Event(W.FrameworkElement target, I.ModifierKeys modifiers, W.RoutedEvent routedEvent) =>
        new(new ModifierKeyboard(modifiers), W.PresentationSource.FromVisual(target), 0, I.Key.Enter) { RoutedEvent = routedEvent };

    static bool Press(ComposerText editor, I.ModifierKeys modifiers, bool repeat = false)
    {
        var preview = Event(editor, modifiers, I.Keyboard.PreviewKeyDownEvent);
        if (repeat) SetRepeat.Invoke(preview, [true]);
        editor.RaiseEvent(preview);
        if (!preview.Handled) editor.RaiseEvent(Event(editor, modifiers, I.Keyboard.KeyDownEvent));
        return preview.Handled;
    }

    sealed class ModifierKeyboard(I.ModifierKeys modifiers) : I.KeyboardDevice(I.InputManager.Current)
    {
        protected override I.KeyStates GetKeyStatesFromSystem(I.Key key)
        {
            var modifier = key switch {
                I.Key.LeftCtrl => I.ModifierKeys.Control, I.Key.LeftShift => I.ModifierKeys.Shift,
                _ => I.ModifierKeys.None
            };
            return (modifiers & modifier) != 0 ? I.KeyStates.Down : I.KeyStates.None;
        }
    }
}
