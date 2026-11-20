using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using I = System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed class ScreenshotPreview : W.Window
{
    static readonly W.Thickness CorrectionOptionMargin = new(0, 0, 18, 0);
    static readonly W.Thickness LoadingTextMargin = new(16);
    static readonly W.Thickness HeaderMargin = new(0, 0, 0, 12);
    static readonly W.Thickness MetadataMargin = new(0, 12, 0, 14);
    const int MetadataFontSizeDip = 12;
    const int HeadingFontSizeDip = 23;

    static readonly M.Color BackgroundColor = M.Color.FromArgb(242, 17, 23, 34);
    static readonly M.Color OutlineColor = M.Color.FromRgb(83, 108, 140);
    static readonly W.Thickness AttachButtonPadding = new W.Thickness(22, 8, 22, 8);

    internal const int PanelWidthDip = 760;
    internal const int PanelHeightDip = 650;
    const double BytesPerMiB = 1024d * 1024;

    readonly C.Image image = new() { Stretch = M.Stretch.Uniform };
    readonly C.TextBlock status = new() { TextWrapping = W.TextWrapping.Wrap, TextAlignment = W.TextAlignment.Right, FontSize = MetadataFontSizeDip, VerticalAlignment = W.VerticalAlignment.Center };
    readonly C.Button attach = new() { Content = "Attach to chat · Enter", Padding = AttachButtonPadding, HorizontalAlignment = W.HorizontalAlignment.Center };
    readonly C.Button cancel = new() { Content = "Cancel · Esc", Padding = OverlayChrome.CompactButtonPadding };
    readonly C.CheckBox correction = new() { Content = "HDR correction", Foreground = M.Brushes.White, VerticalAlignment = W.VerticalAlignment.Center, Margin = CorrectionOptionMargin };
    readonly C.TextBlock heading = new() { Text = "Screenshot preview", FontSize = HeadingFontSizeDip, FontWeight = W.FontWeights.SemiBold };
    readonly C.TextBlock loading = new() { TextWrapping = W.TextWrapping.Wrap, TextAlignment = W.TextAlignment.Center, Margin = LoadingTextMargin };
    readonly C.Button retry = new() { Content = "Retry image", HorizontalAlignment = W.HorizontalAlignment.Center };
    readonly C.StackPanel pending = new() { VerticalAlignment = W.VerticalAlignment.Center, Visibility = W.Visibility.Collapsed };
    ScreenshotDraft? draft;
    ResponseImage? viewedImage;
    HistoryImageCache.Lease? imageLease;
    public bool ViewingHistory => viewedImage != null;
    bool updatingCorrection;
    bool preparingNativeShow, focusAfterPresentation;
    IntPtr focusOrigin;
    int presentationVersion;
    TimeSpan? preparedFrame;
    string imageSummary = "";
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public event Action? AttachRequested;
    public event Action? CancelRequested;
    public event Action<bool>? CorrectionRequested;
    public ScreenshotPreview()
    {
        const int minImageFrameHeightDip = 40;
        Title = "GameFox screenshot"; Width = PanelWidthDip; Height = PanelHeightDip;
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; Background = M.Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        SourceInitialized += (_, _) => Native.ExcludeFromTaskSwitcher(Handle);
        Foreground = M.Brushes.White; FontFamily = new M.FontFamily("Segoe UI"); FontSize = OverlayChrome.DialogFontSizeDip;
        Resources.Add(typeof(C.Button), OverlayChrome.CreateButtonStyle());
        var root = new C.Grid { Margin = OverlayChrome.DialogInset };
        foreach (var h in new[] { W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto }) root.RowDefinitions.Add(new() { Height = h });
        var header = new C.DockPanel { Margin = HeaderMargin };
        cancel.Click += (_, _) => CancelRequested?.Invoke(); C.DockPanel.SetDock(cancel, C.Dock.Right); header.Children.Add(cancel);
        header.Children.Add(heading); root.Children.Add(header);
        var imageArea = new C.Grid(); imageArea.Children.Add(image);
        pending.Children.Add(new C.Image { Source = HistoryImageSlot.Placeholder, Width = HistoryImageSlot.PlaceholderSizeDip, Height = HistoryImageSlot.PlaceholderSizeDip, Stretch = M.Stretch.Uniform });
        pending.Children.Add(loading); pending.Children.Add(retry); imageArea.Children.Add(pending);
        retry.Click += (_, _) => imageLease?.Retry();
        var imageFrame = new C.Border { Background = M.Brushes.Black, Child = imageArea, MinHeight = minImageFrameHeightDip };
        C.Grid.SetRow(imageFrame, 1); root.Children.Add(imageFrame);
        var technical = new C.Grid { Margin = MetadataMargin };
        technical.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        technical.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        correction.Click += (_, _) => { if (!updatingCorrection) CorrectionRequested?.Invoke(correction.IsChecked == true); };
        technical.Children.Add(correction); C.Grid.SetColumn(status, 1); technical.Children.Add(status);
        C.Grid.SetRow(technical, 2); root.Children.Add(technical);
        attach.Click += (_, _) => AttachRequested?.Invoke(); C.Grid.SetRow(attach, 3); root.Children.Add(attach);
        Content = new C.Border { CornerRadius = OverlayChrome.DialogCorners, Background = new M.SolidColorBrush(BackgroundColor),
            BorderBrush = new M.SolidColorBrush(OutlineColor), BorderThickness = OverlayChrome.PanelBorderThickness, Child = root };
        PreviewKeyDown += (_, e) => {
            // Consume before transferring focus to another window.
            if (e.Key is not (I.Key.Enter or I.Key.Escape)) return;
            e.Handled = true; HandleKey(e.Key, I.Keyboard.Modifiers, e.IsRepeat);
        };
        Closed += (_, _) => SetDraft(null);
        IsVisibleChanged += (_, _) => {
            if (IsVisible) return;
            presentationVersion++; preparingNativeShow = false; focusAfterPresentation = false;
            M.CompositionTarget.Rendering -= PrepareNativeFrame;
        };
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
    }
    public new void Show()
    {
        if (IsVisible || ViewingHistory && image.Source == null) return;
        // A hidden layered HWND retains its painted bitmap even after Image.Source
        // changes. Keep that surface clipped until the current image/fox is submitted.
        var handle = new WindowInteropHelper(this).EnsureHandle();
        Native.ClipUntilPresented(handle, "image preview");
        preparingNativeShow = true; preparedFrame = null; presentationVersion++;
        base.Show(); UpdateLayout();
        M.CompositionTarget.Rendering += PrepareNativeFrame;
    }
    void PrepareNativeFrame(object? sender, EventArgs e)
    {
        var frame = ((M.RenderingEventArgs)e).RenderingTime;
        if (preparedFrame == null) { preparedFrame = frame; return; }
        if (preparedFrame == frame) return;
        M.CompositionTarget.Rendering -= PrepareNativeFrame;
        int version = presentationVersion;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            if (version != presentationVersion || !IsVisible) return;
            Native.RemovePresentationClip(Handle, redraw: true);
            preparingNativeShow = false;
            if (focusAfterPresentation) {
                focusAfterPresentation = false;
                var foreground = Native.GetForegroundWindow();
                if (foreground == focusOrigin || foreground == Handle) FocusActions();
            }
        }));
    }
    internal bool HandleKey(I.Key key, I.ModifierKeys modifiers, bool repeat = false)
    {
        if (key == I.Key.Escape) { if (!repeat) CancelRequested?.Invoke(); return true; }
        if (key != I.Key.Enter) return false;
        if (!ViewingHistory && modifiers == I.ModifierKeys.None && !repeat && attach.IsEnabled) AttachRequested?.Invoke();
        return true;
    }
    public void SetDraft(ScreenshotDraft? value)
    {
        ClearHistoryImage();
        SetViewingMode(false);
        draft = value; image.Source = null; imageSummary = ""; status.Text = "";
        if (value == null) { attach.IsEnabled = correction.IsEnabled = false; return; }
        using var stream = new MemoryStream(value.Image.Bytes, false);
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
        image.Source = bitmap;
        imageSummary = (value.Image.Mime == "image/jpeg" ? "JPEG" : "PNG") + $" · {bitmap.PixelWidth} × {bitmap.PixelHeight} · " +
            (value.Image.Bytes.Length / BytesPerMiB).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MiB" +
            (value.Image.Resized ? " · Reduced resolution to fit the upload limit" : "");
        status.Text = imageSummary;
    }
    public void SetHistoryImage(ResponseImage value, HistoryImageCache cache)
    {
        SetDraft(null);
        viewedImage = value;
        SetViewingMode(true);
        imageLease = cache.Acquire(value, RefreshHistoryImage);
        RefreshHistoryImage();
    }
    public async Task<bool> WaitForHistoryImageAsync()
    {
        var lease = imageLease;
        if (lease == null) return false;
        await lease.Ready;
        return imageLease == lease && lease.Bitmap != null;
    }
    void SetViewingMode(bool viewing)
    {
        Title = viewing ? "GameFox image" : "GameFox screenshot";
        heading.Text = viewing ? "Image preview" : "Screenshot preview";
        cancel.Content = viewing ? "Close · Esc" : "Cancel · Esc";
        attach.Visibility = correction.Visibility = viewing ? W.Visibility.Collapsed : W.Visibility.Visible;
    }
    void RefreshHistoryImage()
    {
        if (viewedImage is not { } selected) return;
        image.Source = imageLease?.Bitmap;
        pending.Visibility = image.Source == null ? W.Visibility.Visible : W.Visibility.Collapsed;
        loading.Text = imageLease?.Error ?? (imageLease?.Waiting == true ? "Waiting for image cache space…" : "Loading image…");
        retry.Visibility = imageLease?.Error != null ? W.Visibility.Visible : W.Visibility.Collapsed;
        // Use the history cache's bounded decoded pixels; never decode a second full-size copy.
        var bytes = selected.Bytes;
        const int previewPngPrefixBytes = 4;
        string format = bytes != null && bytes.Length >= ImageFileSignatures.Png.Length &&
            bytes.AsSpan().StartsWith(ImageFileSignatures.Png[..previewPngPrefixBytes]) ? "PNG" :
            bytes.AsSpan().StartsWith(ImageFileSignatures.Jpeg) ? "JPEG" : "Image";
        long length = bytes?.LongLength ?? selected.EncodedLength;
        status.Text = format + (selected.PixelWidth > 0 ? $" · {selected.PixelWidth} × {selected.PixelHeight}" : "") +
            (length > 0 ? " · " + (length / BytesPerMiB).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MiB" : "");
    }
    void ClearHistoryImage()
    {
        viewedImage = null; image.Source = null;
        imageLease?.Dispose(); imageLease = null;
        pending.Visibility = W.Visibility.Collapsed;
    }
    public void Present(bool canAttach, string message)
    {
        if (ViewingHistory) return;
        attach.IsEnabled = draft != null && canAttach;
        status.Text = imageSummary + (draft != null && !canAttach && message.Length > 0 ? "\n" + message : "");
    }
    public void SetCorrection(bool enabled, bool processing)
    {
        if (ViewingHistory) return;
        updatingCorrection = true; correction.IsChecked = enabled; updatingCorrection = false;
        correction.IsEnabled = !processing && draft?.Source != null;
        if (processing) { attach.IsEnabled = false; status.Text = imageSummary + "\nUpdating screenshot…"; }
    }
    public void FocusActions()
    {
        if (!IsVisible) return;
        if (preparingNativeShow) { focusAfterPresentation = true; focusOrigin = Native.GetForegroundWindow(); return; }
        var action = attach.IsEnabled ? attach : cancel;
        Activate(); action.Focus(); I.Keyboard.Focus(action);
    }
}
