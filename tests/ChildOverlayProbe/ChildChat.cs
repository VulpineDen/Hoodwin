using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Canvas = System.Windows.Controls.Canvas;
using FontFamily = System.Windows.Media.FontFamily;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

internal static class ChildChat
{
    // The independent observer reads the centers of these opaque squares on screen.
    internal const int MarkerFirstCenterX = 20, MarkerCenterY = 44, MarkerStep = 12, MarkerBitCount = 8;
    internal const int EditorTestX = 120, EditorTestY = 200;
    const int PanelWidth = 480, PanelHeight = 240;
    static readonly TimeSpan StreamInterval = TimeSpan.FromMilliseconds(350);

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetFocus();

    public static void Run(ProbeSession session, nint parent)
    {
        const int child = 0x40000000, visible = 0x10000000, clipSiblings = 0x04000000;
        uint dpi = GetDpiForWindow(parent);
        if (dpi == 0 || GetWindowThreadProcessId(parent, out uint parentPid) == 0 || parentPid == Environment.ProcessId)
            throw new InvalidOperationException("The child requires a live game window in another process.");
        int Pixels(int dip) => (int)Math.Round(dip * dpi / 96.0);
        var parameters = new HwndSourceParameters("GameFox probe child chat", Pixels(PanelWidth), Pixels(PanelHeight))
        {
            ParentWindow = parent,
            WindowStyle = child | visible | clipSiblings,
            TreatAsInputRoot = true
        };
        parameters.SetPosition(Pixels(24), Pixels(140));
        using var stop = new CancellationTokenSource();
        using var host = Process.GetProcessById(checked((int)parentPid));
        using var source = new HwndSource(parameters);
        if (GetParent(source.Handle) != parent)
            throw new InvalidOperationException("The chat was not created as a child of the synthetic game.");

        var dispatcher = Dispatcher.CurrentDispatcher;
        // A forced process exit can bypass the host window's normal close path.
        host.Exited += (_, _) => {
            if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        };
        host.EnableRaisingEvents = true;
        source.Disposed += (_, _) => {
            stop.Cancel();
            if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        };
        source.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) => {
            switch (message)
            {
                case 0x0021: session.Log("native-mouse-activate"); break;
                case 0x0201: session.Log("native-left-down"); break;
                case 0x0007: session.Log("native-focus-in"); break;
                case 0x0008: session.Log("native-focus-out"); break;
            }
            return 0;
        });

        var surface = new Canvas { Background = Brushes.DarkSlateGray, ClipToBounds = true };
        var title = Label("Child chat", 20, Brushes.White);
        title.FontWeight = FontWeights.SemiBold;
        Add(surface, title, 14, 6);
        var marker = new Border[2 + 2 * MarkerBitCount];
        for (int i = 0; i < marker.Length; i++)
        {
            marker[i] = new Border { Width = 10, Height = 10, SnapsToDevicePixels = true };
            Add(surface, marker[i], MarkerFirstCenterX + MarkerStep * i - 5, MarkerCenterY - 5);
        }
        marker[0].Background = Brushes.Magenta;
        marker[1].Background = Brushes.Cyan;
        DrawSequence(marker, 0);

        var stream = Label("Waiting for the first line…", 16, Brushes.White);
        stream.FontFamily = new FontFamily("Consolas");
        Add(surface, stream, 14, 57);
        Add(surface, Label("Draft", 14, Brushes.White), 14, 150);
        var editor = new TextBox
        {
            Width = PanelWidth - 28, Height = 52, FontSize = 17, Padding = new Thickness(7),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        };
        Add(surface, editor, 14, 173);
        surface.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => {
            if (e.ChangedButton == MouseButton.Left && editor.IsMouseOver) session.Log("editor-mouse-down");
        }), true);
        editor.GotKeyboardFocus += (_, _) => session.Log("editor-focus", $"native-child={GetFocus() == source.Handle}");
        editor.LostKeyboardFocus += (_, _) => session.Log("editor-blur");
        editor.TextChanged += (_, _) => session.Log("draft-length", Number(editor.Text.Length));
        source.RootVisual = surface;
        var history = new Queue<string>();
        void Apply(int sequence)
        {
            if (history.Count == 4) history.Dequeue();
            history.Enqueue($"Line {sequence:D5}  ·  synthetic reply");
            stream.Text = string.Join(Environment.NewLine, history);
            DrawSequence(marker, sequence);
            session.Log("applied", Number(sequence));
        }

        session.WriteHandle("child", source.Handle);
        session.Log("child-ready", $"parent={parent} parent-pid={parentPid} dpi={dpi}");
        // The producer keeps ticking while this process's UI thread is blocked by a focus call.
        Task producer = Task.Run(() => Produce(session, dispatcher, Apply, stop.Token));
        try { Dispatcher.Run(); }
        finally {
            stop.Cancel();
            producer.GetAwaiter().GetResult();
        }
    }

    static async Task Produce(ProbeSession session, Dispatcher dispatcher, Action<int> apply, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(StreamInterval);
        int sequence = 0;
        try {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false)) {
                int current = ++sequence;
                session.Log("produced", Number(current));
                if (dispatcher.HasShutdownStarted) break;
                _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => apply(current)));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

    static void DrawSequence(Border[] marker, int sequence)
    {
        for (int bit = 0; bit < MarkerBitCount; bit++)
        {
            bool on = (sequence & (1 << bit)) != 0;
            marker[2 + bit].Background = on ? Brushes.White : Brushes.Black;
            marker[2 + MarkerBitCount + bit].Background = on ? Brushes.Black : Brushes.White;
        }
    }

    static TextBlock Label(string text, double fontSize, Brush foreground) =>
        new() { Text = text, FontSize = fontSize, Foreground = foreground };

    static void Add(Canvas surface, UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        surface.Children.Add(element);
    }
}
