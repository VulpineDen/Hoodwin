using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class CaptionDragChecks
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flag);
    [DllImport("user32.dll")] static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] input, int size);
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] struct InputData {
        [FieldOffset(0)] public Mouse Mouse;
        [FieldOffset(0)] public Key Key;
    }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Key { public ushort Code, Scan; public uint Flags, Time; public nuint Extra; }

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        using var peer = new Form { Text = "Hoodwin caption drag peer", FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual, Bounds = new(area.Left + 20, area.Top + 20, 120, 80) };
        await FixtureForeground.ShowAndActivateAsync(peer);
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Hoodwin.Tests.exe"), "attachment-window") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        try {
            var game = (nint)long.Parse((await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)))!);
            if (Native.ProcessId(game) != process.Id) throw new IOException("Unexpected fixture HWND.");
            Native.SetWindowPos(game, 0, area.Left + 55, area.Top + 45, Math.Min(area.Width - 160, 900),
                Math.Min(area.Height - 150, 670), Native.NoActivate | Native.NoZOrder);
            const string chatId = "12345678-1234-1234-1234-123456789abc";
            var browser = new Stage3SelfTest.FakeBrowser();
            var processes = new Stage3SelfTest.FakeProcesses { Process = new(process.Id, 1, "caption-drag-fixture") };
            var settings = new SettingsStore(Path.Combine(directory, "drag-settings.json"));
            settings.Save(new() { ConversationId = chatId });
            using var conversation = new UserConversation(browser, TestProfile.Create(Path.Combine(directory, "drag-conversation")));
            using var controller = ControllerFixture.Create(browser, settings, conversation: conversation,
                services: new ServiceCoordinator(browser, Path.Combine(directory, "drag-service.json")),
                games: new GameSessions(processes, Path.Combine(directory, "drag-games.json")));
            await controller.StartAsync();
            await controller.AttachAsync(processes.Process);
            controller.SetHotkeys(new(7, (int)Keys.F18), new(7, (int)Keys.F19), false, screenshot: new(7, (int)Keys.F20), region: new(7, (int)Keys.F23));
            using var picture = new Bitmap(100, 64);
            var pixels = ScreenshotEncoding.Encode(picture, "fixture");
            using var owner = new OverlayController(controller, processes, _ => { }, (_, _) => new(pixels), Path.Combine(directory, "drag-capture.jsonl"));
            T Field<T>(string name) => (T)typeof(OverlayController).GetField(name, Fields)!.GetValue(owner)!;
            void Invoke(string name, params object[] args) => typeof(OverlayController).GetMethod(name, Fields)!.Invoke(owner, args);
            var attached = new AttachedWindow(game, processes.Process);
            typeof(OverlayController).GetField("target", Fields)!.SetValue(owner, attached);
            controller.SetOverlay(true);
            var chat = Field<ChatOverlay>("chat");
            var shield = Field<GameInputShield>("inputShield");
            var results = new List<(string Description, bool Pass)>();
            void Record(string description, bool pass) => results.Add(("caption drag: " + description, pass));
            var samples = new List<object>();
            int direction = 1;
            Native.SetForegroundWindow(game);
            await Require(() => Native.GetForegroundWindow() == game, "fixture game foreground");
            Hotkey(game, Keys.F19);
            await Require(() => chat.IsVisible && Native.GetForegroundWindow() == chat.Handle && chat.IsKeyboardFocusWithin, "focused chat from hotkey");
            var composer = (ComposerText)typeof(ChatOverlay).GetField("composer", Fields)!.GetValue(chat)!;
            const string draft = "Keep this draft through native caption dragging";
            composer.Text = draft;
            try {
                await Drag("chat", chat.Handle);
                Record("chat keeps its composer text after release", composer.Text == draft && conversation.Draft == draft);
                var frame = Native.WindowBounds(chat.Handle)!.Value;
                peer.Location = new(frame.Left + 30, frame.Top + 45);
                await FixtureForeground.ShowAndActivateAsync(peer);
                var covered = new Point(peer.Left + 12, peer.Top + 12);
                var exposed = new Point(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2);
                await WaitFor(() => !shield.IsVisible && RootAt(covered) == peer.Handle && RootAt(exposed) == chat.Handle);
                Record("foreground peer covers only its area after the drag", chat.IsVisible && !shield.IsVisible &&
                    Native.GetForegroundWindow() == peer.Handle && RootAt(covered) == peer.Handle && RootAt(exposed) == chat.Handle);
                Native.SetForegroundWindow(game);
                await Require(() => Native.GetForegroundWindow() == game, "return to fixture game");
                Hotkey(game, Keys.F19);
                await WaitFor(() => !chat.IsVisible);
                Record("the first chat hotkey closes the still-open chat", !chat.IsVisible && composer.Text == draft);
                if (chat.IsVisible) owner.CloseChat();

                Hotkey(game, Keys.F20);
                var preview = owner.ImageField<ScreenshotPreview>("preview");
                await Require(() => preview.IsVisible && Native.GetForegroundWindow() == preview.Handle, "focused capture preview");
                var capture = owner.ImageField<ScreenshotDraft>("screenshot");
                await Drag("capture preview", preview.Handle);
                Record("the capture draft is retained", preview.IsVisible && ReferenceEquals(capture, owner.ImageField<ScreenshotDraft>("screenshot")));
                owner.ImageCommand("CancelDraft");

                Hotkey(game, Keys.F19);
                await Require(() => chat.IsVisible && Native.GetForegroundWindow() == chat.Handle, "reopened chat");
                var image = new ResponseImage("drag-image", "ready", pixels.Bytes);
                var turn = new ChatTurn("drag-turn", chatId, "Fixture image") { Complete = true, ResponseImages = [image] };
                conversation.Buffer.Add(turn);
                conversation.Buffer.Images.Observe(turn);
                Invoke("OpenHistoryImage", turn, image);
                preview = owner.ImageField<ScreenshotPreview>("preview");
                await Require(() => preview.IsVisible && preview.ViewingHistory && Native.GetForegroundWindow() == preview.Handle, "focused history viewer");
                await Drag("history preview", preview.Handle);
                Record("history remains open over the chat with the original draft", preview.IsVisible && preview.ViewingHistory && chat.IsVisible &&
                    composer.Text == draft && conversation.Draft == draft);
            } finally { File.WriteAllText(Path.Combine(directory, "caption-drag.json"), JsonSerializer.Serialize(samples)); }
            foreach (var result in results) check(result.Description, result.Pass);

            async Task Drag(string panelName, nint panel)
            {
                if (Native.GetForegroundWindow() != panel || GetAsyncKeyState((int)Keys.LButton) < 0)
                    throw new IOException("A focused fixture panel and released mouse button are required.");
                var startClient = Native.ClientBounds(game)!.Value;
                var startPanel = Native.WindowBounds(panel)!.Value;
                var outer = Native.WindowBounds(game)!.Value;
                var title = new Point(startClient.Left + startClient.Width / 3, (outer.Top + startClient.Top) / 2);
                static nint Pack(Point p) => (nint)((uint)(ushort)p.X | ((uint)(ushort)p.Y << 16));
                var cursor = Cursor.Position;
                bool pressed = false;
                try {
                    Cursor.Position = title;
                    nint hit = SendMessage(game, 0x84, 0, Pack(title));
                    if (Cursor.Position != title || Native.ProcessId(game) != process.Id || RootAt(title) != game ||
                        hit != 2 || Native.GetForegroundWindow() != panel)
                        throw new IOException($"Caption guard: {panelName} cursor={Cursor.Position} wanted={title}, outer={outer}, client={startClient}, " +
                            $"hit={hit}, windowAt={RootAt(title)}, game={game}, panel={panel}, foreground={Native.GetForegroundWindow()}.");
                    MouseButton(2); pressed = true;
                    await Task.Delay(60);
                    for (int step = 1; step <= 3; step++) {
                        Cursor.Position = new(title.X + step * 18 * direction, title.Y + step * 10 * direction);
                        await Task.Delay(70);
                    }
                    await WaitFor(() => Native.ClientBounds(game)!.Value.Location != startClient.Location);
                    await Task.Delay(300);
                    Sample("while held", true);
                } finally {
                    if (pressed) MouseButton(4);
                    Cursor.Position = cursor;
                }
                await Task.Delay(350);
                Sample("after release", false);
                direction = -direction;

                void Sample(string phase, bool held)
                {
                    var client = Native.ClientBounds(game)!.Value;
                    var expected = startPanel;
                    expected.Offset(client.Left - startClient.Left, client.Top - startClient.Top);
                    var point = new Point(expected.Left + expected.Width / 2, expected.Top + 45);
                    var panelHit = RootAt(point);
                    var shieldPoint = new Point(client.Right - 5, client.Top + 5);
                    var shieldHit = RootAt(shieldPoint);
                    string Role(nint handle) => handle == panel ? "panel" : handle == game ? "game" : handle == shield.Handle ? "shield" :
                        handle == chat.Handle ? "chat" : handle == peer.Handle ? "peer" : "other";
                    bool position = client.Location != startClient.Location && Native.WindowBounds(panel) == expected;
                    bool order = panelHit == panel && shieldHit == shield.Handle && Native.GetForegroundWindow() == game;
                    samples.Add(new { panelName, phase, foreground = Role(Native.GetForegroundWindow()), panelHit = Role(panelHit), shieldHit = Role(shieldHit),
                        held = GetAsyncKeyState((int)Keys.LButton) < 0, position, expected, actual = Native.WindowBounds(panel),
                        game = client, panelVisible = Native.IsWindowVisible(panel), shieldVisible = shield.IsVisible });
                    Record($"{panelName} {phase} moves with game, stays exposed over shield and leaves game focused " +
                        $"(panel={Role(panelHit)}, shield={Role(shieldHit)}, foreground={Role(Native.GetForegroundWindow())}, aligned={position})",
                        position && order && Native.IsWindowVisible(panel) && shield.IsVisible && Native.WindowBounds(shield.Handle) == client &&
                        (GetAsyncKeyState((int)Keys.LButton) < 0) == held);
                }
            }
        } finally {
            if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(2000)) process.Kill(); }
        }
    }

    static nint RootAt(Point point) => GetAncestor(WindowFromPoint(point), 2);
    static void MouseButton(uint flags) => Send([new() { Data = new() { Mouse = new() { Flags = flags } } }]);
    static void Hotkey(nint fixture, Keys key)
    {
        Keys[] keys = [Keys.ControlKey, Keys.Menu, Keys.ShiftKey, key];
        if (Native.GetForegroundWindow() != fixture || keys.Any(k => GetAsyncKeyState((int)k) < 0))
            throw new IOException("The test game must have foreground with released shortcut keys.");
        static Input Stroke(Keys key, uint flags) => new() { Type = 1, Data = new() { Key = new() { Code = (ushort)key, Flags = flags } } };
        Send([.. keys.Select(k => Stroke(k, 0)), .. keys.Reverse().Select(k => Stroke(k, 2))]);
    }
    static void Send(Input[] input)
    {
        if (SendInput((uint)input.Length, input, Marshal.SizeOf<Input>()) != input.Length) throw new IOException("Test input could not be sent.");
    }
    static async Task WaitFor(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 120 && !ready(); attempt++) await Task.Delay(10);
    }
    static async Task Require(Func<bool> ready, string condition)
    {
        await WaitFor(ready);
        if (!ready()) throw new IOException("Missing " + condition + ".");
    }
}
