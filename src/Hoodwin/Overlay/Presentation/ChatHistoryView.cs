using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ListBox = System.Windows.Controls.ListBox;
using Control = System.Windows.Controls.Control;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;

// Pixel virtualization limits content to viewport neighbors; a visible-content anchor stabilizes layout changes.
internal sealed class ChatHistoryView : ListBox
{
    const int TailFollowDistanceDip = 32;

    readonly SetupController controller;
    readonly HashSet<TurnView> realized = [];
    readonly Dictionary<ChatTurn, TurnView> recycling = [];
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChatTurn, TurnView.Measurement> _measurements = new();
    bool follow = true, following, tailQueued;
    bool autoScroll = true;
    ChatTurn? restoredTail;
    int windowRevision;
    bool initialTail;
    bool initialTailPositioned;
    bool pagesQueued;
    sealed record ReadingAnchor(ChatTurn Turn, int Child, double Y);
    ReadingAnchor? readingAnchor;
    bool captureReadingAnchor = true, layoutChanged = true, anchoring;
    double initialExtent = double.NaN;
    bool viewingImage;
    internal bool HoldingTextPresentation { get; private set; }
    double modeExtent = double.NaN;
    internal void FinishTextInteraction() { foreach (var view in realized.ToArray()) view.FinishTextInteraction(); }
    internal void BeginTextPresentation()
    {
        // Settings may be changed after Alt+Tab has already hidden/released rows.
        // Retain that reading turn, and do not let finishing a selection jump to tail.
        readingAnchor = CaptureReadingAnchor() ?? readingAnchor; captureReadingAnchor = readingAnchor == null;
        if (FindScroll(this) is { } scroll && scroll.ScrollableHeight - scroll.VerticalOffset > TailFollowDistanceDip) follow = false;
        initialTail = false; HoldingTextPresentation = true; modeExtent = double.NaN;
        foreach (var view in realized.Concat(recycling.Values)) view.HoldTextPresentation = true;
    }
    internal void RebuildTextPresentation()
    {
        foreach (var view in realized.Concat(recycling.Values)) view.RebuildTextPresentation();
        layoutChanged = true;
    }
    internal bool PrepareTextPresentation()
    {
        Window.GetWindow(this)?.UpdateLayout();
        if (WantsTail) FollowTail(); else StabilizeReadingFrame(null, EventArgs.Empty);
        if (realized.Any(view => view.HasPendingLayout)) return false;
        double extent = FindScroll(this)?.ExtentHeight ?? 0;
        bool ready = extent == modeExtent; modeExtent = extent; return ready;
    }
    internal void EndTextPresentation()
    {
        HoldingTextPresentation = false;
        foreach (var view in realized.Concat(recycling.Values)) view.EndTextPresentation();
        Refresh();
        QueueDeferredPages();
    }
    bool WantsTail => !viewingImage && (initialTail || autoScroll && follow);
    ChatTurn? latestTurn;
    string? latestText;
    bool latestMarkdown;
    ResponseImage[] latestImages = [];
    public bool AutoScroll {
        get => autoScroll;
        set {
            if (autoScroll == value) return;
            autoScroll = value; follow = value;
            if (value) QueueTail();
            else {
                readingAnchor = CaptureReadingAnchor();
                captureReadingAnchor = readingAnchor == null;
            }
        }
    }
    bool browsingOlder;
    public int RealizedCount => realized.Count;
    public bool HasTextInteraction => realized.Any(view => view.HasTextInteraction);
    public bool HasOpenTextMenu => realized.Any(view => view.HasOpenTextMenu);
    internal bool NeedsInitialPresentation => initialTail;
    public event Action<string>? CopyFailed;
    public event Action<ChatTurn, ResponseImage>? ImageOpenRequested;
    internal event Action? MessageLayoutChanged;
    void InvalidateMessageBackgrounds() => MessageLayoutChanged?.Invoke();

    internal void DrawMessageBackgrounds(DrawingContext context, FrameworkElement backdrop)
    {
        if (!IsVisible || realized.Count == 0) return;
        var scroll = FindScroll(this);
        if (scroll?.Template.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport) return;
        var clip = new Rect(viewport.TranslatePoint(new Point(), backdrop), viewport.RenderSize);
        context.PushClip(new RectangleGeometry(clip));
        foreach (var row in realized) {
            if (!row.IsVisible || !row.IsDescendantOf(viewport)) continue;
            var origin = row.TranslatePoint(new Point(), backdrop);
            if (clip.IntersectsWith(new Rect(origin, row.RenderSize))) row.DrawMessageBackgrounds(context, origin);
        }
        context.Pop();
    }
    public void SetImageViewing(bool value)
    {
        viewingImage = value;
        StopFollowing();
        if (value) { readingAnchor = CaptureReadingAnchor(); captureReadingAnchor = readingAnchor == null; }
    }
    public ChatHistoryView(SetupController controller)
    {
        const double cachePagesEachSide = 0.5;
        this.controller = controller;
        Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/Hoodwin;component/Settings/ScrollBarStyles.xaml", UriKind.Relative)
        });
        Background = Brushes.Transparent; BorderThickness = new(0); Padding = new(0);
        Foreground = OverlayChrome.Text; HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Focusable = false;
        SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        SetValue(ScrollViewer.CanContentScrollProperty, true);
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(cachePagesEachSide));
        VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Page);
        var panel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
        ItemsPanel = new ItemsPanelTemplate(panel);
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.FocusableProperty, false));
        // Text controls own selection inside each history row.
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = presenter }));
        ItemContainerStyle = style;
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => {
            if (!ReferenceEquals(e.OriginalSource, FindScroll(this))) return;
            InvalidateMessageBackgrounds();
            if (!anchoring && !following && !layoutChanged && e.VerticalChange != 0 && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
                captureReadingAnchor = true;
            if (WantsTail && (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)) QueueTail();
            if (browsingOlder && e.VerticalChange < 0 && !anchoring && !following)
                ShowOlderAtTop();
            QueueDeferredPages();
        }));
        PreviewMouseWheel += (_, e) => {
            StopFollowing();
            browsingOlder = e.Delta > 0;
            if (browsingOlder) ShowOlderAtTop();
        };
        AddHandler(System.Windows.Controls.Primitives.ScrollBar.ScrollEvent, new System.Windows.Controls.Primitives.ScrollEventHandler((_, e) => {
            initialTail = false;
            captureReadingAnchor = true;
            browsingOlder = true;
            if (e.ScrollEventType == System.Windows.Controls.Primitives.ScrollEventType.EndScroll) {
                var scroll = FindScroll(this); follow = autoScroll && scroll != null && scroll.ScrollableHeight - scroll.VerticalOffset < TailFollowDistanceDip;
            } else follow = false;
        }), true);
        PreviewKeyDown += (_, e) => {
            if (e.Key is System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown or System.Windows.Input.Key.Home or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down) StopFollowing();
            browsingOlder = e.Key is System.Windows.Input.Key.PageUp or System.Windows.Input.Key.Home or System.Windows.Input.Key.Up;
            if (browsingOlder) ShowOlderAtTop();
            if (e.Key == System.Windows.Input.Key.End && autoScroll) { follow = true; QueueTail(); }
        };
        IsVisibleChanged += (_, _) => {
            CompositionTarget.Rendering -= FinishReopenTail;
            CompositionTarget.Rendering -= StabilizeReadingFrame;
            if (IsVisible) {
                if (!HoldingTextPresentation) Refresh();
                if (WantsTail) CompositionTarget.Rendering += FinishReopenTail;
                layoutChanged = true;
                CompositionTarget.Rendering += StabilizeReadingFrame;
            } else initialTail = false;
        };
        LayoutUpdated += (_, _) => layoutChanged = true;
    }
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is ListBoxItem container && item is ChatTurn turn) {
            if (!recycling.Remove(turn, out var view)) {
                view = new TurnView(controller, turn, CanLoadPage, _measurements.GetValue(turn, static _ => new()));
                view.MessageLayoutChanged += InvalidateMessageBackgrounds;
                view.HoldTextPresentation = HoldingTextPresentation;
                view.LayoutChanging += () => layoutChanged = true;
                view.TextInteractionChanged += () => { if (HasTextInteraction) initialTail = false; else QueueTail(); QueueDeferredPages(); };
                view.CopyFailed += message => CopyFailed?.Invoke(message);
                view.ImageOpenRequested += (selectedTurn, image) => ImageOpenRequested?.Invoke(selectedTurn, image);
            }
            realized.Add(view); container.Content = view;
            InvalidateMessageBackgrounds();
        }
    }
    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        if (element is ListBoxItem container && container.Content is TurnView view && item is ChatTurn turn) {
            realized.Remove(view); recycling[turn] = view; container.Content = null;
            InvalidateMessageBackgrounds();
            // Pixel virtualization may reassign a still-visible item during the same
            // layout pass. Preserve its document through that container handover only.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (recycling.TryGetValue(turn, out var detached) && ReferenceEquals(detached, view)) {
                    recycling.Remove(turn); view.Dispose();
                }
            }));
        }
        base.ClearContainerForItemOverride(element, item);
    }
    public void Refresh()
    {
        if (HoldingTextPresentation) return;
        if (ItemsSource == null && controller.Conversation != null)
            ItemsSource = controller.Conversation.Buffer.VisibleTurns;
        var restored = controller.Conversation?.RestoredHistoryTail;
        int revision = controller.Conversation?.HistoryWindowRevision ?? 0;
        if (IsVisible) controller.Conversation?.MarkHistoryOpened();
        if (windowRevision != revision || !ReferenceEquals(restoredTail, restored)) {
            windowRevision = revision;
            restoredTail = restored;
            initialTail = restored != null;
            browsingOlder = false;
            initialTailPositioned = false;
            initialExtent = double.NaN;
            readingAnchor = null; captureReadingAnchor = true;
        }
        var latest = controller.Conversation?.History.LastOrDefault();
        bool contentChanged = latest != latestTurn || latest?.Response != latestText || latest?.ResponseMarkdown != latestMarkdown || !latestImages.SequenceEqual(latest?.ResponseImages ?? []);
        if (contentChanged && !WantsTail && captureReadingAnchor) {
            readingAnchor = CaptureReadingAnchor(); captureReadingAnchor = readingAnchor == null;
        }
        latestTurn = latest; latestText = latest?.Response; latestMarkdown = latest?.ResponseMarkdown ?? false; latestImages = latest?.ResponseImages.ToArray() ?? [];
        // A user's scroll pauses the current layout adjustment, not the checkbox.
        // A new send or streamed increment resumes following when explicitly enabled.
        if (contentChanged && autoScroll) follow = true;
        foreach (var view in realized.ToArray()) view.Refresh();
        QueueTail();
    }
    protected override void OnItemsChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e); if (Items.Count == 0) follow = autoScroll;
    }
    void QueueTail()
    {
        if (WantsTail && IsVisible) tailQueued = true;
    }
    void FinishReopenTail(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= FinishReopenTail;
        // Hidden rows release their documents. Their restored extent can settle after
        // Loaded; finish the tail anchor before that first frame reaches the screen.
        FollowTail();
    }
    internal void PrepareInitialPresentation(bool resume = false)
    {
        if (resume && !initialTail && restoredTail != null) {
            initialTail = true; initialTailPositioned = false; initialExtent = double.NaN;
            readingAnchor = null; captureReadingAnchor = true;
        }
        if (!initialTail) return;
        // Wait until Show has made the whole tree visible. During IsVisibleChanged
        // the ancestor layout is still hidden and child UpdateLayout is insufficient.
        Window.GetWindow(this)?.UpdateLayout();
        FollowTail();
    }
    void FollowTail()
    {
        if (!WantsTail || !IsVisible || Items.Count == 0 || HasTextInteraction) return;
        const double tailToleranceDip = 0.5;
        var last = Items[Items.Count - 1];
        var container = ItemContainerGenerator.ContainerFromItem(last) as ListBoxItem;
        var scroll = FindScroll(this);
        if (!initialTail && scroll != null && container != null) {
            double bottom = container.TranslatePoint(new(0, container.ActualHeight), scroll).Y;
            bool atEnd = scroll.ScrollableHeight - scroll.VerticalOffset < tailToleranceDip;
            if (scroll.ScrollableHeight == 0 || atEnd && Math.Abs(bottom - scroll.ViewportHeight) < tailToleranceDip) return;
        }
        following = true;
        try {
            if (container == null) {
                ScrollIntoView(last);
                UpdateLayout();
            }
            (scroll ?? FindScroll(this))?.ScrollToEnd();
            UpdateLayout();
        }
        finally { following = false; }
        if (initialTail && !initialTailPositioned) {
            initialTailPositioned = true;
            foreach (var view in realized.ToArray()) view.Refresh();
            // Realizing the new tail can replace retained/placeholder dimensions.
            // Include that layout in the same opening, rather than a later idle turn.
            following = true;
            try { UpdateLayout(); FindScroll(this)?.ScrollToEnd(); UpdateLayout(); }
            finally { following = false; }
        }
    }
    void StopFollowing() { initialTail = false; follow = false; captureReadingAnchor = true; }
    ReadingAnchor? CaptureReadingAnchor()
    {
        double middle = ActualHeight / 2;
        // A pending Markdown parse still has a readable document on screen.
        // Prefer visible text to a gallery whose top moves as text above it grows.
        return realized.Where(v => !v.NeedsPresentation && v.IsVisible)
            .SelectMany(v => v.Children.OfType<FrameworkElement>().Select((child, index) => new {
                Turn = (ChatTurn)v.DataContext, Child = index, Text = child is ReadOnlyMessageText body && body.Document.Blocks.Count > 0,
                Y = child.TranslatePoint(new(), this).Y, Height = child.ActualHeight }))
            .Where(p => p.Height > 0 && p.Y < ActualHeight && p.Y + p.Height > 0)
            .OrderByDescending(p => !viewingImage && p.Text)
            .ThenBy(p => Math.Abs(Math.Clamp(middle, p.Y, p.Y + p.Height) - middle))
            .Select(p => new ReadingAnchor(p.Turn, p.Child, p.Y)).FirstOrDefault();
    }
    void StabilizeReadingFrame(object? sender, EventArgs e)
    {
        const int restoredTailToleranceDip = 1;
        const int maxAnchorPasses = 3;
        const double anchorToleranceDip = 0.5;
        if (initialTail) {
            FollowTail();
            // Virtualization can recycle the row that requested a page before
            // the read completes. Refresh its replacement even at a stable extent.
            if (realized.Any(view => view.NeedsPresentation)) QueueDeferredPages();
            // Two calls in one Show are not two painted frames. Keep placement
            // active until realized text and extent agree across composition frames.
            if (FindScroll(this) is { } initialScroll && Items.Count > 0 &&
                realized.Any(view => ReferenceEquals(view.DataContext, Items[Items.Count - 1]) && !view.NeedsPresentation) &&
                !realized.Any(view => view.HasPendingLayout)) {
                if (initialExtent == initialScroll.ExtentHeight && initialScroll.ScrollableHeight - initialScroll.VerticalOffset < restoredTailToleranceDip) initialTail = false;
                else initialExtent = initialScroll.ExtentHeight;
            } else initialExtent = double.NaN;
            readingAnchor = null; captureReadingAnchor = true; return;
        }
        if (WantsTail) {
            // Text layout, image decoding and history trimming can each change
            // the visible tail after the final response notification.
            if (tailQueued || layoutChanged) {
                tailQueued = false;
                layoutChanged = false;
                FollowTail();
            }
            readingAnchor = null; captureReadingAnchor = true; return;
        }
        tailQueued = false;
        if (!layoutChanged && !captureReadingAnchor) return;
        if (readingAnchor != null && !Items.Contains(readingAnchor.Turn)) readingAnchor = null;
        if (captureReadingAnchor || readingAnchor == null) {
            readingAnchor = CaptureReadingAnchor(); captureReadingAnchor = readingAnchor == null;
            layoutChanged = false; return;
        }
        if (FindScroll(this) is not { } scroll) return;
        anchoring = true;
        try {
            // Pixel virtualization revises its estimates as rows/pages are realized.
            // Keep the same visible content point, not the estimated absolute offset.
            for (int pass = 0; pass < maxAnchorPasses; pass++) {
                var view = realized.FirstOrDefault(v => ReferenceEquals(v.DataContext, readingAnchor.Turn));
                if (view == null) { ScrollIntoView(readingAnchor.Turn); UpdateLayout(); continue; }
                if (view.NeedsPresentation || view.Children.Count <= readingAnchor.Child) break;
                var child = (FrameworkElement)view.Children[readingAnchor.Child];
                double delta = child.TranslatePoint(new(), this).Y - readingAnchor.Y;
                if (Math.Abs(delta) < anchorToleranceDip) break;
                double offset = Math.Clamp(scroll.VerticalOffset + delta, 0, scroll.ScrollableHeight);
                if (Math.Abs(offset - scroll.VerticalOffset) < anchorToleranceDip) break;
                scroll.ScrollToVerticalOffset(offset); UpdateLayout();
            }
        } finally { anchoring = false; layoutChanged = false; }
    }
    bool CanLoadPage(TurnView view)
    {
        if (HoldingTextPresentation) return false;
        if (initialTail && !initialTailPositioned) return false;
        // Let one page's rich layout settle before deciding whether another page
        // is needed. Estimated placeholder heights must not trigger an archive sweep.
        if (realized.Any(other => other != view && other.HasPendingContent)) return false;
        var top = view.TranslatePoint(new(), this).Y;
        return view.ActualHeight > 0 && top < ActualHeight && top + view.ActualHeight > 0;
    }
    void QueueDeferredPages()
    {
        if (pagesQueued || !IsVisible || HoldingTextPresentation) return;
        pagesQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
            pagesQueued = false;
            if (!HoldingTextPresentation) foreach (var view in realized.ToArray()) if (view.NeedsPresentation) view.Refresh();
        }));
    }
    void ShowOlderAtTop()
    {
        if (!browsingOlder || FindScroll(this) is not { } scroll || scroll.VerticalOffset > TailFollowDistanceDip ||
            controller.Conversation?.Buffer is not { HasOlderTurns: true } buffer) return;
        browsingOlder = false;
        readingAnchor = CaptureReadingAnchor();
        captureReadingAnchor = readingAnchor == null;
        buffer.ShowOlderPage();
        layoutChanged = true;
    }
    internal void ReadTurn(ChatTurn turn)
    {
        StopFollowing();
        if (controller.Conversation?.Buffer is { } buffer && buffer.Turns.Contains(turn))
            while (buffer.HasOlderTurns && !buffer.VisibleTurns.Contains(turn)) buffer.ShowOlderPage();
        ScrollIntoView(turn);
    }
    static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            var found = FindScroll(VisualTreeHelper.GetChild(root, i)); if (found != null) return found;
        }
        return null;
    }
}

internal sealed class TurnView : StackPanel, IDisposable
{
    internal sealed class Measurement { public double Height { get; set; } }
    static readonly Thickness MessageHeadingMargin = new(10, 12, 10, 2);
    static readonly Thickness MessageTextMargin = new(5, 0, 10, 6);
    static readonly Thickness MessageImagesMargin = new(10, 0, 10, 0);
    const double MessageGapDip = 5, MessageCornerRadiusDip = 6;
    double agentMessageTop, messagesBottom;
    internal event Action? MessageLayoutChanged;

    const int MaxImageHeightDip = 300;

    readonly SetupController controller;
    readonly ChatTurn turn;
    readonly Func<TurnView, bool> canLoad;
    readonly Measurement _measurement;
    IDisposable? pin;
    CancellationTokenSource? loading;
    bool disposed;
    bool restoreAfterHide;
    string? displayedUserText;
    bool displayedHidePrefix;
    bool loadFailed;
    bool holdTextPresentation;
    internal bool HoldTextPresentation {
        get => holdTextPresentation;
        set { holdTextPresentation = value; sent.HoldPresentation(value); received.HoldPresentation(value); }
    }
    internal void FinishTextInteraction() { question.FinishInteraction(); answer.FinishInteraction(); }
    internal void RebuildTextPresentation()
    {
        if (disposed) return;
        question.SetExperimentalRender(controller.Settings.ExperimentalTextRender);
        answer.SetExperimentalRender(controller.Settings.ExperimentalTextRender);
        MinHeight = 0;
    }
    internal void EndTextPresentation() { HoldTextPresentation = false; if (!IsVisible) Release(); }
    readonly SelectableHistoryText question = new() { Margin = MessageTextMargin };
    readonly TextBlock userLabel = new() { Foreground = OverlayChrome.Text, Margin = MessageHeadingMargin };
    readonly TextBlock label = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
        Foreground = OverlayChrome.Text, Margin = MessageHeadingMargin };
    readonly RichResponseText answer = new() { Margin = MessageTextMargin };
    public bool HasTextInteraction => question.Interacting || answer.Interacting;
    public bool HasOpenTextMenu => question.ContextMenu.IsOpen || answer.ContextMenu.IsOpen;
    public bool HasPendingLayout => HasPendingContent || Children.Count == 0;
    public bool HasPendingContent => loading != null || question.HasPendingUpdate || answer.HasPendingUpdate;
    public bool NeedsPresentation => !loadFailed && (!turn.TextResident || !Children.Contains(question));
    public event Action? TextInteractionChanged;
    public event Action? LayoutChanging;
    public event Action<string>? CopyFailed;
    public event Action<ChatTurn, ResponseImage>? ImageOpenRequested;
    readonly ResponseImagesView sent = new(MaxImageHeightDip) { Margin = MessageImagesMargin };
    readonly ResponseImagesView received = new(MaxImageHeightDip) { Margin = MessageImagesMargin };
    public TurnView(SetupController controller, ChatTurn turn, Func<TurnView, bool> canLoad, Measurement measurement)
    {
        this.controller = controller; this.turn = turn; this.canLoad = canLoad; _measurement = measurement;
        sent.OpenRequested += image => ImageOpenRequested?.Invoke(turn, image);
        received.OpenRequested += image => ImageOpenRequested?.Invoke(turn, image);
        question.InteractionChanged += () => TextInteractionChanged?.Invoke();
        answer.InteractionChanged += () => TextInteractionChanged?.Invoke();
        void ContentChanged() {
            LayoutChanging?.Invoke();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (disposed || !IsVisible || HasPendingContent) return;
                MinHeight = 0;
                TextInteractionChanged?.Invoke();
            }));
        }
        question.ContentChanged += ContentChanged;
        answer.ContentChanged += ContentChanged;
        question.CopyFailed += message => CopyFailed?.Invoke(message);
        answer.CopyFailed += message => CopyFailed?.Invoke(message);
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => ReleaseWhenDetached();
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); else ReleaseWhenDetached(); };
    }
    protected override System.Windows.Size ArrangeOverride(System.Windows.Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        // The text and media stay direct children so reading anchors can track them independently.
        bool hasMessages = Children.Contains(label);
        double split = hasMessages ? LayoutInformation.GetLayoutSlot(label).Top : 0;
        double bottom = hasMessages ? LayoutInformation.GetLayoutSlot(received).Bottom : 0;
        if (split != agentMessageTop || bottom != messagesBottom || size.Width != RenderSize.Width) {
            agentMessageTop = split;
            messagesBottom = bottom;
            MessageLayoutChanged?.Invoke();
        }
        return size;
    }
    internal void DrawMessageBackgrounds(DrawingContext context, Point origin)
    {
        DrawMessage(0, agentMessageTop, OverlayChrome.PlayerMessageBackground);
        DrawMessage(agentMessageTop, messagesBottom, OverlayChrome.AgentMessageBackground);
        void DrawMessage(double top, double bottom, System.Windows.Media.Brush background)
        {
            double height = bottom - top - MessageGapDip;
            if (height > 0) context.DrawRoundedRectangle(background, null,
                new Rect(origin.X, origin.Y + top + MessageGapDip, RenderSize.Width, height), MessageCornerRadiusDip, MessageCornerRadiusDip);
        }
    }
    public async void Refresh()
    {
        const int minLoadingRowHeightDip = 48;
        if (HoldTextPresentation && Children.Contains(question)) return;
        if (disposed || !IsVisible || loading != null || controller.Conversation is not { } conversation) return;
        LayoutChanging?.Invoke();
        bool restoreBeforePaint = restoreAfterHide;
        restoreAfterHide = false;
        pin ??= conversation.Buffer.Pin(turn);
        if (!turn.TextResident) {
            restoreBeforePaint = false;
            MinHeight = Math.Max(minLoadingRowHeightDip, _measurement.Height);
            var placeholder = new TextBlock { Foreground = OverlayChrome.SecondaryText };
            placeholder.SetBinding(TextBlock.TextProperty, UiLanguage.Binding("LoadingHistory"));
            Children.Clear(); Children.Add(placeholder);
            // WPF may briefly realize the oldest placeholders before initial tail
            // placement. Only the tail's realized neighborhood should trigger IO.
            if (turn.ArchiveSource != null && !canLoad(this)) return;
            loadFailed = false;
            var scope = new CancellationTokenSource(); loading = scope;
            try { await conversation.Buffer.LoadTextAsync(turn, scope.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException) {
                if (!scope.IsCancellationRequested && IsVisible) {
                    loadFailed = true;
                    placeholder.TextWrapping = TextWrapping.Wrap;
                    placeholder.SetBinding(TextBlock.TextProperty, UiLanguage.Binding("HistoryPageFailed"));
                    var retry = new Button { HorizontalAlignment = HorizontalAlignment.Left };
                    retry.SetBinding(Button.ContentProperty, UiLanguage.Binding("RetryLoad"));
                    retry.Click += (_, _) => Refresh(); Children.Add(retry);
                    TextInteractionChanged?.Invoke();
                }
                return;
            } finally { if (loading == scope) loading = null; scope.Dispose(); }
            if (disposed || !IsVisible || !conversation.History.Contains(turn)) return;
        }
        // Reuse the visual row during streaming. Rebuilding it would cancel every image request.
        if (Children.Count == 0 || !Children.Contains(question)) {
            Children.Clear();
            Children.Add(userLabel);
            Children.Add(question); Children.Add(sent); Children.Add(label); Children.Add(answer); Children.Add(received);
        }
        MinHeight = _measurement.Height;
        question.SetExperimentalRender(controller.Settings.ExperimentalTextRender);
        answer.SetExperimentalRender(controller.Settings.ExperimentalTextRender);
        // A streaming answer refreshes every realized row. Reformat only a changed question.
        bool hidePrefix = controller.Settings.HideGamePrefix;
        if (!ReferenceEquals(displayedUserText, turn.Text) || displayedHidePrefix != hidePrefix) {
            var displayText = turn.DisplayText(hidePrefix);
            question.Visibility = displayText.Length == 0 && turn.ImageName != null ? Visibility.Collapsed : Visibility.Visible;
            question.UpdateText(displayText);
            displayedUserText = turn.Text;
            displayedHidePrefix = hidePrefix;
        }
        userLabel.Text = turn.Failure != null ? UiLanguage.Get("You") + " · " + UiLanguage.Get("Failed") : UiLanguage.Get("You");
        label.Text = turn.Failure != null && turn.Response.Length > 0 ? turn.FailureText :
            turn.Failure != null ? "Hoodwin" :
            !turn.GenerationComplete && controller.Busy && conversation.Pending?.Id == turn.Id &&
                (turn.Response.Length > 0 || turn.ResponseImages.Length > 0) ? controller.WaitingText(turn) : turn.AgentName ?? controller.AgentName;
        answer.UpdateText(turn.Response.Length > 0 ? turn.Response : turn.FailureText ?? (turn.ResponseImages.Length > 0 ? "" : turn.Complete ? UiLanguage.Get("EmptyResponse") : controller.WaitingText(turn)), turn.ResponseMarkdown && turn.Response.Length > 0);
        // Completed local pages have no streaming debounce to preserve. Establish
        // their rich height in the realization pass, before WPF anchors this row.
        if (restoreBeforePaint || turn.Complete) { question.RestoreBeforePaint(); answer.RestoreBeforePaint(); }
        if (!HasPendingContent) MinHeight = 0;
        sent.Present(turn.SentImage != null ? [turn.SentImage] : turn.ImageName != null ? [new("sent", "unavailable")] : [], conversation.Buffer.Images, turn.ProviderDisplayName);
        received.Present(turn.ResponseImages, conversation.Buffer.Images, turn.ProviderDisplayName);
        TextInteractionChanged?.Invoke();
        _ = conversation.Buffer.TrimAsync();
    }
    void ReleaseWhenDetached()
    {
        if (HoldTextPresentation) return;
        if (Window.GetWindow(this) is { IsVisible: false }) { Release(); return; }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            if (!IsVisible && !disposed && !HoldTextPresentation) Release();
        }));
    }
    void Release()
    {
        restoreAfterHide |= Window.GetWindow(this) is { IsVisible: false };
        if (ActualHeight > 0) _measurement.Height = ActualHeight;
        MinHeight = _measurement.Height;
        loading?.Cancel(); loading = null;
        Children.Clear(); question.ReleaseText(); answer.ReleaseText();
        displayedUserText = null;
        sent.Present([]); received.Present([]);
        pin?.Dispose(); pin = null;
    }
    public void Dispose() { disposed = true; Release(); }
}
