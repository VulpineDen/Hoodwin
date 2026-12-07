using System.Windows;
using System.Windows.Media;

// Compose all background colors first so the game shows through once, equally
// under messages, the input field and the surrounding panel. Foreground controls are separate visuals.
internal sealed class ChatPanelBackground : FrameworkElement
{
    readonly ChatHistoryView history;
    readonly RectangleGeometry inputBounds = new();
    bool translucent;

    internal ChatPanelBackground(ChatHistoryView history, ComposerText composer)
    {
        this.history = history;
        IsHitTestVisible = false;
        history.MessageLayoutChanged += InvalidateVisual;
        composer.LayoutUpdated += (_, _) => {
            if (!IsVisible || !composer.IsArrangeValid) return;
            var bounds = new Rect(composer.TranslatePoint(new System.Windows.Point(), this), composer.RenderSize);
            if (inputBounds.Rect != bounds) inputBounds.Rect = bounds;
        };
    }

    internal void SetTranslucent(bool enabled)
    {
        if (translucent == enabled) return;
        translucent = enabled;
        Opacity = enabled ? OverlayChrome.PanelAlpha / (double)byte.MaxValue : 1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        double radius = OverlayChrome.DialogCorners.TopLeft - OverlayChrome.BorderWidthDip;
        context.DrawRoundedRectangle(translucent ? OverlayChrome.SolidPanelBackground : OverlayChrome.PanelBackground,
            null, new Rect(RenderSize), radius, radius);
        history.DrawMessageBackgrounds(context, this);
        context.DrawGeometry(OverlayChrome.Surface, null, inputBounds);
    }
}
