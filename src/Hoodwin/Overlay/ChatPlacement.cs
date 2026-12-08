using System.Windows.Interop;

internal static class ChatPlacement
{
    internal static readonly ChatPosition CenteredPosition = new(0.5, 0.5);

    internal const int MinimumHeightDip = 660;

    static Rectangle InsetClient(Rectangle area, double scale)
    {
        const int frameMarginDip = 16;
        int margin = Math.Min((int)Math.Round(frameMarginDip * scale), Math.Max(0, (Math.Min(area.Width, area.Height) - 1) / 2));
        // Give up vertical padding before shrinking the chat below its nominal minimum.
        int minimumHeightPx = (int)Math.Round(MinimumHeightDip * scale);
        int verticalMargin = Math.Clamp((area.Height - minimumHeightPx) / 2, 0, margin);
        area.Inflate(-margin, -verticalMargin);
        return area;
    }

    public static Rectangle Frame(Rectangle area, double scale, ChatPosition? position, double heightDip = MinimumHeightDip)
    {
        area = InsetClient(area, scale);
        int width = Math.Max(1, Math.Min((int)Math.Round(ChatOverlay.PanelWidthDip * scale), area.Width));
        int height = Math.Max(1, (int)Math.Min(Math.Round(heightDip * scale), area.Height));
        var saved = position is { Valid: true } ? position : CenteredPosition;
        return new(area.X + (int)Math.Round((area.Width - width) * saved.X),
            area.Y + (int)Math.Round((area.Height - height) * saved.Y), width, height);
    }
    public static ChatPosition FromPoint(Rectangle area, double scale, Point point, ChatPosition? previous, double heightDip = MinimumHeightDip)
    {
        var first = Frame(area, scale, new(0, 0), heightDip); var last = Frame(area, scale, new(1, 1), heightDip);
        var fallback = previous is { Valid: true } ? previous : CenteredPosition;
        return new(last.X == first.X ? fallback.X : Math.Clamp((double)(point.X - first.X) / (last.X - first.X), 0, 1),
            last.Y == first.Y ? fallback.Y : Math.Clamp((double)(point.Y - first.Y) / (last.Y - first.Y), 0, 1));
    }

    public static double ResizeHeight(Rectangle area, double scale, Rectangle frame, int deltaY, double originalHeightDip)
    {
        int maximumPx = InsetClient(area, scale).Bottom - frame.Top;
        int minimumPx = Math.Min((int)Math.Round(MinimumHeightDip * scale), maximumPx);
        int heightPx = Math.Clamp(frame.Height + deltaY, minimumPx, maximumPx);
        // A constrained window can be shorter than its saved preference. A drag
        // that leaves it at the same size must preserve that preference.
        return heightPx == frame.Height ? originalHeightDip : Math.Max(MinimumHeightDip, heightPx / scale);
    }
}

internal sealed class ChatPlacementController
{
    readonly ChatOverlay window;
    readonly SetupController settings;
    readonly Func<(Rectangle Area, double Scale)?> context;
    readonly Action moved;
    Drag? drag;
    sealed record Drag(Point Cursor, Rectangle Frame, Rectangle Area, double Scale, ChatPosition? Original,
        double OriginalHeightDip, bool Resizing)
    {
        public ChatPosition? Position { get; set; } = Original;
        public double HeightDip { get; set; } = OriginalHeightDip;
        public bool Moved { get; set; }
    }
    public ChatPlacementController(ChatOverlay window, SetupController settings,
        Func<(Rectangle Area, double Scale)?> context, Action moved)
    {
        this.window = window; this.settings = settings; this.context = context; this.moved = moved;
        window.PlacementDragStarted += resizing => Begin(Cursor.Position, resizing);
        window.PlacementDragMoved += () => Move(Cursor.Position);
        window.PlacementDragCompleted += canceled => {
            // Include the final screen coordinate even when move/up were coalesced.
            if (!canceled) Move(Cursor.Position);
            End(canceled);
        };
    }
    public void Place()
    {
        var available = context();
        if (drag != null && (available == null || available.Value.Area != drag.Area || available.Value.Scale != drag.Scale)) {
            window.CancelPlacementDrag(); End(true);
        }
        if (available is not { } value) return;
        Apply(ChatPlacement.Frame(value.Area, value.Scale, drag?.Position ?? settings.Settings.ChatPosition,
            drag?.HeightDip ?? settings.Settings.ChatHeightDip));
    }
    internal void Begin(Point cursor, bool resizing = false)
    {
        if (!window.IsVisible || context() is not { } value) return;
        var saved = settings.Settings;
        drag = new(cursor, ChatPlacement.Frame(value.Area, value.Scale, saved.ChatPosition, saved.ChatHeightDip),
            value.Area, value.Scale, saved.ChatPosition, saved.ChatHeightDip, resizing);
    }
    internal void Move(Point cursor)
    {
        const int dragThresholdPx = 4;
        if (drag is not { } current) return;
        if (!window.IsVisible || context() is not { } value || value.Area != current.Area || value.Scale != current.Scale) {
            window.CancelPlacementDrag(); End(true); return;
        }
        int deltaX = current.Resizing ? 0 : cursor.X - current.Cursor.X;
        int deltaY = cursor.Y - current.Cursor.Y;
        if (!current.Moved && Math.Abs(deltaX) < dragThresholdPx && Math.Abs(deltaY) < dragThresholdPx) return;
        current.Moved = true;
        if (current.Resizing)
        {
            double height = ChatPlacement.ResizeHeight(current.Area, current.Scale, current.Frame, deltaY, current.OriginalHeightDip);
            if (height == current.HeightDip) return;
            current.HeightDip = height;
            current.Position = height == current.OriginalHeightDip ? current.Original :
                ChatPlacement.FromPoint(current.Area, current.Scale, current.Frame.Location, current.Original, height)
                with { X = (current.Original ?? ChatPlacement.CenteredPosition).X };
        }
        else current.Position = ChatPlacement.FromPoint(current.Area, current.Scale,
            new(current.Frame.X + deltaX, current.Frame.Y + deltaY), current.Original, current.HeightDip);
        Apply(ChatPlacement.Frame(current.Area, current.Scale, current.Position, current.HeightDip)); moved();
    }
    internal void End(bool canceled)
    {
        if (drag is not { } current) return;
        drag = null;
        if (!canceled && current.Moved && window.IsVisible && context() is { } value && value.Area == current.Area && value.Scale == current.Scale) {
            try { settings.SetChatPlacement(current.Position, current.HeightDip); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                window.ShowPlacementError(UiMessage.WithDetail("SaveChatPos", ex).ToString());
            }
        }
        Place(); moved();
    }
    void Apply(Rectangle frame)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (Native.WindowBounds(handle) != frame)
            Native.SetWindowPos(handle, IntPtr.Zero, frame.X, frame.Y, frame.Width, frame.Height, Native.NoActivate | Native.NoZOrder);
    }
}
