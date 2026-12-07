using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Rect = System.Windows.Rect;
using Shapes = System.Windows.Shapes;

// The original rich text supplies both pieces, including inline emoji and Markdown.
// Only the changing line is mirrored. The scroll extent and the HWND stay in place.
internal sealed class ResponsePopupMotion : Grid
{
    const double LiftPhysicalPixels = 2;
    static readonly TimeSpan Rise = TimeSpan.FromMilliseconds(85);
    static readonly TimeSpan Land = TimeSpan.FromMilliseconds(195);
    static readonly TimeSpan Period = TimeSpan.FromMilliseconds(720);

    readonly RichResponseText text;
    readonly Decorator movingText;
    readonly RectangleGeometry finishedLines = new();
    readonly TranslateTransform lift = new();
    readonly ScaleTransform edge = new();
    readonly Shapes.Rectangle activeLine = new() { Visibility = Visibility.Collapsed };
    readonly VisualBrush lineBrush = new() { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute };
    readonly Border background;
    AnimationClock? liftClock;
    double previousHeight, previousLift;

    internal ResponsePopupMotion(RichResponseText text, Border background, TextBlock heading)
    {
        this.text = text;
        this.background = background;
        background.RenderTransformOrigin = new System.Windows.Point(0, 1);
        background.RenderTransform = edge;
        heading.RenderTransform = lift;
        movingText = new Decorator { Child = text };
        Children.Add(movingText);
        var fixedLayer = new Canvas { IsHitTestVisible = false };
        activeLine.Fill = lineBrush;
        fixedLayer.Children.Add(activeLine);
        Children.Add(fixedLayer);
    }

    internal void Update(bool enabled, bool complete, bool hasResponse)
    {
        if (!enabled || background.ActualHeight <= 0) {
            if (liftClock != null) {
                lift.ApplyAnimationClock(TranslateTransform.YProperty, null);
                edge.ApplyAnimationClock(ScaleTransform.ScaleYProperty, null);
                liftClock = null;
                previousHeight = 0;
                SetWholeText(false);
            }
            return;
        }

        double height = background.ActualHeight;
        double amplitude = Math.Min(height, LiftPhysicalPixels / VisualTreeHelper.GetDpi(background).DpiScaleY);
        if (height != previousHeight || amplitude != previousLift) {
            // Preserve the phase as new lines change the popup height.
            var phase = liftClock?.CurrentTime ?? TimeSpan.Zero;
            liftClock = Start(lift, TranslateTransform.YProperty, 0, -amplitude, phase);
            Start(edge, ScaleTransform.ScaleYProperty, 1 - amplitude / height, 1, phase);
            previousHeight = height;
            previousLift = amplitude;
        }

        if (complete || !hasResponse || text.ActualWidth <= 0 || text.ActualHeight <= 0) {
            SetWholeText(complete);
            return;
        }
        var end = text.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        if (!end.HasValidLayout) { SetWholeText(false); return; }
        var start = end.GetLineStartPosition(0);
        var bounds = start?.GetCharacterRect(LogicalDirection.Forward) ?? Rect.Empty;
        if (bounds.IsEmpty) { SetWholeText(false); return; }

        double top = Math.Clamp(bounds.Top, 0, text.ActualHeight);
        var tail = new Rect(0, top, text.ActualWidth, text.ActualHeight - top);
        finishedLines.Rect = new Rect(0, 0, text.ActualWidth, top);
        movingText.Clip = finishedLines;
        movingText.RenderTransform = lift;
        lineBrush.Viewbox = tail;
        lineBrush.Visual = text;
        Canvas.SetTop(activeLine, top);
        activeLine.Width = tail.Width;
        activeLine.Height = tail.Height;
        activeLine.Visibility = Visibility.Visible;
    }

    void SetWholeText(bool moving)
    {
        movingText.Clip = null;
        movingText.RenderTransform = moving ? lift : Transform.Identity;
        activeLine.Visibility = Visibility.Collapsed;
        lineBrush.Visual = null;
    }

    static AnimationClock Start(Animatable target, DependencyProperty property, double rest, double peak, TimeSpan phase)
    {
        var hop = new DoubleAnimationUsingKeyFrames { Duration = Period, RepeatBehavior = RepeatBehavior.Forever };
        hop.KeyFrames.Add(new LinearDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromTimeSpan(Rise), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        hop.KeyFrames.Add(new EasingDoubleKeyFrame(rest, KeyTime.FromTimeSpan(Land), new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        hop.KeyFrames.Add(new DiscreteDoubleKeyFrame(rest, KeyTime.FromTimeSpan(Period)));
        hop.Freeze();
        var clock = hop.CreateClock();
        target.ApplyAnimationClock(property, clock);
        clock.Controller!.SeekAlignedToLastTick(phase, TimeSeekOrigin.BeginTime);
        return clock;
    }
}
