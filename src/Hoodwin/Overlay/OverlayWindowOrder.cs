using System.Runtime.InteropServices;

internal static class OverlayWindowOrder
{
    const uint PreviousWindow = 3, NoOwnerZOrder = 0x0200;
    const uint OrderOnly = Native.NoMove | Native.NoSize | Native.NoActivate | NoOwnerZOrder;
    const int TopmostStyle = 0x00000008;
    static readonly nint NotTopmost = -2;

    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint command);

    // The caller supplies visible panels in their desired stacking order; zero omits a panel.
    internal static void Sync(nint game, params ReadOnlySpan<nint> topToBottom)
    {
        if (game == 0 || !topToBottom.ContainsAnyExcept((nint)0)) return;
        nint foreground = Native.GetForegroundWindow();
        bool gameTopmost = IsTopmost(game);
        // A title-bar click gives the game foreground. Windows can keep ordinary
        // windows from another input queue below it even after a nonactivating raise.
        // Use the bottom of the topmost band while the game itself has foreground.
        bool aboveForegroundGame = foreground == game && !gameTopmost;
        bool topmost = gameTopmost || aboveForegroundGame;
        foreach (nint panel in topToBottom)
            if (panel != 0 && IsTopmost(panel) != topmost)
                Reorder(panel, topmost ? Native.Topmost : NotTopmost);

        nint below = game;
        for (int i = topToBottom.Length - 1; i >= 0; i--)
        {
            nint panel = topToBottom[i];
            if (panel == 0) continue;
            nint above = PreviousVisible(below, topmostOnly: below == game && aboveForegroundGame);
            // Keep a focused editor at its existing height if it is already exposed.
            // A fullscreen game can raise itself over that editor without taking focus.
            if (above != panel && !(panel == foreground && IsAbove(panel, below)))
            {
                // Inserting after a topmost HWND can promote an ordinary window into its band.
                // Use the head of the game's band when its predecessor belongs to a different band.
                if (above == 0 || IsTopmost(above) != topmost) above = topmost ? Native.Topmost : 0;
                Reorder(panel, above);
            }
            below = panel;
        }
    }

    static bool IsTopmost(nint window) => (Native.GetWindowLong(window, Native.ExtendedStyleIndex) & TopmostStyle) != 0;

    static bool IsAbove(nint panel, nint below)
    {
        var seen = new HashSet<nint>();
        for (nint window = GetWindow(below, PreviousWindow); window != 0 && seen.Add(window); window = GetWindow(window, PreviousWindow))
            if (window == panel) return true;
        return false;
    }

    static nint PreviousVisible(nint window, bool topmostOnly)
    {
        // Hidden windows (including WPF's hidden taskbar owner) do not cover the game.
        nint previous = GetWindow(window, PreviousWindow);
        HashSet<nint>? skipped = null;
        while (previous != 0 && (!Native.IsWindowVisible(previous) || topmostOnly && !IsTopmost(previous)))
        {
            skipped ??= [];
            if (!skipped.Add(previous)) return 0;
            previous = GetWindow(previous, PreviousWindow);
        }
        return previous;
    }

    static void Reorder(nint panel, nint after) => Native.SetWindowPos(panel, after, 0, 0, 0, 0, OrderOnly);
}
