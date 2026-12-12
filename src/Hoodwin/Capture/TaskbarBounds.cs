using System.Runtime.InteropServices;

// Exclude only the shell taskbars drawn above the game, including secondary displays.
internal static class TaskbarBounds
{
    const uint WindowAbove = 3;

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr previous, string className, string? windowName);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint relation);

    internal static Rectangle[] Above(IntPtr target)
    {
        int shellProcess = Native.ProcessId(Native.GetShellWindow());
        if (shellProcess == 0) return [];
        var candidates = new HashSet<IntPtr>();
        foreach (string className in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" }) {
            var previous = IntPtr.Zero;
            while (true) {
                var taskbar = FindWindowEx(IntPtr.Zero, previous, className, null);
                if (taskbar == IntPtr.Zero || !candidates.Add(taskbar)) break;
                previous = taskbar;
            }
        }
        var bounds = new List<Rectangle>();
        // The Z order can change during enumeration. A repeated handle terminates the walk.
        var visited = new HashSet<IntPtr> { target };
        for (var window = GetWindow(target, WindowAbove);
            candidates.Count > 0 && window != IntPtr.Zero && visited.Add(window);
            window = GetWindow(window, WindowAbove)) {
            if (candidates.Remove(window) && Native.ProcessId(window) == shellProcess &&
                Native.IsWindowVisible(window) && !Native.IsCloaked(window) && Native.WindowBounds(window) is { } bar)
                bounds.Add(bar);
        }
        return bounds.ToArray();
    }

    internal static Rectangle Clip(Rectangle area, Rectangle taskbar)
    {
        var overlap = Rectangle.Intersect(area, taskbar);
        if (overlap.Width <= 0 || overlap.Height <= 0) return area;
        Rectangle[] remaining = [
            Rectangle.FromLTRB(area.Left, area.Top, area.Right, overlap.Top),
            Rectangle.FromLTRB(area.Left, overlap.Bottom, area.Right, area.Bottom),
            Rectangle.FromLTRB(area.Left, area.Top, overlap.Left, area.Bottom),
            Rectangle.FromLTRB(overlap.Right, area.Top, area.Right, area.Bottom)
        ];
        return remaining.MaxBy(rect => (long)rect.Width * rect.Height);
    }
}
