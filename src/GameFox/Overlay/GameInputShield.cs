using System.Windows.Interop;
using W = System.Windows;
using M = System.Windows.Media;

// A local hit-test surface behind the active panel, covering only the game's client.
// It never disables the external window, hooks global input, or enters Alt+Tab.
internal sealed class GameInputShield : W.Window
{
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public event Action? OutsideClicked;
    public GameInputShield()
    {
        const byte hitTestAlpha = 1;
        WindowStyle = W.WindowStyle.None; ResizeMode = W.ResizeMode.NoResize;
        AllowsTransparency = true; ShowActivated = false; ShowInTaskbar = false;
        Topmost = true; Focusable = false;
        // Zero-alpha pixels are click-through for layered HWNDs. One alpha step
        // provides a hit-test surface without a visible scrim.
        Background = new M.SolidColorBrush(M.Color.FromArgb(hitTestAlpha, 0, 0, 0));
        SourceInitialized += (_, _) => {
            Native.ExcludeFromTaskSwitcher(Handle);
            Native.SetWindowLong(Handle, Native.ExtendedStyleIndex, Native.GetWindowLong(Handle, Native.ExtendedStyleIndex) | Native.NoActivateStyle);
            HwndSource.FromHwnd(Handle)?.AddHook(Hook);
        };
        PreviewMouseDown += (_, e) => { e.Handled = true; };
        // Consume the whole click before hiding, so its release cannot reach the game.
        PreviewMouseUp += (_, e) => { e.Handled = true; OutsideClicked?.Invoke(); };
        PreviewMouseWheel += (_, e) => { e.Handled = true; };
    }
    public void Place(Rectangle bounds, IntPtr panel)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        Native.SetWindowPos(handle, panel, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.NoActivate);
        if (!IsVisible) Show();
        // Show can raise a topmost HWND. Put it immediately behind the input panel.
        Native.SetWindowPos(handle, panel, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.NoActivate);
    }
    static IntPtr Hook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == Native.MouseActivate) { handled = true; return new IntPtr(Native.MouseNoActivate); } // MA_NOACTIVATE
        return IntPtr.Zero;
    }
}
