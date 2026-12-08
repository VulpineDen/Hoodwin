using W = System.Windows;
using I = System.Windows.Input;
using M = System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

// Coordinates are relative to the captured client, in physical source pixels.
internal sealed class RegionDrag(int width, int height)
{
    internal const int MinimumEdgePixels = 4;
    Point? start;
    public bool Finished { get; private set; }
    public Rectangle Selection { get; private set; }
    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, width), Math.Clamp(p.Y, 0, height));
    public void Begin(Point point) { if (!Finished) { start = Clamp(point); Selection = Rectangle.Empty; } }
    public void Move(Point point)
    {
        if (Finished || start is not { } origin) return;
        var end = Clamp(point);
        Selection = Rectangle.FromLTRB(Math.Min(origin.X, end.X), Math.Min(origin.Y, end.Y), Math.Max(origin.X, end.X), Math.Max(origin.Y, end.Y));
    }
    public Rectangle? End(Point point)
    {
        if (Finished || start == null) return null;
        Move(point); Finished = true; start = null;
        return Selection.Width >= MinimumEdgePixels && Selection.Height >= MinimumEdgePixels ? Selection : null;
    }
    public void Cancel() { Finished = true; start = null; Selection = Rectangle.Empty; }
}

internal sealed class RegionSelection : W.Window
{
    internal const int MinDimmingPercent = 0, MaxDimmingPercent = 100, DefaultDimmingPercent = 50;
    static readonly W.Point HintOrigin = new(16, 16);
    static readonly W.Point HintTextOrigin = new(28, 24);

    readonly TaskCompletionSource<Rectangle?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    BitmapSource? bitmap;
    readonly RegionDrag drag;
    readonly Rectangle bounds;
    readonly SelectionSurface surface;
    readonly M.SolidColorBrush dimBrush;
    bool finished;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public Task<Rectangle?> Result => completion.Task;
    public bool ReturnFocus { get; private set; }
    public Rectangle CaptureBounds => bounds;
    public RegionSelection(ImageSelection source, Rectangle bounds, int dimmingPercent)
    {
        this.bounds = bounds;
        dimBrush = new(M.Color.FromArgb((byte)Math.Round(Math.Clamp(dimmingPercent, MinDimmingPercent, MaxDimmingPercent) * (double)byte.MaxValue / 100), 0, 0, 0));
        dimBrush.Freeze();
        using var stream = new MemoryStream(source.Bytes, false);
        var decoded = new BitmapImage(); decoded.BeginInit(); decoded.CacheOption = BitmapCacheOption.OnLoad;
        decoded.StreamSource = stream; decoded.EndInit(); decoded.Freeze(); bitmap = decoded;
        if (decoded.PixelWidth != bounds.Width || decoded.PixelHeight != bounds.Height) throw UiMessage.Resource("CaptureGeometry").AsException(text => new IOException(text));
        drag = new(bounds.Width, bounds.Height);
        surface = new(RenderSelection); Content = surface;
        HorizontalContentAlignment = W.HorizontalAlignment.Stretch; VerticalContentAlignment = W.VerticalAlignment.Stretch;
        SetBinding(TitleProperty, UiLanguage.Binding("RegionTitle")); WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; Background = M.Brushes.Black; Cursor = I.Cursors.Cross;
        Width = bounds.Width; Height = bounds.Height; Left = bounds.Left; Top = bounds.Top;
        SourceInitialized += (_, _) => Native.ExcludeFromTaskSwitcher(Handle);
        PreviewKeyDown += (_, e) => { if (e.Key == I.Key.Escape) { e.Handled = true; Cancel(); } };
        PreviewMouseLeftButtonDown += (_, e) => { if (!finished) { drag.Begin(Pixel(e.GetPosition(this))); CaptureMouse(); Refresh(); } e.Handled = true; };
        PreviewMouseMove += (_, e) => { if (!finished && IsMouseCaptured) { drag.Move(Pixel(e.GetPosition(this))); Refresh(); } };
        PreviewMouseLeftButtonUp += (_, e) => {
            e.Handled = true;
            if (finished) return;
            EndDrag(Pixel(e.GetPosition(this)));
        };
        LostMouseCapture += (_, _) => { if (!finished && !drag.Finished) Cancel(); };
        Deactivated += (_, _) => Cancel();
        UiLanguage.Current.Changed += Refresh;
        Closed += (_, _) => { UiLanguage.Current.Changed -= Refresh; if (!finished) Complete(null, closeWindow: false); };
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
    }
    Point Pixel(W.Point point) => new((int)Math.Round(point.X * bounds.Width / Math.Max(1, ActualWidth)), (int)Math.Round(point.Y * bounds.Height / Math.Max(1, ActualHeight)));
    public void Open()
    {
        Show();
        Native.SetWindowPos(Handle, Native.Topmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0);
        UpdateLayout(); Refresh();
        Activate(); Focus();
        if (Native.GetForegroundWindow() != Handle) Cancel();
    }
    public void Cancel() => Complete(null);
    internal void EndDrag(Point point)
    {
        if (finished) return;
        Complete(drag.End(point));
    }
    void Complete(Rectangle? region, bool closeWindow = true)
    {
        if (finished) return;
        ReturnFocus = Native.GetForegroundWindow() == Handle;
        finished = true;
        drag.Cancel();
        ReleaseMouseCapture();
        bitmap = null;
        if (closeWindow) Close();
        completion.TrySetResult(region);
    }
    internal void Refresh() => surface.InvalidateVisual();
    sealed class SelectionSurface(Action<M.DrawingContext, W.Size> draw) : W.FrameworkElement
    {
        protected override void OnRender(M.DrawingContext dc) => draw(dc, RenderSize);
    }
    void RenderSelection(M.DrawingContext dc, W.Size size)
    {
        const double OutlineThicknessDip = 1, HintFontSizeDip = 16;
        const double HintWidthPaddingDip = 24, HintHeightDip = 40, HintCornerRadiusDip = 6;
        if (bitmap == null) return;
        // The child can render before Window.ActualWidth/Height are published.
        // Its own arranged size is authoritative even for the very first frame.
        var area = new W.Rect(size);
        dc.DrawImage(bitmap, area);
        var r = drag.Selection;
        var selected = new W.Rect(r.X * size.Width / bounds.Width, r.Y * size.Height / bounds.Height, r.Width * size.Width / bounds.Width, r.Height * size.Height / bounds.Height);
        var dim = new M.CombinedGeometry(M.GeometryCombineMode.Exclude, new M.RectangleGeometry(area), new M.RectangleGeometry(selected));
        dc.DrawGeometry(dimBrush, null, dim);
        if (!r.IsEmpty) dc.DrawRectangle(null, new M.Pen(M.Brushes.White, OutlineThicknessDip), selected);
        var text = new M.FormattedText(UiLanguage.Get("RegionDrag"), System.Globalization.CultureInfo.InvariantCulture,
            W.FlowDirection.LeftToRight, new M.Typeface("Segoe UI"), HintFontSizeDip, OverlayChrome.Text, M.VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRoundedRectangle(OverlayChrome.PanelBackground, null,
            new W.Rect(HintOrigin.X, HintOrigin.Y, text.Width + HintWidthPaddingDip, HintHeightDip), HintCornerRadiusDip, HintCornerRadiusDip);
        dc.DrawText(text, HintTextOrigin);
    }
}
