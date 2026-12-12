using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

// Native input is restricted to this visible synthetic window. Clipboard output is
// captured by an injected writer: tests never read or overwrite the user's clipboard.
internal static class SelectionSelfTest
{
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        void Check(string name, bool pass) => check("selection: " + name, pass);
        bool nativeInput = Environment.GetCommandLineArgs().Contains("--selection-mouse-selftest");
        string? copied = null;
        var text = new SelectableHistoryText(value => copied = value) { FontSize = 18, Margin = new W.Thickness(20) };
        const string initial = "Alpha beta gamma\nSecond line with  two spaces\n\nLast line";
        text.UpdateText(initial);
        var window = new W.Window { Title = "Hoodwin local text-selection fixture", Width = 600, Height = 300, Left = 60, Top = 60,
            Topmost = true, ShowInTaskbar = nativeInput, ShowActivated = nativeInput, Content = text, Background = new M.SolidColorBrush(M.Color.FromRgb(17, 23, 34)) };
        if (!nativeInput) window.Left = -2000;
        GetCursorPos(out var cursor);
        bool mouseDown = false, controlDown = false;
        try {
            window.Show(); window.UpdateLayout(); await Task.Delay(100);
            var handle = new WindowInteropHelper(window).Handle;
            if (nativeInput) {
                // The launcher starts the harness hidden; its first WPF Show can inherit
                // STARTUPINFO's hidden state. Show the owned fixture explicitly again.
                if (!Native.IsWindowVisible(handle)) { window.Hide(); window.Show(); await Task.Delay(100); }
                window.Activate(); Native.SetForegroundWindow(handle);
                for (int i = 0; i < 600 && Native.GetForegroundWindow() != handle; i++) await Task.Delay(100);
                text.Focus();
            }
            void OwnInput() { if (Native.GetForegroundWindow() != handle) throw new InvalidOperationException("The local selection fixture did not retain foreground; no input was sent elsewhere."); }
            void Move(int character) {
                OwnInput(); var rect = MessageInlineText.LiteralPosition(text.Document, character).GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
                var point = text.PointToScreen(new W.Point(rect.X + 1, rect.Y + rect.Height / 2));
                SetCursorPos((int)point.X, (int)point.Y);
            }
            if (nativeInput) {
            OwnInput(); Move(6); await Task.Delay(40);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouseDown = true; await Task.Delay(40);
            Move(10); await Task.Delay(70);
            text.UpdateText(initial + "\nStreamed text");
            Check("stream updates defer while mouse selection owns its anchor", text.Text == initial && text.IsMouseCaptureWithin);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); mouseDown = false; await Task.Delay(80);
            } else { text.SelectLiteral(6, 4); text.UpdateText(initial + "\nStreamed text"); }
            var updated = initial + "\nStreamed text";
            Check((nativeInput ? "native mouse drag" : "text selection") + " selects a word and survives the streamed append", text.LiteralSelectionText == "beta" && text.Text == updated);
            if (nativeInput) {
            OwnInput(); keybd_event(0x11, 0, 0, UIntPtr.Zero); controlDown = true;
            keybd_event(0x43, 0, 0, UIntPtr.Zero); keybd_event(0x43, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero); controlDown = false;
            } else ApplicationCommands.Copy.Execute(null, text);
            await Task.Delay(80);
            Check((nativeInput ? "native Ctrl+C" : "Copy command") + " copies only the selected text", copied == "beta");
            if (nativeInput) { Move(7); mouse_event(8, 0, 0, 0, UIntPtr.Zero); mouse_event(16, 0, 0, 0, UIntPtr.Zero); }
            else text.ContextMenu.IsOpen = true;
            await Task.Delay(100);
            Check((nativeInput ? "right click" : "opening the menu") + " exposes a single Copy item without losing selection", text.ContextMenu.IsOpen && text.ContextMenu.Items.Count == 1 && text.LiteralSelectionText == "beta");
            var menu = (C.MenuItem)text.ContextMenu.Items[0]; copied = null;
            Check("the single menu command is enabled for selected text", Equals(menu.Header, "Copy") && menu.Command == ApplicationCommands.Copy && menu.CommandTarget == text && menu.IsEnabled);
            if (nativeInput) {
            var menuPoint = menu.PointToScreen(new W.Point(menu.ActualWidth / 2, menu.ActualHeight / 2));
            if (Native.ProcessId(Native.GetForegroundWindow()) != Environment.ProcessId) throw new InvalidOperationException("Fixture lost foreground before menu click.");
            SetCursorPos((int)menuPoint.X, (int)menuPoint.Y); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); await Task.Delay(100);
            } else { ApplicationCommands.Copy.Execute(null, text); text.ContextMenu.IsOpen = false; }
            await Task.Delay(80);
            Check("clicking the menu copies through the same text-only command", copied == "beta" && !text.ContextMenu.IsOpen);
            text.SelectLiteral(17, initial.Length - 17); var selection = text.LiteralSelectionText;
            ApplicationCommands.Copy.Execute(null, text);
            Check("multiline copy preserves spaces and line breaks without markup", copied == selection && copied.Contains("  ") && copied.Contains('\n') && !copied.Contains("<"));
            text.SelectAll(); text.ContextMenu.IsOpen = true; await Task.Delay(50);
            text.UpdateText(updated + "\nAnother increment");
            Check("open Copy menu keeps a stable text snapshot during streaming (open=" + text.ContextMenu.IsOpen + ")", text.Text == updated);
            text.ContextMenu.IsOpen = false; await Task.Delay(70);
            Check("menu close applies deferred text while preserving the selected range", text.Text.EndsWith("Another increment") && text.LiteralSelectionText == updated);
            Check("message controls reject editing commands and expose no image data", text.IsReadOnly && !text.AllowDrop &&
                !ApplicationCommands.Cut.CanExecute(null, text) && !ApplicationCommands.Paste.CanExecute(null, text));
            text.SelectLiteral(0, 0); copied = null;
            Check("Copy is unavailable with no selection", !ApplicationCommands.Copy.CanExecute(null, text));
            text.SelectLiteral(0, 5); text.UpdateText("Changed prefix");
            Check("a rewritten selected range clears selection instead of copying stale text", text.Selection.IsEmpty);
            text.SelectAll(); text.ReleaseText(); await Task.Delay(30);
            Check("releasing a virtualized row drops text selection and menu", text.Text == "" && text.Selection.IsEmpty && !text.ContextMenu.IsOpen);
        } finally {
            if (mouseDown) mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            if (controlDown) keybd_event(0x11, 0, 2, UIntPtr.Zero);
            window.Close(); if (nativeInput) SetCursorPos(cursor.X, cursor.Y);
        }
        await ChatChecks(directory, Check);
    }
    static async Task ChatChecks(string directory, Action<string, bool> check)
    {
        const string chatId = "12345678-1234-1234-1234-123456789abc";
        var browser = new Stage3SelfTest.FakeBrowser();
        var store = new SettingsStore(Path.Combine(directory, "selection-settings.json")); store.Save(new() { ConversationId = chatId });
        var user = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "selection-user")));
        using var controller = ControllerFixture.Create(browser, store, conversation: user);
        await controller.StartAsync();
        for (int i = 0; i < 50; i++) user.Buffer.Add(new("selection-" + i, chatId, "Question " + i + "\nA second question line") {
            Response = string.Join("\n", Enumerable.Repeat("Response " + i + " with selectable text", 8)), Complete = true });
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        try {
            window.Show(); window.UpdateLayout(); await Task.Delay(100);
            var list = MemorySelfTest.Visuals(window).OfType<ChatHistoryView>().Single();
            var scroll = MemorySelfTest.Visuals(list).OfType<C.ScrollViewer>().First();
            list.ReadTurn(user.History[0]); window.UpdateLayout(); await Task.Delay(80);
            var fields = MemorySelfTest.Visuals(list).OfType<SelectableHistoryText>().ToArray();
            var answers = MemorySelfTest.Visuals(list).OfType<RichResponseText>().ToArray();
            check("both user and assistant message bodies are selectable", fields.Any(t => t.Text == user.History[0].Text) && answers.Any(t => t.Text == user.History[0].Response));
            var selected = answers.First(t => t.Text == user.History[0].Response);
            var start = selected.Document.ContentStart.GetPositionAtOffset(2)!;
            selected.Selection.Select(start, start.GetPositionAtOffset(8)!); var position = scroll.VerticalOffset;
            user.History.Last().Response += "\nNew streamed content"; list.Refresh(); await Task.Delay(80); window.UpdateLayout();
            check("streaming cannot auto-scroll away from selected older text", !selected.Selection.IsEmpty && Math.Abs(scroll.VerticalOffset - position) < 2 && controller.Settings.ChatAutoScrollEnabled);
            selected.Selection.Select(start, start);
            for (int i = 0; i < 100 && scroll.ScrollableHeight - scroll.VerticalOffset >= 3; i++) { await Task.Delay(10); window.UpdateLayout(); }
            check($"clearing selection resumes enabled tail following (gap={scroll.ScrollableHeight - scroll.VerticalOffset}, interaction={list.HasTextInteraction})", scroll.ScrollableHeight - scroll.VerticalOffset < 3);
            controller.SetChatAutoScroll(false); list.ReadTurn(user.History[0]); window.UpdateLayout(); await Task.Delay(50);
            var question = MemorySelfTest.Visuals(list).OfType<SelectableHistoryText>().First(t => t.Text == user.History[0].Text);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            position = scroll.VerticalOffset; question.RaiseEvent(wheel); await Task.Delay(50); window.UpdateLayout();
            check("wheel over selectable text scrolls the outer history", scroll.VerticalOffset > position);
            var bitmap = new M.Imaging.RenderTargetBitmap(620, 660, 96, 96, M.PixelFormats.Pbgra32); bitmap.Render(window);
            var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(directory, "selectable-history.png"))) encoder.Save(file);
            window.Hide();
            check("hiding releases selectable history without touching the composer", !MemorySelfTest.Visuals(list).OfType<SelectableHistoryText>().Any(t => t.Text.Length > 0) && !MemorySelfTest.Visuals(list).OfType<RichResponseText>().Any(t => t.Text.Length > 0) && browser.Sends == 0);
        } finally { window.Close(); }
    }
}
