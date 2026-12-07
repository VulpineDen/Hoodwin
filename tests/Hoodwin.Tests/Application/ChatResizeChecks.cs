using W = System.Windows;
using C = System.Windows.Controls;
using P = System.Windows.Controls.Primitives;

internal static class ChatResizeChecks
{
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var path = Path.Combine(directory, "resize-settings.json");
        var store = new SettingsStore(path);
        File.WriteAllText(path, """{"ChatPosition":{"X":0.23,"Y":0.15}}""");
        check("old profiles keep their position and use the original 660 DIP height",
            store.Load() is { ChatHeightDip: 660, ChatPosition.X: 0.23, ChatPosition.Y: 0.15 });
        File.WriteAllText(path, """{"ChatHeightDip":-18}""");
        check("a malformed height below the minimum recovers on load", store.Load().ChatHeightDip == 660);
        check("the 660 DIP minimum takes priority over vertical padding whenever it fits",
            ChatPlacement.Frame(new(0, 0, 1000, 670), 1, null).Height == 660 &&
            ChatPlacement.Frame(new(0, 0, 1400, 980), 1.5, null).Height == 980);
        var originalPosition = new ChatPosition(0.23, 0.15);
        store.Save(new() { ChatPosition = originalPosition });
        using var controller = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store);
        await controller.StartAsync();
        var area = new Rectangle(80, 60, 1400, 1100);
        var context = (Area: area, Scale: 1d);
        var window = new ChatOverlay(controller) { ShowActivated = false };
        var placement = new ChatPlacementController(window, controller, () => context, () => { });
        Rectangle Bounds() => Native.WindowBounds(window.Handle)!.Value;
        try {
            placement.Place(); window.Show(); placement.Place(); window.UpdateLayout();
            var visuals = MemorySelfTest.Visuals(window).ToArray();
            var grip = visuals.OfType<P.Thumb>().Single(t => t.Name == "ChatHeightGrip");
            bool CanGrab()
            {
                var middle = grip.TranslatePoint(new(grip.ActualWidth / 2, grip.ActualHeight / 2), window);
                return window.InputHitTest(middle) is W.DependencyObject hit && (hit == grip || grip.IsAncestorOf(hit));
            }
            var history = visuals.OfType<ChatHistoryView>().Single();
            var root = (C.Grid)System.Windows.Media.VisualTreeHelper.GetParent(history);
            var header = root.Children.OfType<C.DockPanel>().Single();
            var fixedControls = root.Children.OfType<W.FrameworkElement>().Where(e => C.Grid.GetRow(e) >= 2)
                .Concat(visuals.OfType<C.Control>().Where(c => c.IsVisible && c is C.Button or C.CheckBox or ComposerText)).Distinct().ToArray();
            (W.Size Size, double Left, double Edge) Measure(W.FrameworkElement control)
            {
                var location = control.TranslatePoint(new(), window);
                bool atTop = control == header || header.IsAncestorOf(control);
                return (control.RenderSize, location.X, atTop ? location.Y : window.ActualHeight - location.Y - control.ActualHeight);
            }
            var initial = Bounds();
            var before = fixedControls.Append(header).ToDictionary(control => control, Measure);
            var historyHeight = history.ActualHeight;
            var oldHeight = window.ActualHeight;
            check("the bottom grip is hit-testable and uses the vertical resize cursor",
                CanGrab() && grip.Cursor == System.Windows.Input.Cursors.SizeNS);
            var cursor = Cursor.Position;
            grip.RaiseEvent(new P.DragStartedEventArgs(0, 0) { RoutedEvent = P.Thumb.DragStartedEvent });
            placement.Move(new(cursor.X + 80, cursor.Y + 120)); placement.Place(); window.UpdateLayout();
            var taller = Bounds();
            check("bottom grip grows vertically with fixed top, left and width; tracking keeps the live size",
                taller.Location == initial.Location && taller.Width == initial.Width && taller.Height == initial.Height + 120 &&
                store.Load().ChatHeightDip == 660 && !grip.Focusable);
            check("only the history viewport grows; header, status, composer, switches and actions keep their sizes and edge offsets",
                Math.Abs(history.ActualHeight - historyHeight - (window.ActualHeight - oldHeight)) < 1 &&
                before.All(pair => { var after = Measure(pair.Key); return after.Size == pair.Value.Size &&
                    Math.Abs(after.Left - pair.Value.Left) < 1 && Math.Abs(after.Edge - pair.Value.Edge) < 1; }));
            placement.End(false);
            var saved = store.Load();
            check("one drop persists the height and matching relative position together",
                saved.ChatHeightDip == 780 && saved.ChatPosition?.X == originalPosition.X &&
                ChatPlacement.Frame(area, 1, saved.ChatPosition, saved.ChatHeightDip) == taller);
            window.Hide(); window.Show(); placement.Place(); window.UpdateLayout();
            check("reopening restores the resized frame", Bounds() == taller);
            using (var restarted = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store)) {
                await restarted.StartAsync();
                check("a new controller restores the chosen height and position",
                    restarted.Settings.ChatHeightDip == 780 && restarted.Settings.ChatPosition == saved.ChatPosition);
            }
            placement.Begin(cursor, resizing: true); placement.Move(new(cursor.X, cursor.Y - 2000));
            check("dragging upward stops at the nominal minimum and keeps the top fixed", Bounds().Height == 660 && Bounds().Top == taller.Top);
            placement.End(true);
            check("cancelling restores the previous size and position", Bounds() == taller && store.Load().ChatHeightDip == 780);
            placement.Begin(cursor, resizing: true); placement.Move(new(cursor.X, cursor.Y + 2000));
            check("dragging downward stops at the client margin", Bounds().Bottom == area.Bottom - 16 && Bounds().Top == taller.Top);
            context = (new Rectangle(10, 10, 720, 210), 1.25);
            placement.Place(); window.UpdateLayout();
            var small = Bounds();
            var gripBottom = grip.TranslatePoint(new(0, grip.ActualHeight), window).Y;
            check("a small client cancels the gesture and keeps the grip inside the window",
                context.Area.Contains(small) && small.Height < 660 && gripBottom <= window.ActualHeight &&
                gripBottom >= grip.ActualHeight && CanGrab() && store.Load().ChatHeightDip == 780);
            placement.Begin(cursor, resizing: true); placement.Move(new(cursor.X, cursor.Y - 90)); placement.End(false);
            context = (area, 1); placement.Place();
            check("returning from a constrained client restores the preferred frame even after a blocked drag",
                Bounds() == taller && store.Load().ChatPosition == saved.ChatPosition && store.Load().ChatHeightDip == 780);
            context = (new Rectangle(-2400, -50, 2300, 1600), 1.5); placement.Place();
            check("preferred height and width scale with game DPI", Bounds().Height == 1170 && Bounds().Width == 930);
            var highDpi = Bounds();
            placement.Begin(cursor); placement.Move(new(cursor.X + 20, cursor.Y + 30)); placement.End(false);
            check("header dragging preserves the resized frame at a different DPI",
                Bounds().Size == highDpi.Size && Bounds().Top == highDpi.Top + 30 && store.Load().ChatHeightDip == 780);
        } finally { window.Close(); }
    }
}
