using W = System.Windows;
using C = System.Windows.Controls;

internal static class PlacementSelfTest
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    public static async Task RunAsync(string directory, Action<string, bool> check)
    {
        if (Environment.GetCommandLineArgs().Contains("--placement-mouse-selftest")) { await NativeDrag(directory, check); return; }
        void Check(string name, bool pass) => check("placement: " + name, pass);
        var area = new Rectangle(-1800, 40, 1600, 1000);
        var center = ChatPlacement.Frame(area, 1, null);
        Check("missing placement centers the default size", center.Size == new Size(620, 660) && center.X == -1310 && center.Y == 210);
        var saved = new ChatPosition(0.8, 0.2);
        Check("invalid coordinates safely use center", ChatPlacement.Frame(area, 1, new(double.NaN, -1)) == center);
        var frame = ChatPlacement.Frame(area, 1, saved);
        var roundTrip = ChatPlacement.FromPoint(area, 1, frame.Location, saved);
        Check("relative position round trips within pixel rounding", Math.Abs(roundTrip.X - saved.X) < 0.002 && Math.Abs(roundTrip.Y - saved.Y) < 0.004);
        Check("offscreen drag clamps to available travel", ChatPlacement.FromPoint(area, 1, new(9000, -9000), saved) == new ChatPosition(1, 0));
        Check("moving an unchanged client across a monitor edge translates the frame exactly",
            ChatPlacement.Frame(new(-500, 40, 1600, 1000), 1, saved) == new Rectangle(frame.X + 1300, frame.Y, frame.Width, frame.Height));
        Check("different resolution and DPI keep the full frame reachable", new[] { 1d, 1.25, 1.5, 2d }.All(scale =>
            new[] { new Rectangle(0, 0, 800, 600), new Rectangle(-2560, -200, 2560, 1400), new Rectangle(1920, 0, 3840, 2100) }
                .All(bounds => bounds.Contains(ChatPlacement.Frame(bounds, scale, saved)))));
        var fitted = ChatPlacement.Frame(new(0, 0, 300, 250), 2, saved);
        Check("constrained axes retain preferred position for later larger screens", ChatPlacement.FromPoint(new(0, 0, 300, 250), 2, fitted.Location, saved) == saved);

        var path = Path.Combine(directory, "placement-settings.json"); var store = new SettingsStore(path);
        Check("old settings retain the centered default", store.Load().ChatPosition == null);
        File.WriteAllText(path, "{\"ChatPosition\":{\"X\":9000,\"Y\":-42}}");
        Check("invalid saved placement does not block startup", store.Load().ChatPosition == null);
        store.Save(new() { ChatPosition = saved });
        using var controller = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store);
        await controller.StartAsync();
        var window = new ChatOverlay(controller) { ShowActivated = false, Left = -2000 };
        (Rectangle Area, double Scale)? context = (area, 1);
        int updates = 0; var placement = new ChatPlacementController(window, controller, () => context, () => updates++);
        try {
            placement.Place(); window.Show(); window.UpdateLayout(); placement.Place();
            Rectangle Bounds() => Native.ClientBounds(window.Handle)!.Value;
            Check("restored position is applied in physical pixels", Bounds() == frame);
            placement.Begin(new(200, 200)); placement.Move(new(120, 250));
            var moved = Bounds(); placement.Place();
            Check("periodic placement preserves an active drag without saving each move", Bounds() == moved && moved != frame && store.Load().ChatPosition == saved);
            placement.End(false);
            var persisted = store.Load().ChatPosition;
            Check("drop saves global placement and updates the surrounding shield", persisted != saved && updates > 0 && ChatPlacement.Frame(area, 1, persisted) == moved);
            window.Hide(); placement.Place(); window.Show(); window.UpdateLayout(); placement.Place();
            Check("hide reopen retains the dropped position", Bounds() == moved);
            using (var restarted = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store)) {
                await restarted.StartAsync(); Check("restart restores placement", restarted.Settings.ChatPosition == persisted);
            }
            placement.Begin(new(200, 200)); placement.Move(new(800, 900)); placement.End(true);
            Check("canceled drag restores saved placement", Bounds() == moved && store.Load().ChatPosition == persisted);
            placement.Begin(new(200, 200)); placement.Move(new(220, 220)); context = (new Rectangle(20, 20, 800, 600), 1.5); placement.Place(); placement.End(false);
            Check("geometry change cancels dragging and clamps without overwriting preference", context.Value.Area.Contains(Bounds()) && store.Load().ChatPosition == persisted);
            var header = MemorySelfTest.Visuals(window).OfType<C.Primitives.Thumb>().Single(t => t.Name == "ChatDragHeader");
            Check("drag region excludes buttons and message controls", !MemorySelfTest.Visuals(header).Any(v => v is C.Button or C.TextBox or C.RichTextBox) && !header.Focusable);
            Check("placement does not create a task-switcher entry", (Native.GetWindowLong(window.Handle, -20) & (0x80 | 0x40000)) == 0x80);
        } finally { window.Close(); }
        await ChatResizeChecks.RunAsync(directory, Check);
        await OwnerIntegration(directory, Check);
    }
    static async Task OwnerIntegration(string directory, Action<string, bool> check)
    {
        var store = new SettingsStore(Path.Combine(directory, "placement-owner-settings.json"));
        store.Save(new() { ConversationId = Stage3SelfTest.Chat });
        var processes = new Stage3SelfTest.FakeProcesses { Process = new(Environment.ProcessId, 1, "placement-fixture") };
        var browser = new Stage3SelfTest.FakeBrowser();
        using var controller = ControllerFixture.Create(browser, store,
            services: new ServiceCoordinator(browser, Path.Combine(directory, "placement-service.json")),
            games: new GameSessions(processes, Path.Combine(directory, "placement-game.json")),
            conversation: new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "placement-user"))));
        await controller.StartAsync();
        if (!await controller.AttachAsync(processes.Process)) throw new InvalidOperationException(controller.Message);
        controller.SetHotkeys(new(7, (int)Keys.F19), new(7, (int)Keys.F20), false);
        using var game = new Form { Text = "Hoodwin placement target fixture", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Location = new(60, 60), Size = new(1000, 780) };
        using var other = new Form { Text = "Hoodwin placement focus fixture", Size = new(200, 100) };
        using var owner = new OverlayController(controller, processes, _ => { });
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, flags)!.GetValue(owner)!;
        void Call(string name, params object[] args) => typeof(OverlayController).GetMethod(name, flags)!.Invoke(owner, args);
        var chat = Field<ChatOverlay>("chat"); var placement = Field<ChatPlacementController>("chatPlacement");
        await FixtureForeground.ShowAndActivateAsync(game);
        typeof(OverlayController).GetField("target", flags)!.SetValue(owner, new AttachedWindow(game.Handle, processes.Process));
        Call("OnHotkey", 2, game.Handle); chat.UpdateLayout();
        placement.Begin(new(200, 200)); placement.Move(new(260, 170)); placement.End(false);
        var dropped = Native.ClientBounds(chat.Handle)!.Value;
        var saved = store.Load().ChatPosition;
        check($"owner keeps moved chat inside the game client (visible={chat.IsVisible}, " +
            $"game foreground={Native.GetForegroundWindow() == game.Handle}, chat foreground={Native.GetForegroundWindow() == chat.Handle})",
            chat.IsVisible && saved != null && Native.ClientBounds(game.Handle)!.Value.Contains(dropped));
        Call("TrackVisibility");
        check("owner timer does not recenter dropped chat", Native.ClientBounds(chat.Handle) == dropped);
        Call("OutsidePanelClicked"); Call("OnHotkey", 2, game.Handle);
        check("outside-click hide and chat hotkey preserve placement", chat.IsVisible && Native.ClientBounds(chat.Handle) == dropped);
        other.Show(); Native.SetForegroundWindow(other.Handle); Call("TrackVisibility");
        bool retained = chat.IsVisible && Native.ClientBounds(chat.Handle) == dropped && Native.GetForegroundWindow() == other.Handle;
        Native.SetForegroundWindow(game.Handle); Call("TrackVisibility");
        check("moving to another window and returning preserves an open chat and its placement", retained && chat.IsVisible && Native.ClientBounds(chat.Handle) == dropped && Native.GetForegroundWindow() == game.Handle);
        controller.SetOverlay(false);
        check("Overlay Off hides moved chat without deleting placement", !chat.IsVisible && store.Load().ChatPosition == saved);
        controller.SetOverlay(true); Call("OnHotkey", 2, game.Handle);
        var fallbackTimer = Field<System.Windows.Forms.Timer>("timer");
        var shield = Field<GameInputShield>("inputShield");
        var foreground = Native.GetForegroundWindow();
        fallbackTimer.Stop();
        game.Bounds = new Rectangle(150, 100, 780, 620);
        var currentClient = Native.ClientBounds(game.Handle)!.Value;
        var expected = ChatPlacement.Frame(currentClient,
            Native.GetDpiForWindow(game.Handle) / (double)Native.DipsPerInch, saved);
        bool Followed() => chat.IsVisible && Native.WindowBounds(chat.Handle) == expected &&
            shield.IsVisible && Native.WindowBounds(shield.Handle) == currentClient;
        for (int attempt = 0; attempt < 50 && !Followed(); attempt++) await Task.Delay(10);
        check("moving and resizing the game updates chat and shield without fallback polling",
            Followed() && expected != dropped && store.Load().ChatPosition == saved && Native.GetForegroundWindow() == foreground);
    }
    static async Task NativeDrag(string directory, Action<string, bool> check)
    {
        var store = new SettingsStore(Path.Combine(directory, "placement-mouse-settings.json"));
        using var controller = ControllerFixture.Create(new Stage3SelfTest.FakeBrowser(), store);
        await controller.StartAsync();
        var window = new ChatOverlay(controller) { Title = "Hoodwin local drag fixture" };
        var area = Screen.PrimaryScreen!.WorkingArea;
        var placement = new ChatPlacementController(window, controller, () => (area, Math.Max(96, Native.GetDpiForWindow(window.Handle)) / 96d), () => { });
        GetCursorPos(out var originalCursor); bool pressed = false;
        try {
            placement.Place(); window.Show(); window.Activate(); Native.SetForegroundWindow(window.Handle); window.UpdateLayout(); placement.Place();
            for (int i = 0; i < 40 && Native.GetForegroundWindow() != window.Handle; i++) await Task.Delay(50);
            void OwnInput() { if (Native.GetForegroundWindow() != window.Handle) throw new InvalidOperationException("Drag fixture lost foreground; no input was sent elsewhere."); }
            OwnInput();
            var header = MemorySelfTest.Visuals(window).OfType<C.Primitives.Thumb>().Single(t => t.Name == "ChatDragHeader");
            var before = Native.ClientBounds(window.Handle)!.Value;
            var start = header.PointToScreen(new W.Point(70, 15));
            SetCursorPos((int)start.X, (int)start.Y); await Task.Delay(60);
            OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); pressed = true; await Task.Delay(60);
            for (int i = 1; i <= 8; i++) {
                OwnInput(); SetCursorPos((int)start.X + i * 12, (int)start.Y - i * 6); await Task.Delay(40);
                placement.Place();
            }
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); pressed = false; await Task.Delay(100);
            var after = Native.ClientBounds(window.Handle)!.Value;
            check("placement native: header drag moves window and saves on release despite periodic placement", after.X - before.X > 50 && before.Y - after.Y > 20 && store.Load().ChatPosition != null);
            var composer = MemorySelfTest.Visuals(window).OfType<ComposerText>().Single(t => t.AcceptsReturn);
            composer.Text = "Select this composer text without moving the window";
            var input = composer.PointToScreen(new W.Point(25, 25));
            OwnInput(); SetCursorPos((int)input.X, (int)input.Y); await Task.Delay(60);
            OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); pressed = true; await Task.Delay(60);
            OwnInput(); SetCursorPos((int)input.X + 100, (int)input.Y); await Task.Delay(80);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); pressed = false; await Task.Delay(60);
            check("placement native: composer selection does not drag chat", Native.ClientBounds(window.Handle) == after && composer.SelectionLength > 0);
            window.Hide(); placement.Place(); window.Show(); window.UpdateLayout(); placement.Place();
            check("placement native: drop survives hide and reopen", Native.ClientBounds(window.Handle) == after);
            var completions = new List<bool>(); window.PlacementDragCompleted += canceled => completions.Add(canceled);
            bool fastStable = true;
            for (int attempt = 0; attempt < 5; attempt++) {
                controller.SetChatPosition(new(1, 0.5)); placement.Place(); window.UpdateLayout(); await Task.Delay(100);
                var right = Native.ClientBounds(window.Handle)!.Value;
                var grab = header.PointToScreen(new W.Point(attempt % 2 == 0 ? 70 : header.ActualWidth - 30, 15));
                OwnInput(); SetCursorPos((int)grab.X, (int)grab.Y); await Task.Delay(60);
                OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); pressed = true; await Task.Delay(40);
                OwnInput(); SetCursorPos((int)grab.X - 450, (int)grab.Y);
                mouse_event(4, 0, 0, 0, UIntPtr.Zero); pressed = false;
                await Task.Delay(150); placement.Place();
                fastStable &= Native.ClientBounds(window.Handle)!.Value.X < right.X - 300 && store.Load().ChatPosition!.X < 0.9;
            }
            File.WriteAllText(Path.Combine(directory, "fast-drag.json"), System.Text.Json.JsonSerializer.Serialize(new { fastStable, completions }));
            check("placement native: fast leftward release from right edge does not snap back", fastStable);
            var beforeCancel = Native.ClientBounds(window.Handle)!.Value;
            var cancelGrab = header.PointToScreen(new W.Point(header.ActualWidth - 30, 15));
            OwnInput(); SetCursorPos((int)cancelGrab.X, (int)cancelGrab.Y); await Task.Delay(60);
            OwnInput(); mouse_event(2, 0, 0, 0, UIntPtr.Zero); pressed = true; await Task.Delay(60);
            OwnInput(); SetCursorPos((int)cancelGrab.X - 100, (int)cancelGrab.Y); await Task.Delay(60);
            window.CancelPlacementDrag();
            mouse_event(4, 0, 0, 0, UIntPtr.Zero); pressed = false; await Task.Delay(60);
            check("placement native: explicit cancellation still restores the original frame", Native.ClientBounds(window.Handle) == beforeCancel);
        } finally {
            if (pressed) mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            window.CancelPlacementDrag(); window.Close(); SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }
}
