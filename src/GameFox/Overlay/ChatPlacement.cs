using System.Windows.Interop;

internal static class ChatPlacement
{
    static readonly ChatPosition CenteredPosition = new(0.5, 0.5);

    public static Rectangle Available(Rectangle client, Rectangle workArea)
    {
        var overlap = Rectangle.Intersect(client, workArea);
        return overlap.Width > 0 && overlap.Height > 0 ? overlap : workArea;
    }
    public static Rectangle Frame(Rectangle area, double scale, ChatPosition? position)
    {
        const int frameMarginDip = 16;
        int margin = Math.Min((int)Math.Round(frameMarginDip * scale), Math.Max(0, (Math.Min(area.Width, area.Height) - 1) / 2));
        area.Inflate(-margin, -margin);
        int width = Math.Max(1, Math.Min((int)Math.Round(ChatOverlay.PanelWidthDip * scale), area.Width));
        int height = Math.Max(1, Math.Min((int)Math.Round(ChatOverlay.PanelHeightDip * scale), area.Height));
        var saved = position is { Valid: true } ? position : CenteredPosition;
        return new(area.X + (int)Math.Round((area.Width - width) * saved.X),
            area.Y + (int)Math.Round((area.Height - height) * saved.Y), width, height);
    }
    public static ChatPosition FromPoint(Rectangle area, double scale, Point point, ChatPosition? previous)
    {
        var first = Frame(area, scale, new(0, 0)); var last = Frame(area, scale, new(1, 1));
        var fallback = previous is { Valid: true } ? previous : CenteredPosition;
        return new(last.X == first.X ? fallback.X : Math.Clamp((double)(point.X - first.X) / (last.X - first.X), 0, 1),
            last.Y == first.Y ? fallback.Y : Math.Clamp((double)(point.Y - first.Y) / (last.Y - first.Y), 0, 1));
    }
}

internal sealed class ChatPlacementController
{
    readonly ChatOverlay window;
    readonly SetupController settings;
    readonly Func<(Rectangle Area, double Scale)?> context;
    readonly Action moved;
    Drag? drag;
    sealed record Drag(Point Cursor, Rectangle Frame, Rectangle Area, double Scale, ChatPosition? Original)
    {
        public ChatPosition? Position { get; set; } = Original;
        public bool Moved { get; set; }
    }
    public ChatPlacementController(ChatOverlay window, SetupController settings,
        Func<(Rectangle Area, double Scale)?> context, Action moved)
    {
        this.window = window; this.settings = settings; this.context = context; this.moved = moved;
        window.HeaderDragStarted += () => Begin(Cursor.Position);
        window.HeaderDragMoved += () => Move(Cursor.Position);
        window.HeaderDragCompleted += canceled => {
            // Include the final screen coordinate even when move/up were coalesced.
            if (!canceled) Move(Cursor.Position);
            End(canceled);
        };
    }
    public void Place(bool preserveZOrder = false)
    {
        var available = context();
        if (drag != null && (available == null || available.Value.Area != drag.Area || available.Value.Scale != drag.Scale)) {
            window.CancelHeaderDrag(); End(true);
        }
        if (available is not { } value) return;
        Apply(ChatPlacement.Frame(value.Area, value.Scale, drag?.Position ?? settings.Settings.ChatPosition), preserveZOrder);
    }
    internal void Begin(Point cursor)
    {
        if (!window.IsVisible || context() is not { } value) return;
        drag = new(cursor, ChatPlacement.Frame(value.Area, value.Scale, settings.Settings.ChatPosition),
            value.Area, value.Scale, settings.Settings.ChatPosition);
    }
    internal void Move(Point cursor)
    {
        const int dragThresholdPx = 4;
        if (drag is not { } current) return;
        if (!window.IsVisible || context() is not { } value || value.Area != current.Area || value.Scale != current.Scale) {
            window.CancelHeaderDrag(); End(true); return;
        }
        if (!current.Moved && Math.Abs(cursor.X - current.Cursor.X) < dragThresholdPx && Math.Abs(cursor.Y - current.Cursor.Y) < dragThresholdPx) return;
        current.Moved = true;
        current.Position = ChatPlacement.FromPoint(current.Area, current.Scale,
            new(current.Frame.X + cursor.X - current.Cursor.X, current.Frame.Y + cursor.Y - current.Cursor.Y), current.Original);
        Apply(ChatPlacement.Frame(current.Area, current.Scale, current.Position)); moved();
    }
    internal void End(bool canceled)
    {
        if (drag is not { } current) return;
        drag = null;
        if (!canceled && current.Moved && window.IsVisible && context() is { } value && value.Area == current.Area && value.Scale == current.Scale) {
            try { settings.SetChatPosition(current.Position!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                window.ShowPlacementError("Could not save chat position. " + ex.Message);
            }
        }
        Place(); moved();
    }
    void Apply(Rectangle frame, bool preserveZOrder = false)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        // Physical pixels match the game-client and monitor rectangles; never claim focus.
        Native.SetWindowPos(handle, Native.Topmost, frame.X, frame.Y, frame.Width, frame.Height, preserveZOrder ? Native.NoActivate | Native.NoZOrder : Native.NoActivate);
    }
}
