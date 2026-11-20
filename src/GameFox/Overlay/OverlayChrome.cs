using System.Windows;
using System.Windows.Media;
using C = System.Windows.Controls;
using Color = System.Windows.Media.Color;

internal static class OverlayChrome
{
    static readonly CornerRadius ActionButtonCorners = new(6);
    static readonly Color ActionButtonColor = Color.FromRgb(48, 72, 100);
    static readonly Color ActionButtonHover = Color.FromRgb(62, 95, 132);
    internal static readonly Color AssistantColor = Color.FromRgb(234, 218, 178);
    internal static readonly Color PanelBackground = Color.FromArgb(226, 17, 23, 34);
    internal static readonly Color PanelBorder = Color.FromArgb(180, 83, 108, 140);
    internal const int DialogFontSizeDip = 15;
    internal const int BorderWidthDip = 1;
    internal static readonly Thickness PanelBorderThickness = new(BorderWidthDip);
    internal static readonly Thickness DialogInset = new(22);
    internal static readonly CornerRadius DialogCorners = new(16);
    internal static readonly Thickness CompactButtonPadding = new(10, 4, 10, 4);

    internal static Style CreateButtonStyle()
    {
        const double DisabledButtonOpacity = 0.45;
        var style = new Style(typeof(C.Button));
        style.Setters.Add(new Setter(C.Control.BackgroundProperty, new SolidColorBrush(ActionButtonColor)));
        style.Setters.Add(new Setter(C.Control.ForegroundProperty, System.Windows.Media.Brushes.White));
        style.Setters.Add(new Setter(C.Control.CursorProperty, System.Windows.Input.Cursors.Hand));
        var border = new FrameworkElementFactory(typeof(C.Border));
        border.SetValue(C.Border.CornerRadiusProperty, ActionButtonCorners);
        border.SetValue(C.Border.BackgroundProperty, new TemplateBindingExtension(C.Control.BackgroundProperty));
        border.SetValue(C.Border.PaddingProperty, new TemplateBindingExtension(C.Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(C.ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        style.Setters.Add(new Setter(C.Control.TemplateProperty, new C.ControlTemplate(typeof(C.Button)) { VisualTree = border }));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(C.Control.BackgroundProperty, new SolidColorBrush(ActionButtonHover)));
        style.Triggers.Add(hover);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, DisabledButtonOpacity));
        style.Triggers.Add(disabled);
        return style;
    }
}
