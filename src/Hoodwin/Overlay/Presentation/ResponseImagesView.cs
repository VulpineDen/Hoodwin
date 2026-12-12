using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using B = System.Windows.Media.Imaging;

internal sealed class ResponseImagesView(double maxHeight) : C.StackPanel
{
    public event Action<ResponseImage>? OpenRequested;
    ResponseImage[] shown = [];
    HistoryImageCache? cache;
    internal void HoldPresentation(bool value) { foreach (var slot in Children.OfType<HistoryImageSlot>()) slot.HoldPresentation(value); }
    protected override W.Size MeasureOverride(W.Size availableSize)
    {
        foreach (var slot in Children.OfType<HistoryImageSlot>()) slot.SetAvailableWidth(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }
    public void Present(ResponseImage[] images, HistoryImageCache manager, string provider)
    {
        if (cache == manager && shown.SequenceEqual(images)) return;
        Clear();
        shown = images.ToArray(); cache = manager;
        foreach (var image in images) {
            var slot = new HistoryImageSlot(image, manager, maxHeight, provider);
            slot.OpenRequested += selected => OpenRequested?.Invoke(selected);
            Children.Add(slot);
        }
    }
    public void Clear()
    {
        foreach (var slot in Children.OfType<HistoryImageSlot>()) slot.Dispose();
        Children.Clear();
        shown = [];
        cache = null;
    }
}

// One lightweight visual per descriptor. Pixels are requested only near the viewport.
internal sealed class HistoryImageSlot : C.Border, IDisposable
{
    static readonly W.Thickness CaptionMargin = new(8, 3, 8, 3);
    static readonly W.Thickness SlotMargin = new(0, 4, 0, 10);

    const int CaptionFontSizeDip = 12;

    internal const int PlaceholderSizeDip = 96;
    const int EstimatedWidthDip = 360;

    readonly ResponseImage image;
    readonly string provider;
    readonly HistoryImageCache cache;
    readonly double maxHeight;
    readonly C.Image pixels = new() { Stretch = M.Stretch.Uniform, StretchDirection = C.StretchDirection.DownOnly };
    readonly C.Image fox = new() { Source = Placeholder, Width = PlaceholderSizeDip, Height = PlaceholderSizeDip, Stretch = M.Stretch.Uniform };
    readonly C.TextBlock caption = new() { TextWrapping = W.TextWrapping.Wrap, TextAlignment = W.TextAlignment.Center, FontSize = CaptionFontSizeDip,
        Foreground = OverlayChrome.SecondaryText, Margin = CaptionMargin };
    readonly C.Button retry = new() { Content = UiLanguage.Get("RetryImage"), HorizontalAlignment = W.HorizontalAlignment.Center, Visibility = W.Visibility.Collapsed };
    readonly C.StackPanel pending = new() { VerticalAlignment = W.VerticalAlignment.Center };
    HistoryImageCache.Lease? lease;
    bool disposed;
    bool holdingPresentation;
    internal void HoldPresentation(bool value) { holdingPresentation = value; if (!value) UpdateViewport(); }
    double availableWidth = EstimatedWidthDip;
    internal static readonly B.BitmapSource Placeholder = LoadPlaceholder();
    internal bool ShowingImage => pixels.Source != null;
    internal bool ShowingPlaceholder => pending.Visibility == W.Visibility.Visible;
    public event Action<ResponseImage>? OpenRequested;
    public HistoryImageSlot(ResponseImage image, HistoryImageCache cache, double maxHeight, string provider)
    {
        const int openImageClickCount = 2;
        const int slotCornerRadiusDip = 8;
        this.image = image; this.cache = cache; this.maxHeight = maxHeight;
        this.provider = provider;
        Margin = SlotMargin; HorizontalAlignment = W.HorizontalAlignment.Center; ClipToBounds = true;
        Background = OverlayChrome.Surface; CornerRadius = new(slotCornerRadiusDip);
        var grid = new C.Grid(); pending.Children.Add(fox); pending.Children.Add(caption); pending.Children.Add(retry);
        grid.Children.Add(pixels); grid.Children.Add(pending); Child = grid;
        retry.Click += (_, _) => lease?.Retry();
        MouseLeftButtonDown += (_, e) => {
            if (e.ClickCount != openImageClickCount || !ShowingImage || disposed || OpenRequested == null) return;
            e.Handled = true; OpenRequested.Invoke(image);
        };
        Loaded += (_, _) => UpdateViewport(); Unloaded += (_, _) => { if (!holdingPresentation) Release(); };
        IsVisibleChanged += (_, _) => UpdateViewport(); LayoutUpdated += OnLayout;
        retry.SetBinding(C.Button.ContentProperty, UiLanguage.Binding("RetryImage"));
        UiLanguage.Current.Changed += Display;
        Display();
    }
    void OnLayout(object? sender, EventArgs e) => UpdateViewport();
    internal void SetAvailableWidth(double width)
    {
        if (double.IsFinite(width) && width > 0) availableWidth = width;
        SizeSlot();
    }
    void SizeSlot()
    {
        const int minimumPlaceholderSizeDip = 12;
        const int captionSpaceDip = 36;
        const int unavailableHeightDip = 34;
        const int estimatedHeightDip = 240;
        const double sizeToleranceDip = 0.5;
        // The parent's measure constraint is available before its first arrange.
        // ActualWidth would resize a new slot again after it has reached the viewport.
        double available = availableWidth;
        if (image.State is not ("ready" or "loading")) {
            Width = available; MinHeight = unavailableHeightDip;
            Height = image.UnavailableReason == null ? unavailableHeightDip : double.NaN;
            fox.Visibility = W.Visibility.Collapsed; return;
        }
        double width = image.PixelWidth > 0 ? image.PixelWidth : EstimatedWidthDip, height = image.PixelHeight > 0 ? image.PixelHeight : estimatedHeightDip;
        double scale = Math.Min(1, Math.Min(available / width, maxHeight / height));
        width *= scale; height *= scale;
        if (Math.Abs(Width - width) > sizeToleranceDip || double.IsNaN(Width)) Width = width;
        if (Math.Abs(Height - height) > sizeToleranceDip || double.IsNaN(Height)) Height = height;
        fox.Width = fox.Height = Math.Max(minimumPlaceholderSizeDip, Math.Min(PlaceholderSizeDip, height - captionSpaceDip));
    }
    bool NearViewport()
    {
        const double preloadViewportFraction = 0.25;
        if (!IsVisible || ActualHeight <= 0) return false;
        W.DependencyObject? ancestor = this;
        while (ancestor != null && ancestor is not C.ScrollViewer) ancestor = M.VisualTreeHelper.GetParent(ancestor);
        if (ancestor is not C.ScrollViewer scroll) return true;
        try {
            var bounds = TransformToAncestor(scroll).TransformBounds(new W.Rect(0, 0, ActualWidth, ActualHeight));
            double height = scroll.ActualHeight;
            return bounds.Bottom >= -height * preloadViewportFraction && bounds.Top <= height * (1 + preloadViewportFraction);
        } catch (InvalidOperationException) { return false; }
    }
    void UpdateViewport()
    {
        if (disposed || holdingPresentation) return;
        SizeSlot();
        if (!NearViewport()) { Release(); return; }
        if (cache.Contains(image) && lease == null) lease = cache.Acquire(image, Display);
        Display();
    }
    void Display()
    {
        if (disposed) return;
        SizeSlot();
        var bitmap = lease?.Bitmap;
        pixels.Source = bitmap;
        pending.Visibility = bitmap == null ? W.Visibility.Visible : W.Visibility.Collapsed;
        caption.Text = lease?.Error ?? (lease?.Waiting == true ? UiLanguage.Get("WaitCache") :
            image.State is "ready" or "loading" ? UiLanguage.Get("LoadingImage") : image.Notice?.Render(image.UnavailableReason) ?? image.UnavailableReason ?? UiLanguage.Format("ChatImageFallback", provider));
        retry.Visibility = lease?.Error != null ? W.Visibility.Visible : W.Visibility.Collapsed;
    }
    void Release()
    {
        pixels.Source = null; lease?.Dispose(); lease = null; pending.Visibility = W.Visibility.Visible;
    }
    public void Dispose() { disposed = true; UiLanguage.Current.Changed -= Display; LayoutUpdated -= OnLayout; Release(); }
    static B.BitmapSource LoadPlaceholder()
    {
        const int placeholderDecodePixels = 192;
        var assembly = typeof(HistoryImageSlot).Assembly;
        using var stream = assembly.GetManifestResourceStream("Hoodwin.Assets.fox-image-placeholder.png")
            ?? throw UiMessage.Resource("MissingFoxImage").AsException(text => new InvalidOperationException(text));
        var bitmap = new B.BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = B.BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = placeholderDecodePixels; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
    }
}
