using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

internal static class OverlayChrome
{
    // Sampled from the launcher reference. A nearly opaque panel keeps text legible over bright games.
    internal const byte PanelAlpha = 246;
    internal static readonly SolidColorBrush SolidPanelBackground = Brush(Color.FromRgb(48, 50, 55));
    internal static readonly SolidColorBrush PanelBackground = Brush(SolidPanelBackground.Color with { A = PanelAlpha });
    internal static readonly SolidColorBrush Surface = Brush(Color.FromRgb(56, 60, 69));
    internal static readonly SolidColorBrush PlayerMessageBackground = Brush(Color.FromRgb(66, 87, 105));
    internal static readonly SolidColorBrush AgentMessageBackground = Brush(Color.FromRgb(0x44, 0x4A, 0x4F));
    internal static readonly SolidColorBrush PanelBorder = Brush(Color.FromRgb(92, 98, 107));
    internal static readonly SolidColorBrush Text = Brush(Color.FromRgb(243, 244, 246));
    internal static readonly SolidColorBrush SecondaryText = Brush(Color.FromRgb(196, 200, 208));
    internal const int DialogFontSizeDip = 15;
    internal const int BorderWidthDip = 1;
    internal static readonly Thickness PanelBorderThickness = new(BorderWidthDip);
    internal static readonly Thickness DialogInset = new(22);
    internal static readonly Thickness HeaderMargin = new(0, 0, 0, 16);
    internal static readonly CornerRadius DialogCorners = new(16);
    internal static readonly Thickness CompactButtonPadding = new(10, 4, 10, 4);

    static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal static ResourceDictionary ControlStyles()
    {
        var resources = new ResourceDictionary {
            Source = new Uri("/GameFox;component/Overlay/OverlayControlStyles.xaml", UriKind.Relative)
        };
        resources.Add("OverlayHeaderFox", GameFox.Desktop.LauncherView.Artwork("fox-header-main"));
        return resources;
    }
}
