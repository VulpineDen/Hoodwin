using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using I = System.Windows.Input;
using System.Windows.Interop;
using System.Runtime.InteropServices;

internal sealed partial class ChatOverlay : W.Window
{
    static readonly TimeSpan RestartNoticeDuration = TimeSpan.FromSeconds(12);
    readonly System.Windows.Threading.DispatcherTimer restartNoticeTimer = new() { Interval = RestartNoticeDuration };
    static readonly W.Thickness RenderOptionMargin = new(0, 8, 0, 0);
    static readonly W.Thickness StatusMargin = new(0, 12, 0, 10);
    static readonly W.Thickness ComposerPadding = new(10);
    static readonly W.Thickness ComposerActionsMargin = new(0, 10, 0, 0);
    static readonly W.Thickness HistoryRetryMargin = new(8, 0, 0, 0);

    static readonly W.Thickness ActionButtonPadding = new W.Thickness(12, 6, 12, 6);
    const int HeaderControlSpacingDip = 12;
    const int OptionFontSizeDip = 13;

    internal const int PanelWidthDip = 620;
    const int DragInsetHorizontalDip = 6;
    const int DragInsetTopDip = 23;
    const int DragInsetBottomDip = 4;

    readonly SetupController controller;
    readonly ChatHistoryView history;
    readonly ChatPanelBackground chatBackground;
    readonly ComposerText composer = new();
    readonly C.TextBlock status = new();
    readonly C.Button send = new();
    readonly C.Button retry = new();
    readonly C.Button historyRetry = new();
    bool cancelingPlacementDrag;
    bool preparingNativeShow, nativePresentationPending, focusAfterPreparation;
    bool suppressPreviewEnter;
    int presentationVersion;
    bool renderingOptions, refreshingText, textPresentationPending;
    bool experimentalMode;
    internal Func<bool>? RestoreTextPresentationAllowed { get; set; }
    internal Action? BeforeNativeReveal { get; set; }
    internal Func<bool>? MayFocusAfterPresentation { get; set; }
    readonly C.CheckBox experimentalText = new() { Content = UiLanguage.Get("ColourEmoji"), FontSize = OptionFontSizeDip,
        Margin = RenderOptionMargin };
    readonly C.Primitives.Thumb dragHeader = new() { Name = "ChatDragHeader", Cursor = I.Cursors.Arrow, Focusable = false,
        Margin = new W.Thickness(-DragInsetHorizontalDip, -DragInsetTopDip, HeaderControlSpacingDip, -DragInsetBottomDip) };
    readonly C.Primitives.Thumb heightGrip = new() { Name = "ChatHeightGrip", Focusable = false,
        Cursor = I.Cursors.SizeNS, VerticalAlignment = W.VerticalAlignment.Bottom };
    readonly C.CheckBox autoScroll = new() { Content = UiLanguage.Get("AutoScroll"), IsChecked = true, FontSize = OptionFontSizeDip,
        VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(0, 0, HeaderControlSpacingDip, 0) };
    public event Action? CloseRequested;
    public event Action<ChatTurn, ResponseImage>? ImageOpenRequested;
    public void SetImageViewing(bool value) => history.SetImageViewing(value);
    public event Action<bool>? PlacementDragStarted;
    public event Action? PlacementDragMoved;
    public event Action<bool>? PlacementDragCompleted;
    public void CancelPlacementDrag()
    {
        cancelingPlacementDrag = true;
        try {
            if (dragHeader.IsDragging) dragHeader.CancelDrag();
            if (heightGrip.IsDragging) heightGrip.CancelDrag();
        }
        finally { cancelingPlacementDrag = false; }
    }

    void BindPlacementDrag(C.Primitives.Thumb thumb, bool resizing)
    {
        thumb.DragStarted += (_, _) => PlacementDragStarted?.Invoke(resizing);
        thumb.DragDelta += (_, _) => PlacementDragMoved?.Invoke();
        thumb.DragCompleted += (_, e) => {
            // Thumb can report cancellation when an already released button is observed before MouseUp.
            bool releasedHere = !cancelingPlacementDrag && IsVisible && Native.GetForegroundWindow() == Handle && I.Mouse.LeftButton == I.MouseButtonState.Released;
            PlacementDragCompleted?.Invoke(e.Canceled && !releasedHere);
        };
    }
    public void ShowPlacementError(string message) => status.Text = message;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public ChatOverlay(SetupController controller, Func<W.IDataObject?>? readClipboard = null)
    {
        this.readClipboard = readClipboard ?? W.Clipboard.GetDataObject;
        composer.PasteImage = selected => TryPasteImage(() => selected);
        this.controller = controller; history = new(controller);
        chatBackground = new(history, composer);
        experimentalMode = controller.Settings.ExperimentalTextRender;
        history.CopyFailed += message => status.Text = message;
        history.ImageOpenRequested += (turn, image) => ImageOpenRequested?.Invoke(turn, image);
        Width = PanelWidthDip; Height = ChatPlacement.MinimumHeightDip;
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; Background = M.Brushes.Transparent; ShowInTaskbar = false;
        SourceInitialized += (_, _) => {
            Native.ExcludeFromTaskSwitcher(Handle);
            HwndSource.FromHwnd(Handle)?.AddHook(GuardTransferredEnter);
        };
        Foreground = OverlayChrome.Text; FontFamily = new M.FontFamily("Segoe UI"); FontSize = OverlayChrome.DialogFontSizeDip;
        Resources.MergedDictionaries.Add(OverlayChrome.ControlStyles());
        send.Style = (W.Style)FindResource("ChatSendButton");
        autoScroll.Style = experimentalText.Style = (W.Style)FindResource("ChatSwitch");
        var root = new C.Grid { Margin = OverlayChrome.DialogInset };
        foreach (var height in new[] { W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto }) root.RowDefinitions.Add(new() { Height = height });
        var header = new C.DockPanel { Margin = OverlayChrome.HeaderMargin };
        var close = new C.Button { Padding = OverlayChrome.CompactButtonPadding,
            Style = (W.Style)FindResource("OverlayDismissButton") };
        void LocalizeControls()
        {
            Title = UiLanguage.Get("ChatTitle");
            close.Content = UiLanguage.Get("Close") + "  ·  Esc";
            historyRetry.Content = UiLanguage.Get("RetryStorage");
            experimentalText.Content = UiLanguage.Get("ColourEmoji");
            autoScroll.Content = UiLanguage.Get("AutoScroll");
            autoScroll.ToolTip = UiLanguage.Get("AutoScrollHelp");
            removeAttachment.ToolTip = UiLanguage.Get("RemoveImage");
            heightGrip.ToolTip = UiLanguage.Get("ResizeChat");
        }
        LocalizeControls();
        UiLanguage.Current.Changed += LocalizeControls;
        Closed += (_, _) => UiLanguage.Current.Changed -= LocalizeControls;
        close.Click += (_, _) => CloseRequested?.Invoke(); C.DockPanel.SetDock(close, C.Dock.Right); header.Children.Add(close);
        var dragSurface = new W.FrameworkElementFactory(typeof(C.Border)); dragSurface.SetValue(C.Border.BackgroundProperty, M.Brushes.Transparent);
        dragSurface.SetValue(C.Border.PaddingProperty, new W.Thickness(DragInsetHorizontalDip, DragInsetTopDip, DragInsetHorizontalDip, DragInsetBottomDip));
        var title = new W.FrameworkElementFactory(typeof(C.ContentPresenter));
        title.SetValue(C.ContentPresenter.ContentProperty, "Hoodwin");
        title.SetValue(C.ContentPresenter.ContentTemplateProperty, (W.DataTemplate)FindResource("OverlayHeaderTitle"));
        dragSurface.AppendChild(title); dragHeader.Template = new C.ControlTemplate(typeof(C.Primitives.Thumb)) { VisualTree = dragSurface };
        header.Children.Add(dragHeader); root.Children.Add(header);
        BindPlacementDrag(dragHeader, resizing: false);
        BindPlacementDrag(heightGrip, resizing: true);
        restartNoticeTimer.Tick += (_, _) => DismissRestartNotice();
        IsVisibleChanged += (_, _) => {
            if (!IsVisible) {
                CancelPlacementDrag(); presentationVersion++;
                M.CompositionTarget.Rendering -= FinishInitialPresentation;
                if (preparingNativeShow && Handle != IntPtr.Zero) Native.RemovePresentationClip(Handle, redraw: false);
                preparingNativeShow = false; focusAfterPreparation = false;
                if (!refreshingText && history.HoldingTextPresentation) history.EndTextPresentation();
                if (!refreshingText) DismissRestartNotice();
            } else Render();
        };
        C.Grid.SetRow(history, 1); root.Children.Add(history);
        const int statusFontSizeDip = 12;
        status.TextWrapping = W.TextWrapping.Wrap; status.FontSize = statusFontSizeDip; status.Margin = StatusMargin;
        status.Foreground = OverlayChrome.SecondaryText; C.Grid.SetRow(status, 2); root.Children.Add(status);
        var bottom = new C.StackPanel();
        InitializeAttachment(bottom);
        const int minComposerHeightDip = 78;
        const int maxComposerHeightDip = 145;
        composer.AcceptsReturn = true; composer.MinHeight = minComposerHeightDip; composer.MaxHeight = maxComposerHeightDip;
        composer.VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto; composer.Padding = ComposerPadding;
        composer.Background = M.Brushes.Transparent; composer.Foreground = OverlayChrome.Text;
        composer.CaretBrush = OverlayChrome.Text; composer.BorderBrush = OverlayChrome.PanelBorder;
        composer.TextChanged += (_, _) => { if (controller.Conversation != null) controller.Conversation.Draft = composer.Text; };
        composer.PreviewKeyDown += async (_, e) => {
            var modifiers = e.KeyboardDevice.Modifiers;
            if (e.Key == I.Key.V && modifiers == I.ModifierKeys.Control) { e.Handled = TryPasteImage(e.IsRepeat); return; }
            if (e.Key != I.Key.Enter) return;
            if (ShouldSend(e.Key, modifiers, controller.Settings.UseCtrlEnterToSend)) {
                e.Handled = true;
                if (!e.IsRepeat) await SendComposerAsync();
            } else if (modifiers == I.ModifierKeys.Control) e.Handled = true;
        };
        bottom.Children.Add(composer);
        bottom.Children.Add(experimentalText);
        experimentalText.Checked += (_, _) => SetExperimentalText(); experimentalText.Unchecked += (_, _) => SetExperimentalText();
        var actions = new C.DockPanel { Margin = ComposerActionsMargin, LastChildFill = false };
        C.DockPanel.SetDock(autoScroll, C.Dock.Left); actions.Children.Add(autoScroll);
        autoScroll.Checked += (_, _) => SetAutoScroll(); autoScroll.Unchecked += (_, _) => SetAutoScroll();
        send.Padding = ActionButtonPadding; send.Click += async (_, _) => await SendComposerAsync();
        C.DockPanel.SetDock(send, C.Dock.Right); actions.Children.Add(send);
        retry.Content = UiLanguage.Get("Connect"); retry.Padding = ActionButtonPadding; retry.Click += async (_, _) => await RetryComposerAsync();
        actions.Children.Add(retry); bottom.Children.Add(actions); C.Grid.SetRow(bottom, 3); root.Children.Add(bottom);
        historyRetry.Content = UiLanguage.Get("RetryStorage"); historyRetry.Margin = HistoryRetryMargin;
        historyRetry.Click += async (_, _) => { if (controller.Conversation != null) await controller.Conversation.Buffer.TrimAsync(retry: true); Render(); };
        actions.Children.Add(historyRetry);
        // The grip occupies the existing bottom inset, outside the composer and action buttons.
        heightGrip.Style = (W.Style)FindResource("ChatHeightGripStyle");
        W.Automation.AutomationProperties.SetName(heightGrip, UiLanguage.Get("ResizeChat"));
        var panel = new C.Grid();
        panel.Children.Add(root); panel.Children.Add(heightGrip);
        C.Panel.SetZIndex(chatBackground, -1);
        panel.Children.Add(chatBackground);
        Content = new C.Border { CornerRadius = OverlayChrome.DialogCorners, Background = M.Brushes.Transparent,
            BorderBrush = OverlayChrome.PanelBorder, BorderThickness = OverlayChrome.PanelBorderThickness, Child = panel };
        PreviewKeyDown += (_, e) => {
            if (suppressPreviewEnter && e.Key == I.Key.Enter) {
                // The initiating key was consumed by preview; ignore its held repeats.
                if (e.IsRepeat) { e.Handled = true; return; }
                suppressPreviewEnter = false;
            }
            if (e.Key != I.Key.Escape) return;
            if (dragHeader.IsDragging || heightGrip.IsDragging) { e.Handled = true; CancelPlacementDrag(); }
            else if (!history.HasOpenTextMenu) { e.Handled = true; CloseRequested?.Invoke(); }
        };
        PreviewKeyUp += (_, e) => { if (suppressPreviewEnter && e.Key == I.Key.Enter) { suppressPreviewEnter = false; e.Handled = true; } };
        controller.Changed += Render;
        controller.TextRenderChanging += history.FinishTextInteraction;
        if (controller.Conversation != null) controller.Conversation.Changed += Render;
        Closed += (_, _) => { attachmentClosed = true; restartNoticeTimer.Stop(); ClearAttachment(); controller.Changed -= Render; controller.TextRenderChanging -= history.FinishTextInteraction; if (controller.Conversation != null) controller.Conversation.Changed -= Render; };
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        Render();
    }
    internal static bool ShouldSend(I.Key key, I.ModifierKeys modifiers, bool useCtrlEnter) =>
        key == I.Key.Enter && modifiers == (useCtrlEnter ? I.ModifierKeys.Control : I.ModifierKeys.None);

    IntPtr GuardTransferredEnter(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int keyDown = 0x0100, systemKeyDown = 0x0104;
        const long previousKeyState = 1L << 30;
        if (!suppressPreviewEnter || message is not (keyDown or systemKeyDown) || wParam.ToInt64() != (int)Keys.Enter)
            return IntPtr.Zero;
        // The native repeat bit survives the focus transfer between the two HWNDs.
        if ((lParam.ToInt64() & previousKeyState) != 0) handled = true;
        else suppressPreviewEnter = false;
        return IntPtr.Zero;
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
            BeforeNativeReveal?.Invoke();
            if (version != presentationVersion || !IsVisible) return;
            bool restoreNativeFocus = textPresentationPending && focusAfterPreparation;
            preparingNativeShow = false; nativePresentationPending = false;
            textPresentationPending = false;
            if (history.HoldingTextPresentation) history.EndTextPresentation();
            Native.RemovePresentationClip(Handle, redraw: true);
            if (focusAfterPreparation) {
                focusAfterPreparation = false;
                if (MayFocusAfterPresentation?.Invoke() == false) return;
                if (restoreNativeFocus) Native.SetForegroundWindow(Handle);
                FocusComposer();
            }
        }));
    }
    public new void Show()
    {
        bool opening = !IsVisible;
        bool prepareContent = opening && (history.NeedsInitialPresentation || nativePresentationPending);
        // Show may raise a retained surface. Keep it clipped until its content and window order are ready.
        if (prepareContent || opening && BeforeNativeReveal != null)
            Native.ClipUntilPresented(new WindowInteropHelper(this).EnsureHandle(), UiMessage.Resource("DisplayChatWindow"));
        if (prepareContent) {
            preparingNativeShow = true; nativePresentationPending = true; presentationVersion++;
            if (!textPresentationPending) history.PrepareInitialPresentation(resume: true);
        }
        base.Show();
        history.PrepareInitialPresentation();
        if (preparingNativeShow) {
            M.CompositionTarget.Rendering -= FinishInitialPresentation;
            M.CompositionTarget.Rendering += FinishInitialPresentation;
        } else if (opening && BeforeNativeReveal != null) {
            BeforeNativeReveal.Invoke();
            if (IsVisible) Native.RemovePresentationClip(Handle, redraw: true);
        }
    }
    void SetAutoScroll()
    {
        try { controller.SetChatAutoScroll(autoScroll.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            autoScroll.IsChecked = controller.Settings.ChatAutoScrollEnabled;
            status.Text = UiMessage.WithDetail("SaveScrollError", ex).ToString();
        }
    }
    void SetExperimentalText()
    {
        if (renderingOptions) return;
        try { controller.SetExperimentalTextRender(experimentalText.IsChecked == true); Render(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Render(); status.Text = UiMessage.WithDetail("SaveEmojiError", ex).ToString(); }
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
        chatBackground.SetTranslucent(controller.Settings.TranslucentMessageBackgrounds);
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
            status.Text = waiting.Turn.SubmissionError ?? UiLanguage.Get("Queued");
        else if (controller.State != ConnectionState.Ready && controller.Message.Length > 0)
            status.Text = controller.Message;
        else if (conversation?.Pending != null && controller.Busy)
            status.Text = UiLanguage.Get("CloseChatLater");
        else
            status.Text = controller.GameReady ? UiLanguage.Get("Ready") + " · " + controller.Games?.Current?.Name + " · " +
                (controller.Settings.UseCtrlEnterToSend ? UiLanguage.Format("Newline", "Enter") : UiLanguage.Format("Newline", "Shift+Enter")) :
                UiLanguage.Get("ChatOpenAttach");
        if (conversation?.Buffer.BlockingNotice is { } storageNotice) status.Text += "\n" + storageNotice;
        if (conversation?.SessionHistory.ArchiveNotice is { } archiveNotice) status.Text += "\n" + UiLanguage.Format("MessageDetail", archiveNotice, UiLanguage.Get("ArchiveRetry"));
        historyRetry.Visibility = conversation?.Buffer.Notice != null ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (conversation?.RestartNotice is { } notice)
        {
            status.Text += "\n" + notice;
            if (IsVisible && !restartNoticeTimer.IsEnabled) restartNoticeTimer.Start();
        }
        else restartNoticeTimer.Stop();
        RenderAttachment();
    }

    void DismissRestartNotice()
    {
        if (!restartNoticeTimer.IsEnabled) return;
        restartNoticeTimer.Stop();
        controller.Conversation?.DismissRestartNotice();
    }
}

internal abstract class PassiveOverlay : W.Window
{
    protected NoticeAnchor Anchor { get; set; }
    Rectangle? placementBounds;
    int presentationVersion;

    [StructLayout(LayoutKind.Sequential)]
    struct WindowPosition
    {
        public IntPtr Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    protected PassiveOverlay(NoticeAnchor anchor)
    {
        Anchor = anchor;
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; Background = M.Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false;
        IsHitTestVisible = false; Focusable = false;
        SourceInitialized += (_, _) => {
            Native.ExcludeFromTaskSwitcher(Handle);
            Native.SetWindowLong(Handle, Native.ExtendedStyleIndex, Native.GetWindowLong(Handle, Native.ExtendedStyleIndex) | Native.NoActivateStyle | Native.TransparentStyle);
            HwndSource.FromHwnd(Handle)?.AddHook(Hook);
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) presentationVersion++; };
    }

    static double Scale(IntPtr window) => Math.Max(Native.DipsPerInch, Native.GetDpiForWindow(window)) / (double)Native.DipsPerInch;

    internal W.Size FitIn(Rectangle client)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        placementBounds = PassiveOverlayPlacement.Inset(client, Scale(handle));
        if (Screen.FromHandle(handle).Bounds != Screen.FromRectangle(client).Bounds)
            ApplyPlacement();
        // The overlay's DPI reflects the destination even when the game is DPI-unaware.
        var scale = Scale(handle);
        var usable = PassiveOverlayPlacement.Inset(client, scale);
        placementBounds = usable;
        return new W.Size(usable.Width / scale, usable.Height / scale);
    }

    internal void ApplyPlacement()
    {
        if (placementBounds is not { } usable) return;
        var handle = Handle;
        var scale = Scale(handle);
        var frame = PassiveOverlayPlacement.Frame(usable,
            new Size((int)Math.Round(Width * scale), (int)Math.Round(Height * scale)), Anchor);
        if (Native.WindowBounds(handle) != frame)
            Native.SetWindowPos(handle, IntPtr.Zero, frame.X, frame.Y, frame.Width, frame.Height, Native.NoActivate | Native.NoZOrder);
    }

    internal void ShowPlaced(Action refreshPlacement)
    {
        if (IsVisible) return;
        // Hold the layered HWND until WPF has submitted the new content and bounds.
        Native.ClipUntilPresented(Handle, UiMessage.Resource("DisplayNotice"));
        int version = ++presentationVersion;
        Show();
        ApplyPlacement();
        UpdateLayout();
        TimeSpan? firstFrame = null;
        M.CompositionTarget.Rendering += WaitForFrame;

        void WaitForFrame(object? sender, EventArgs e)
        {
            if (version != presentationVersion || !IsVisible) {
                M.CompositionTarget.Rendering -= WaitForFrame;
                return;
            }
            var frame = ((M.RenderingEventArgs)e).RenderingTime;
            if (firstFrame == null) { firstFrame = frame; return; }
            if (firstFrame == frame) return;
            M.CompositionTarget.Rendering -= WaitForFrame;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => {
                if (version != presentationVersion || !IsVisible) return;
                refreshPlacement();
                if (version == presentationVersion && IsVisible) Native.RemovePresentationClip(Handle, redraw: true);
            }));
        }
    }

    IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int ncHitTest = 0x84;
        const int transparentHit = -1;
        if (message == ncHitTest) { handled = true; return new IntPtr(transparentHit); }
        if (message == Native.MouseActivate) { handled = true; return new IntPtr(Native.MouseNoActivate); }
        const int windowPositionChanging = 0x0046;
        if (message == windowPositionChanging && placementBounds is { } usable) {
            var next = Marshal.PtrToStructure<WindowPosition>(lParam);
            // Clamp WPF-driven content and DPI resizes before Windows exposes the new frame.
            if ((next.Flags & (Native.NoMove | Native.NoSize)) != (Native.NoMove | Native.NoSize)) {
                var desired = (next.Flags & Native.NoSize) != 0 && Native.WindowBounds(window) is { } current
                    ? current.Size : new Size(next.Width, next.Height);
                var frame = PassiveOverlayPlacement.Frame(usable, desired, Anchor);
                next.X = frame.X; next.Y = frame.Y;
                next.Width = frame.Width; next.Height = frame.Height;
                next.Flags &= ~Native.NoMove;
                if (frame.Size != desired) next.Flags &= ~Native.NoSize;
                Marshal.StructureToPtr(next, lParam, false);
            }
        }
        return IntPtr.Zero;
    }
}

internal sealed class StatusToast : PassiveOverlay
{
    static readonly W.CornerRadius PanelCorners = new(12);
    const int MessageFontSizeDip = 15;

    static readonly W.Thickness TextInset = new W.Thickness(18, 12, 18, 12);

    internal const int PanelWidthDip = 480;
    internal const int PanelHeightDip = 82;

    readonly C.TextBlock text = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = MessageFontSizeDip, Foreground = OverlayChrome.Text, Margin = TextInset };
    public StatusToast() : base(NoticeAnchor.TopCenter)
    {
        UiLanguage.Current.Changed += RefreshNotice;
        Closed += (_, _) => UiLanguage.Current.Changed -= RefreshNotice;
        Width = PanelWidthDip; Height = PanelHeightDip;
        Content = new C.Border { CornerRadius = PanelCorners, Background = OverlayChrome.PanelBackground,
            BorderBrush = OverlayChrome.PanelBorder, BorderThickness = OverlayChrome.PanelBorderThickness, Child = text };
    }
    UiMessage notice;
    public void SetText(UiMessage value) { notice = value; RefreshNotice(); }
    void RefreshNotice() => text.Text = notice.ToString();
    internal void FitContent(W.Size available)
    {
        Width = Math.Min(PanelWidthDip, available.Width);
        text.Measure(new W.Size(Width, double.PositiveInfinity));
        Height = Math.Min(Math.Max(PanelHeightDip, text.DesiredSize.Height), available.Height);
    }
}

internal sealed class ResponseToast : PassiveOverlay
{
    static readonly W.CornerRadius PanelCorners = new(14);
    static readonly W.Thickness HeadingMargin = new(0, 0, 0, 10);
    static readonly W.Thickness FooterMargin = new(0, 12, 0, 0);
    const int MessageFontSizeDip = 16;
    const int HeadingFontSizeDip = 13;
    const int FooterFontSizeDip = 12;

    const int PanelWidthDip = 440;
    const int HorizontalInsetDip = 20, VerticalInsetDip = 16;
    const int MaxImageHeightDip = 220;
    const int TailToleranceDip = 1;

    IDisposable? historyPin;
    ChatTurn? pinnedTurn;
    readonly C.StackPanel body = new();
    readonly ResponseImagesView media = new(MaxImageHeightDip);
    readonly RichResponseText text = new(light: true) { FontSize = MessageFontSizeDip };
    readonly ResponsePopupMotion motion;
    bool animate = true, receivingResponse;
    internal bool Animate
    {
        get => animate;
        set { if (animate != value) { animate = value; UpdateMotion(); } }
    }
    Action? refreshContent;
    bool contentRefreshQueued;
    readonly C.TextBlock heading = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = HeadingFontSizeDip, FontWeight = W.FontWeights.SemiBold,
        Foreground = OverlayChrome.Text, Margin = HeadingMargin };
    readonly C.TextBlock footer = new() { TextWrapping = W.TextWrapping.Wrap, FontSize = FooterFontSizeDip,
        Foreground = OverlayChrome.SecondaryText, Margin = FooterMargin };
    readonly C.ScrollViewer scroll;
    public ResponseToast() : base(NoticeAnchor.BottomRight)
    {
        const int initialHeightDip = 140;
        text.ContentChanged += QueueContentRefresh;
        text.SizeChanged += (_, _) => QueueContentRefresh();
        SetBinding(TitleProperty, UiLanguage.Binding("ResponseTitle")); Width = PanelWidthDip; Height = initialHeightDip;
        FontFamily = new M.FontFamily("Segoe UI");
        var grid = new C.Grid { Margin = new W.Thickness(HorizontalInsetDip, VerticalInsetDip, HorizontalInsetDip, VerticalInsetDip) };
        grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = new W.GridLength(1, W.GridUnitType.Star) });
        grid.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        grid.Children.Add(heading);
        var background = new C.Border { CornerRadius = PanelCorners, Background = OverlayChrome.PanelBackground,
            BorderBrush = OverlayChrome.PanelBorder, BorderThickness = OverlayChrome.PanelBorderThickness };
        motion = new ResponsePopupMotion(text, background, heading);
        body.Children.Add(motion); body.Children.Add(media);
        scroll = new() { Content = body, VerticalScrollBarVisibility = C.ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled, Focusable = false };
        C.Grid.SetRow(scroll, 1); grid.Children.Add(scroll); C.Grid.SetRow(footer, 2); grid.Children.Add(footer);
        var surface = new C.Grid();
        surface.Children.Add(background);
        surface.Children.Add(new C.Decorator { Margin = OverlayChrome.PanelBorderThickness, Child = grid });
        Content = surface;
        IsVisibleChanged += (_, _) => { if (!IsVisible) ReleaseContent(); UpdateMotion(); };
        UiLanguage.Current.Changed += QueueContentRefresh;
        Closed += (_, _) => { UiLanguage.Current.Changed -= QueueContentRefresh; ReleaseContent(); UpdateMotion(); };
        background.SizeChanged += (_, _) => UpdateMotion();
    }
    internal W.Size FitIn(Rectangle client, ResponsePopupPosition position)
    {
        Anchor = position switch
        {
            ResponsePopupPosition.BottomLeft => NoticeAnchor.BottomLeft,
            ResponsePopupPosition.BottomCenter => NoticeAnchor.BottomCenter,
            _ => NoticeAnchor.BottomRight
        };
        return base.FitIn(client);
    }

    void QueueContentRefresh()
    {
        if (contentRefreshQueued) return;
        contentRefreshQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => {
            contentRefreshQueued = false; refreshContent?.Invoke();
        }));
    }
    void ReleaseContent() { refreshContent = null; text.ReleaseText(); media.Clear(); historyPin?.Dispose(); historyPin = null; pinnedTurn = null; }
    void UpdateMotion() => motion.Update(animate && IsVisible && pinnedTurn != null && pinnedTurn.Failure == null &&
        (pinnedTurn.Complete || receivingResponse), pinnedTurn?.Complete == true, pinnedTurn?.Response.Length > 0);
    public void Present(ChatTurn turn, bool receiving, string hotkey, double availableWidth, double availableHeight, string agentName, HistoryBuffer buffer, bool experimentalTextRender = false)
    {
        bool firstPresentation = pinnedTurn != turn;
        if (firstPresentation) { ReleaseContent(); historyPin = buffer.Pin(turn); pinnedTurn = turn; }
        receivingResponse = receiving;
        refreshContent = null;
        text.SetExperimentalRender(experimentalTextRender);
        text.UpdateText(turn.Response.Length > 0 ? turn.Response : turn.FailureText ?? "", turn.ResponseMarkdown && turn.Response.Length > 0);
        if (firstPresentation) text.RestoreBeforePaint();
        refreshContent = () => Present(turn, receiving, hotkey, availableWidth, availableHeight, agentName, buffer, experimentalTextRender);
        media.Present(turn.ResponseImages, buffer.Images, turn.ProviderDisplayName);
        var name = turn.AgentName ?? agentName;
        heading.Text = turn.Failure != null ? "Hoodwin · " + UiLanguage.Get("Failed") : turn.Complete ? UiLanguage.Format("ResponseComplete", name) :
            !receiving ? UiLanguage.Format("ResponseInterrupted", name) : turn.GenerationComplete ? UiLanguage.Format("ResponseReceiving", name) : turn.ProgressText(name);
        const int minHeightDip = 120;
        const int maxHeightDip = 480;
        const double maxAvailableHeightFraction = 0.55;
        const int horizontalChromeDip = 2 * (HorizontalInsetDip + OverlayChrome.BorderWidthDip);
        const int verticalChromeDip = 2 * (VerticalInsetDip + OverlayChrome.BorderWidthDip);
        Width = Math.Min(PanelWidthDip, availableWidth);
        var available = new W.Size(Math.Max(1, Width - horizontalChromeDip), double.PositiveInfinity);
        // A child update can invalidate its parent lazily. Measure fresh content,
        // especially when a long previous answer is replaced by a shorter image.
        body.InvalidateMeasure(); body.Measure(available); heading.Measure(available);
        var maxHeight = Math.Min(availableHeight, Math.Max(1, Math.Min(maxHeightDip, availableHeight * maxAvailableHeightFraction)));
        footer.Text = UiLanguage.Format(!turn.Complete && !receiving ? "RecoverResponse" : "OpenFullChat", hotkey);
        footer.Measure(available);
        var naturalHeight = body.DesiredSize.Height + heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        if (naturalHeight > maxHeight) {
            footer.Text = UiLanguage.Format("LatestContent", footer.Text); footer.Measure(available);
            naturalHeight = body.DesiredSize.Height + heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        }
        var chromeHeight = heading.DesiredSize.Height + footer.DesiredSize.Height + verticalChromeDip;
        // Keep whole text lines visible when the tail exceeds the viewport.
        var cappedHeight = chromeHeight + Math.Max(1, Math.Floor((maxHeight - chromeHeight) / ReadOnlyMessageText.LineHeightDip)) * ReadOnlyMessageText.LineHeightDip;
        Height = Math.Min(maxHeight, Math.Max(minHeightDip, Math.Min(naturalHeight, cappedHeight)));
        scroll.InvalidateMeasure(); UpdateLayout(); scroll.ScrollToEnd(); UpdateLayout();
        UpdateMotion();
    }
    internal bool ShowingTail => scroll.VerticalOffset >= scroll.ScrollableHeight - TailToleranceDip;
}
