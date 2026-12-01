using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using I = System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;

internal sealed partial class ChatOverlay : W.Window
{
    static readonly W.Thickness RenderOptionMargin = new(0, 8, 0, 0);
    static readonly W.Thickness HeaderMargin = new(0, 0, 0, 16);
    static readonly W.Thickness StatusMargin = new(0, 12, 0, 10);
    static readonly W.Thickness ComposerPadding = new(10);
    static readonly W.Thickness ComposerActionsMargin = new(0, 10, 0, 0);
    static readonly W.Thickness HistoryRetryMargin = new(8, 0, 0, 0);
    static readonly W.Thickness SwitchLabelGap = new(0, 0, 8, 0);
    static readonly W.CornerRadius SwitchTrackCorners = new(10);
    static readonly W.Thickness SwitchTrackOutline = new(1);
    static readonly W.Thickness SwitchKnobInset = new(2, 0, 2, 0);

    static readonly M.Color StatusColor = M.Color.FromRgb(175, 198, 215);
    static readonly M.Color ComposerBackground = M.Color.FromArgb(235, 37, 45, 60);
    static readonly M.Color ComposerOutline = M.Color.FromRgb(87, 108, 133);
    static readonly M.Color SwitchOutline = M.Color.FromRgb(105, 126, 148);
    static readonly M.Color SwitchOffColor = M.Color.FromRgb(51, 65, 82);
    static readonly M.Color SwitchOnColor = M.Color.FromRgb(50, 125, 185);
    static readonly M.Color SwitchHighlight = M.Color.FromRgb(168, 215, 250);
    static readonly W.Thickness ActionButtonPadding = new W.Thickness(12, 6, 12, 6);
    const int HeaderControlSpacingDip = 12;
    const int OptionFontSizeDip = 13;

    internal const int PanelWidthDip = 620;
    internal const int PanelHeightDip = 660;
    const int DragInsetHorizontalDip = 6;
    const int DragInsetTopDip = 23;
    const int DragInsetBottomDip = 4;

    readonly SetupController controller;
    readonly ChatHistoryView history;
    readonly ComposerText composer = new();
    readonly C.TextBlock status = new();
    readonly C.Button send = new();
    readonly C.Button retry = new();
    readonly C.Button historyRetry = new();
    bool cancelingHeaderDrag;
    bool preparingNativeShow, nativePresentationPending, focusAfterPreparation;
    bool suppressPreviewEnter;
    int presentationVersion;
    bool renderingOptions, refreshingText, textPresentationPending;
    bool experimentalMode;
    internal Func<bool>? RestoreTextPresentationAllowed { get; set; }
    internal Action? BeforeTextPresentationReveal { get; set; }
    readonly C.CheckBox experimentalText = new() { Content = "Experimental Text Render", FontSize = OptionFontSizeDip,
        Foreground = M.Brushes.White, Margin = RenderOptionMargin };
    readonly C.Primitives.Thumb dragHeader = new() { Name = "ChatDragHeader", Cursor = I.Cursors.Arrow, Focusable = false,
        Margin = new W.Thickness(-DragInsetHorizontalDip, -DragInsetTopDip, HeaderControlSpacingDip, -DragInsetBottomDip) };
    readonly C.CheckBox autoScroll = new() { Content = "Auto-scroll", IsChecked = true, FontSize = OptionFontSizeDip,
        VerticalAlignment = W.VerticalAlignment.Center, Foreground = M.Brushes.White, Margin = new W.Thickness(0, 0, HeaderControlSpacingDip, 0),
        ToolTip = "Scroll to the latest content when sending a message or receiving a response." };
    public event Action? CloseRequested;
    public event Action<ChatTurn, ResponseImage>? ImageOpenRequested;
    public void SetImageViewing(bool value) => history.SetImageViewing(value);
    public event Action? HeaderDragStarted;
    public event Action? HeaderDragMoved;
    public event Action<bool>? HeaderDragCompleted;
    public void CancelHeaderDrag()
    {
        cancelingHeaderDrag = true;
        try { if (dragHeader.IsDragging) dragHeader.CancelDrag(); }
        finally { cancelingHeaderDrag = false; }
    }
    public void ShowPlacementError(string message) => status.Text = message;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public ChatOverlay(SetupController controller, Func<IDataObject?>? readClipboard = null)
    {
        this.readClipboard = readClipboard ?? Clipboard.GetDataObject;
        this.controller = controller; history = new(controller);
        experimentalMode = controller.Settings.ExperimentalTextRender;
        history.CopyFailed += message => status.Text = message;
        history.ImageOpenRequested += (turn, image) => ImageOpenRequested?.Invoke(turn, image);
        Title = "GameFox chat"; Width = PanelWidthDip; Height = PanelHeightDip;
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; Background = M.Brushes.Transparent; Topmost = true; ShowInTaskbar = false;
        SourceInitialized += (_, _) => Native.ExcludeFromTaskSwitcher(Handle);
        Foreground = M.Brushes.White; FontFamily = new M.FontFamily("Segoe UI"); FontSize = OverlayChrome.DialogFontSizeDip;
        Resources.Add(typeof(C.Button), OverlayChrome.CreateButtonStyle());
        autoScroll.Style = experimentalText.Style = SwitchStyle();
        var root = new C.Grid { Margin = OverlayChrome.DialogInset };
        foreach (var height in new[] { W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto }) root.RowDefinitions.Add(new() { Height = height });
        var header = new C.DockPanel { Margin = HeaderMargin };
        var close = new C.Button { Content = "Close  ·  Esc", Padding = OverlayChrome.CompactButtonPadding };
        close.Click += (_, _) => CloseRequested?.Invoke(); C.DockPanel.SetDock(close, C.Dock.Right); header.Children.Add(close);
        var dragSurface = new W.FrameworkElementFactory(typeof(C.Border)); dragSurface.SetValue(C.Border.BackgroundProperty, M.Brushes.Transparent);
        dragSurface.SetValue(C.Border.PaddingProperty, new W.Thickness(DragInsetHorizontalDip, DragInsetTopDip, DragInsetHorizontalDip, DragInsetBottomDip));
        const double titleFontSizeDip = 24d;
        var title = new W.FrameworkElementFactory(typeof(C.TextBlock)); title.SetValue(C.TextBlock.TextProperty, "GameFox");
        title.SetValue(C.TextBlock.ForegroundProperty, M.Brushes.White);
        title.SetValue(C.TextBlock.FontSizeProperty, titleFontSizeDip); title.SetValue(C.TextBlock.FontWeightProperty, W.FontWeights.SemiBold);
        dragSurface.AppendChild(title); dragHeader.Template = new C.ControlTemplate(typeof(C.Primitives.Thumb)) { VisualTree = dragSurface };
        header.Children.Add(dragHeader); root.Children.Add(header);
        dragHeader.DragStarted += (_, _) => HeaderDragStarted?.Invoke();
        dragHeader.DragDelta += (_, _) => HeaderDragMoved?.Invoke();
        dragHeader.DragCompleted += (_, e) => {
            // A queued move can observe an already released button before MouseUp is
            // dispatched. Thumb calls that cancellation; an explicit release still drops.
            bool releasedHere = !cancelingHeaderDrag && IsVisible && Native.GetForegroundWindow() == Handle && I.Mouse.LeftButton == I.MouseButtonState.Released;
            HeaderDragCompleted?.Invoke(e.Canceled && !releasedHere);
        };
        IsVisibleChanged += (_, _) => {
            if (!IsVisible) {
                CancelHeaderDrag(); presentationVersion++;
                M.CompositionTarget.Rendering -= FinishInitialPresentation;
                if (preparingNativeShow && Handle != IntPtr.Zero) Native.RemovePresentationClip(Handle, redraw: false);
                preparingNativeShow = false; focusAfterPreparation = false;
                if (!refreshingText && history.HoldingTextPresentation) history.EndTextPresentation();
            }
        };
        C.Grid.SetRow(history, 1); root.Children.Add(history);
        const int statusFontSizeDip = 12;
        status.TextWrapping = W.TextWrapping.Wrap; status.FontSize = statusFontSizeDip; status.Margin = StatusMargin;
        status.Foreground = new M.SolidColorBrush(StatusColor); C.Grid.SetRow(status, 2); root.Children.Add(status);
        var bottom = new C.StackPanel();
        InitializeAttachment(bottom);
        const int minComposerHeightDip = 78;
        const int maxComposerHeightDip = 145;
        composer.AcceptsReturn = true; composer.MinHeight = minComposerHeightDip; composer.MaxHeight = maxComposerHeightDip;
        composer.VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto; composer.Padding = ComposerPadding;
        composer.Background = new M.SolidColorBrush(ComposerBackground); composer.Foreground = M.Brushes.White;
        composer.CaretBrush = M.Brushes.White; composer.BorderBrush = new M.SolidColorBrush(ComposerOutline);
        composer.TextChanged += (_, _) => { if (controller.Conversation != null) controller.Conversation.Draft = composer.Text; };
        composer.PreviewKeyDown += async (_, e) => {
            if (e.Key == I.Key.V && I.Keyboard.Modifiers == I.ModifierKeys.Control) { e.Handled = TryPasteImage(e.IsRepeat); return; }
            if (ShouldSend(e.Key, I.Keyboard.Modifiers)) { e.Handled = true; if (!e.IsRepeat) await SendComposerAsync(); }
        };
        bottom.Children.Add(composer);
        bottom.Children.Add(experimentalText);
        experimentalText.Checked += (_, _) => SetExperimentalText(); experimentalText.Unchecked += (_, _) => SetExperimentalText();
        var actions = new C.DockPanel { Margin = ComposerActionsMargin, LastChildFill = false };
        C.DockPanel.SetDock(autoScroll, C.Dock.Left); actions.Children.Add(autoScroll);
        autoScroll.Checked += (_, _) => SetAutoScroll(); autoScroll.Unchecked += (_, _) => SetAutoScroll();
        send.Content = "Send  ·  Ctrl+Enter"; send.Padding = ActionButtonPadding; send.Click += async (_, _) => await SendComposerAsync();
        C.DockPanel.SetDock(send, C.Dock.Right); actions.Children.Add(send);
        retry.Content = "Connect"; retry.Padding = ActionButtonPadding; retry.Click += async (_, _) => await RetryComposerAsync();
        actions.Children.Add(retry); bottom.Children.Add(actions); C.Grid.SetRow(bottom, 3); root.Children.Add(bottom);
        historyRetry.Content = "Retry history storage"; historyRetry.Margin = HistoryRetryMargin;
        historyRetry.Click += async (_, _) => { if (controller.Conversation != null) await controller.Conversation.Buffer.TrimAsync(retry: true); Render(); };
        actions.Children.Add(historyRetry);
        Content = new C.Border { CornerRadius = OverlayChrome.DialogCorners, Background = new M.SolidColorBrush(OverlayChrome.PanelBackground),
            BorderBrush = new M.SolidColorBrush(OverlayChrome.PanelBorder), BorderThickness = OverlayChrome.PanelBorderThickness, Child = root };
        PreviewKeyDown += (_, e) => {
            if (suppressPreviewEnter && e.Key == I.Key.Enter) {
                // The initiating key was consumed by preview; ignore its held repeats.
                if (e.IsRepeat) { e.Handled = true; return; }
                suppressPreviewEnter = false;
            }
            if (e.Key != I.Key.Escape) return;
            if (dragHeader.IsDragging) { e.Handled = true; CancelHeaderDrag(); }
            else if (!history.HasOpenTextMenu) { e.Handled = true; CloseRequested?.Invoke(); }
        };
        PreviewKeyUp += (_, e) => { if (suppressPreviewEnter && e.Key == I.Key.Enter) { suppressPreviewEnter = false; e.Handled = true; } };
        controller.Changed += Render;
        controller.TextRenderChanging += history.FinishTextInteraction;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Closed += (_, _) => { attachmentClosed = true; ClearAttachment(); controller.Changed -= Render; controller.TextRenderChanging -= history.FinishTextInteraction; if (controller.Conversation != null) controller.Conversation.Changed -= Render; };
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        Render();
    }
    internal static bool ShouldSend(I.Key key, I.ModifierKeys modifiers) => key == I.Key.Enter && modifiers == I.ModifierKeys.Control;
    internal void SuppressPreviewEnter() => suppressPreviewEnter = true;
    static W.Style SwitchStyle()
    {
        const double switchTrackWidthDip = 36d;
        const double switchTrackHeightDip = 20d;
        const double switchKnobDiameterDip = 14d;
        const double disabledSwitchOpacity = 0.4;
        // Keep native two-state input/automation semantics; replace only the visual template.
        var style = new W.Style(typeof(C.CheckBox));
        style.Setters.Add(new W.Setter(C.Control.CursorProperty, I.Cursors.Hand));
        style.Setters.Add(new W.Setter(C.Control.FocusVisualStyleProperty, null));
        var root = new W.FrameworkElementFactory(typeof(C.StackPanel), "SwitchRoot");
        root.SetValue(C.StackPanel.OrientationProperty, C.Orientation.Horizontal);
        root.SetValue(C.Panel.BackgroundProperty, M.Brushes.Transparent);
        var track = new W.FrameworkElementFactory(typeof(C.Border), "SwitchTrack");
        track.SetValue(W.FrameworkElement.WidthProperty, switchTrackWidthDip); track.SetValue(W.FrameworkElement.HeightProperty, switchTrackHeightDip);
        track.SetValue(W.FrameworkElement.MarginProperty, SwitchLabelGap);
        track.SetValue(C.Border.CornerRadiusProperty, SwitchTrackCorners);
        track.SetValue(C.Border.BorderThicknessProperty, SwitchTrackOutline);
        track.SetValue(C.Border.BorderBrushProperty, new M.SolidColorBrush(SwitchOutline));
        track.SetValue(C.Border.BackgroundProperty, new M.SolidColorBrush(SwitchOffColor));
        var knob = new W.FrameworkElementFactory(typeof(W.Shapes.Ellipse), "SwitchKnob");
        knob.SetValue(W.FrameworkElement.WidthProperty, switchKnobDiameterDip); knob.SetValue(W.FrameworkElement.HeightProperty, switchKnobDiameterDip);
        knob.SetValue(W.FrameworkElement.MarginProperty, SwitchKnobInset);
        knob.SetValue(W.FrameworkElement.HorizontalAlignmentProperty, W.HorizontalAlignment.Left);
        knob.SetValue(W.FrameworkElement.VerticalAlignmentProperty, W.VerticalAlignment.Center);
        knob.SetValue(W.Shapes.Shape.FillProperty, M.Brushes.White);
        track.AppendChild(knob); root.AppendChild(track);
        var label = new W.FrameworkElementFactory(typeof(C.ContentPresenter));
        label.SetValue(C.ContentPresenter.ContentProperty, new W.TemplateBindingExtension(C.ContentControl.ContentProperty));
        label.SetValue(W.FrameworkElement.VerticalAlignmentProperty, W.VerticalAlignment.Center);
        label.SetValue(C.ContentPresenter.RecognizesAccessKeyProperty, true); root.AppendChild(label);
        var template = new C.ControlTemplate(typeof(C.CheckBox)) { VisualTree = root };
        var on = new W.Trigger { Property = C.Primitives.ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new W.Setter(W.FrameworkElement.HorizontalAlignmentProperty, W.HorizontalAlignment.Right, "SwitchKnob"));
        on.Setters.Add(new W.Setter(C.Border.BackgroundProperty, new M.SolidColorBrush(SwitchOnColor), "SwitchTrack"));
        template.Triggers.Add(on);
        foreach (var property in new[] { W.UIElement.IsMouseOverProperty, W.UIElement.IsKeyboardFocusedProperty }) {
            var highlight = new W.Trigger { Property = property, Value = true };
            highlight.Setters.Add(new W.Setter(C.Border.BorderBrushProperty, new M.SolidColorBrush(SwitchHighlight), "SwitchTrack"));
            template.Triggers.Add(highlight);
        }
        var disabled = new W.Trigger { Property = W.UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new W.Setter(W.UIElement.OpacityProperty, disabledSwitchOpacity, "SwitchRoot"));
        disabled.Setters.Add(new W.Setter(C.Control.CursorProperty, I.Cursors.Arrow)); template.Triggers.Add(disabled);
        style.Setters.Add(new W.Setter(C.Control.TemplateProperty, template));
        return style;
    }
    public void FocusComposer()
    {
        if (preparingNativeShow) { focusAfterPreparation = true; return; }
        Activate(); composer.Focus(); I.Keyboard.Focus(composer);
    }
    void FinishInitialPresentation(object? sender, EventArgs e)
    {
        if (textPresentationPending && !history.PrepareTextPresentation()) return;
        history.PrepareInitialPresentation();
        if (history.NeedsInitialPresentation) return;
        M.CompositionTarget.Rendering -= FinishInitialPresentation;
        int version = presentationVersion;
        // Let this composition submit the fresh surface before exposing native pixels.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => {
            if (version != presentationVersion || !IsVisible) return;
            if (textPresentationPending && RestoreTextPresentationAllowed?.Invoke() == false) { Hide(); return; }
            if (textPresentationPending) BeforeTextPresentationReveal?.Invoke();
            bool restoreNativeFocus = textPresentationPending && focusAfterPreparation;
            preparingNativeShow = false; nativePresentationPending = false;
            textPresentationPending = false;
            if (history.HoldingTextPresentation) history.EndTextPresentation();
            Native.RemovePresentationClip(Handle, redraw: true);
            if (focusAfterPreparation) {
                focusAfterPreparation = false;
                if (restoreNativeFocus) Native.SetForegroundWindow(Handle);
                FocusComposer();
            }
        }));
    }
    public new void Show()
    {
        if (!IsVisible && (history.NeedsInitialPresentation || nativePresentationPending)) {
            // A layered HWND retains the last painted bitmap while hidden. Clip it
            // before Show so the previous session cannot flash before WPF repaints.
            var handle = new WindowInteropHelper(this).EnsureHandle();
            Native.ClipUntilPresented(handle, "chat window");
            preparingNativeShow = true; nativePresentationPending = true; presentationVersion++;
            if (!textPresentationPending) history.PrepareInitialPresentation(resume: true);
        }
        base.Show();
        history.PrepareInitialPresentation();
        if (preparingNativeShow) {
            M.CompositionTarget.Rendering -= FinishInitialPresentation;
            M.CompositionTarget.Rendering += FinishInitialPresentation;
        }
    }
    void SetAutoScroll()
    {
        try { controller.SetChatAutoScroll(autoScroll.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            autoScroll.IsChecked = controller.Settings.ChatAutoScrollEnabled;
            status.Text = "Could not save auto-scroll preference. " + ex.Message;
        }
    }
    void SetExperimentalText()
    {
        if (renderingOptions) return;
        try { controller.SetExperimentalTextRender(experimentalText.IsChecked == true); Render(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Render(); status.Text = "Could not save text-render preference. " + ex.Message; }
    }
    void RefreshTextPresentation()
    {
        bool restore = IsVisible && (RestoreTextPresentationAllowed?.Invoke() ?? true);
        bool restoreFocus = IsVisible && (Native.GetForegroundWindow() == Handle || focusAfterPreparation);
        history.BeginTextPresentation(); refreshingText = true;
        try {
            Hide(); history.RebuildTextPresentation();
            textPresentationPending = true; nativePresentationPending = true;
            if (restore) {
                bool activate = ShowActivated; ShowActivated = false;
                try { Show(); if (restoreFocus) focusAfterPreparation = true; }
                finally { ShowActivated = activate; }
            } else history.EndTextPresentation();
        } finally { refreshingText = false; }
    }
    void Render()
    {
        var conversation = controller.Conversation;
        renderingOptions = true;
        experimentalText.IsChecked = controller.Settings.ExperimentalTextRender;
        experimentalText.IsEnabled = controller.CanChangeTextRender;
        renderingOptions = false;
        composer.SetExperimentalRender(controller.Settings.ExperimentalTextRender);
        if (experimentalMode != controller.Settings.ExperimentalTextRender) {
            experimentalMode = controller.Settings.ExperimentalTextRender;
            if (IsLoaded) RefreshTextPresentation();
        }
        autoScroll.IsChecked = controller.Settings.ChatAutoScrollEnabled;
        history.AutoScroll = controller.Settings.ChatAutoScrollEnabled;
        history.Refresh();
        if (composer.Text != conversation?.Draft) composer.Text = conversation?.Draft ?? "";
        if (controller.ConnectionNeedsAttention)
            status.Text = controller.Message;
        else if (conversation?.Waiting is { } waiting && conversation.Pending == null)
            status.Text = waiting.Turn.SubmissionError ?? "Message queued.";
        else if (controller.State != ConnectionState.Ready && controller.Message.Length > 0)
            status.Text = controller.Message;
        else if (conversation?.Pending != null && controller.Busy)
            status.Text = "Receiving response… You can close chat and return later.";
        else
            status.Text = controller.GameReady ? "Ready · " + controller.Games?.Current?.Name + " · Enter inserts a newline" : "Attach to a game to open its chat.";
        if (conversation?.Buffer.BlockingNotice is { } storageNotice) status.Text += "\n" + storageNotice;
        if (conversation?.ArchiveNotice is { } archiveNotice) status.Text += "\n" + archiveNotice + " Open Preferences > Memory to retry.";
        historyRetry.Visibility = conversation?.Buffer.Notice != null ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (conversation?.RestartNotice is { } notice) status.Text += "\n" + notice;
        RenderAttachment();
    }
}

internal class PassiveOverlay : W.Window
{
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    protected PassiveOverlay()
    {
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; Background = M.Brushes.Transparent; Topmost = true; ShowInTaskbar = false; ShowActivated = false;
        IsHitTestVisible = false; Focusable = false;
        SourceInitialized += (_, _) => {
            Native.ExcludeFromTaskSwitcher(Handle);
            Native.SetWindowLong(Handle, Native.ExtendedStyleIndex, Native.GetWindowLong(Handle, Native.ExtendedStyleIndex) | Native.NoActivateStyle | Native.TransparentStyle);
            HwndSource.FromHwnd(Handle)?.AddHook(Hook);
        };
    }
    static IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int ncHitTest = 0x84;
        const int transparentHit = -1;
        if (message == ncHitTest) { handled = true; return new IntPtr(transparentHit); }
        if (message == Native.MouseActivate) { handled = true; return new IntPtr(Native.MouseNoActivate); }
        return IntPtr.Zero;
    }
}

internal sealed class StatusToast : PassiveOverlay
{
    static readonly W.CornerRadius PanelCorners = new(12);
    const int MessageFontSizeDip = 15;

    static readonly M.Color BackgroundColor = M.Color.FromArgb(225, 22, 31, 45);
    static readonly W.Thickness TextInset = new W.Thickness(18, 12, 18, 12);

    internal const int PanelWidthDip = 480;
    internal const int PanelHeightDip = 82;

    readonly C.TextBlock text = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = MessageFontSizeDip, Foreground = M.Brushes.White, Margin = TextInset };
    public StatusToast()
    {
        Width = PanelWidthDip; Height = PanelHeightDip;
        Content = new C.Border { CornerRadius = PanelCorners, Background = new M.SolidColorBrush(BackgroundColor), Child = text };
    }
    public void SetText(string value) => text.Text = value;
}

internal sealed class ResponseToast : PassiveOverlay
{
    static readonly W.CornerRadius PanelCorners = new(14);
    static readonly W.Thickness HeadingMargin = new(0, 0, 0, 10);
    static readonly W.Thickness FooterMargin = new(0, 12, 0, 0);
    const int MessageFontSizeDip = 16;
    const int HeadingFontSizeDip = 13;
    const int FooterFontSizeDip = 12;

    static readonly M.Color FooterColor = M.Color.FromRgb(185, 204, 225);

    const int PanelWidthDip = 440;
    const int HorizontalInsetDip = 20, VerticalInsetDip = 16;
    const int MaxImageHeightDip = 220;
    const int TailToleranceDip = 1;

    (int Right, int Bottom)? anchor;
    [StructLayout(LayoutKind.Sequential)]
    struct WindowPosition
    {
        public IntPtr Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }
    IDisposable? historyPin;
    ChatTurn? pinnedTurn;
    readonly C.StackPanel body = new();
    readonly ResponseImagesView media = new(MaxImageHeightDip);
    readonly RichResponseText text = new(light: true) { FontSize = MessageFontSizeDip, Foreground = M.Brushes.White };
    Action? refreshContent;
    bool contentRefreshQueued;
    readonly C.TextBlock heading = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = HeadingFontSizeDip, FontWeight = W.FontWeights.SemiBold,
        Foreground = new M.SolidColorBrush(OverlayChrome.AssistantColor), Margin = HeadingMargin };
    readonly C.TextBlock footer = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = FooterFontSizeDip,
        Foreground = new M.SolidColorBrush(FooterColor), Margin = FooterMargin };
    readonly C.ScrollViewer scroll;
    public ResponseToast()
    {
        const int initialHeightDip = 140;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle)?.AddHook(AnchorResize);
        text.ContentChanged += QueueContentRefresh;
        text.SizeChanged += (_, _) => QueueContentRefresh();
        IsVisibleChanged += (_, _) => { if (!IsVisible) ReleaseContent(); };
        Closed += (_, _) => ReleaseContent();
        Title = "GameFox response"; Width = PanelWidthDip; Height = initialHeightDip;
        FontFamily = new M.FontFamily("Segoe UI");
        var grid = new C.Grid { Margin = new W.Thickness(HorizontalInsetDip, VerticalInsetDip, HorizontalInsetDip, VerticalInsetDip) };
        grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = new W.GridLength(1, W.GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        grid.Children.Add(heading);
        body.Children.Add(text); body.Children.Add(media);
        scroll = new() { Content = body, VerticalScrollBarVisibility = C.ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled, Focusable = false };
        C.Grid.SetRow(scroll, 1); grid.Children.Add(scroll); C.Grid.SetRow(footer, 2); grid.Children.Add(footer);
        Content = new C.Border { CornerRadius = PanelCorners, Background = new M.SolidColorBrush(OverlayChrome.PanelBackground),
            BorderBrush = new M.SolidColorBrush(OverlayChrome.PanelBorder), BorderThickness = OverlayChrome.PanelBorderThickness, Child = grid };
    }
    public void AnchorBottomRight(int right, int bottom) => anchor = (right, bottom);
    IntPtr AnchorResize(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int windowPositionChanging = 0x46;
        if (message == windowPositionChanging && anchor is { } edge) {
            var position = Marshal.PtrToStructure<WindowPosition>(lParam);
            if ((position.Flags & Native.NoSize) == 0) {
                // WPF can resize after asynchronous rich-text layout, between owner
                // ticks. Anchor the native resize itself, before any frame can expose
                // a taller window at the old top coordinate. Use physical dimensions
                // from this operation to avoid DIP rounding moving the bottom edge.
                position.X = edge.Right - position.Width;
                position.Y = edge.Bottom - position.Height;
                position.Flags &= ~Native.NoMove;
                Marshal.StructureToPtr(position, lParam, false);
            }
        }
        return IntPtr.Zero;
    }
    void QueueContentRefresh()
    {
        if (contentRefreshQueued) return;
        contentRefreshQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => {
            contentRefreshQueued = false; refreshContent?.Invoke();
        }));
    }
    void ReleaseContent() { refreshContent = null; text.ReleaseText(); media.Present([]); historyPin?.Dispose(); historyPin = null; pinnedTurn = null; }
    public void Present(ChatTurn turn, bool receiving, string hotkey, double screenWidth, double screenHeight, string agentName = AgentIdentity.Fallback, HistoryBuffer? buffer = null, bool experimentalTextRender = false)
    {
        if (pinnedTurn != turn) { ReleaseContent(); historyPin = buffer?.Pin(turn); pinnedTurn = turn; }
        refreshContent = null;
        text.SetExperimentalRender(experimentalTextRender);
        text.UpdateText(turn.Response.Length > 0 ? turn.Response : turn.FailureText ?? (turn.ResponseImages.Length > 0 ? "" : turn.SubmissionError ?? "Waiting for " + agentName + "…"), turn.ResponseMarkdown && turn.Response.Length > 0);
        refreshContent = () => Present(turn, receiving, hotkey, screenWidth, screenHeight, agentName, buffer, experimentalTextRender);
        media.Present(turn.ResponseImages, buffer?.Images, turn.ProviderDisplayName);
        heading.Text = turn.Failure != null ? "GameFox · Failed" : agentName + (turn.Complete ? " · response complete" : receiving ? " · receiving response…" : " · response interrupted");
        const int minHeightDip = 120;
        const int maxHeightDip = 480;
        const double maxScreenHeightFraction = 0.55;
        const int screenWidthReserveDip = 48;
        const int horizontalChromeDip = 2 * (HorizontalInsetDip + OverlayChrome.BorderWidthDip);
        const int verticalChromeDip = 2 * (VerticalInsetDip + OverlayChrome.BorderWidthDip);
        Width = Math.Max(1, Math.Min(PanelWidthDip, screenWidth - screenWidthReserveDip));
        var available = new W.Size(Math.Max(1, Width - horizontalChromeDip), double.PositiveInfinity);
        // A child update can invalidate its parent lazily. Measure fresh content,
        // especially when a long previous answer is replaced by a shorter image.
        body.InvalidateMeasure(); body.Measure(available); heading.Measure(available);
        var maxHeight = Math.Max(1, Math.Min(maxHeightDip, screenHeight * maxScreenHeightFraction));
        footer.Text = !turn.Complete && !receiving ? hotkey + " · open chat to recover this response" : hotkey + " · open full chat";
        footer.Measure(available);
        var naturalHeight = body.DesiredSize.Height + heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        if (naturalHeight > maxHeight) {
            footer.Text = "Showing latest content · " + footer.Text; footer.Measure(available);
            naturalHeight = body.DesiredSize.Height + heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        }
        var chromeHeight = heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        // Keep whole text lines visible when the tail exceeds the viewport.
        var cappedHeight = chromeHeight + Math.Max(1, Math.Floor((maxHeight - chromeHeight) / ReadOnlyMessageText.LineHeightDip)) * ReadOnlyMessageText.LineHeightDip;
        Height = Math.Min(maxHeight, Math.Max(minHeightDip, Math.Min(naturalHeight, cappedHeight)));
        scroll.InvalidateMeasure(); UpdateLayout(); scroll.ScrollToEnd(); UpdateLayout();
    }
    internal bool ShowingTail => scroll.VerticalOffset >= scroll.ScrollableHeight - TailToleranceDip;
}
