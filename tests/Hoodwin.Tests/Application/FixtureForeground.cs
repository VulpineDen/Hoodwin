using System.Runtime.InteropServices;

internal static class FixtureForeground
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    internal static async Task ShowAndActivateAsync(Form fixture)
    {
        fixture.Show();
        // A hidden worker startup can suppress the first native show.
        if (!Native.IsWindowVisible(fixture.Handle)) { fixture.Hide(); fixture.Show(); }
        Native.SetForegroundWindow(fixture.Handle);
        if (Native.GetForegroundWindow() == fixture.Handle) return;

        // The worker may lack a foreground grant. Click only its own uncovered client.
        var topmost = fixture.TopMost;
        try {
            fixture.TopMost = true;
            var point = fixture.PointToScreen(new(24, 24));
            await WaitFor(() => WindowFromPoint(point) == fixture.Handle);
            Click(fixture, point);
            await WaitFor(() => Native.GetForegroundWindow() == fixture.Handle);
        } finally { fixture.TopMost = topmost; }
        if (Native.GetForegroundWindow() != fixture.Handle)
            throw new InvalidOperationException($"The test window '{fixture.Text}' could not acquire foreground.");
    }

    internal static void Click(Form fixture, Point point)
    {
        var client = fixture.RectangleToScreen(fixture.ClientRectangle);
        if (!client.Contains(point) || WindowFromPoint(point) != fixture.Handle)
            throw new InvalidOperationException("The test window is not under the test point; no click was sent.");
        var cursor = Cursor.Position;
        try {
            Cursor.Position = point;
            if (Cursor.Position != point || WindowFromPoint(point) != fixture.Handle)
                throw new InvalidOperationException("The test window is no longer under the pointer; no click was sent.");
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
        } finally { Cursor.Position = cursor; }
    }

    internal static void AltTabFrom(Form fixture)
    {
        Keys[] modifiers = [Keys.Menu, Keys.ControlKey, Keys.ShiftKey, Keys.LWin, Keys.RWin, Keys.Tab];
        if (modifiers.Any(key => GetAsyncKeyState((int)key) < 0) || Native.GetForegroundWindow() != fixture.Handle)
            throw new InvalidOperationException("Alt+Tab requires an idle keyboard and the test window in foreground.");
        const uint keyUp = 2;
        keybd_event((byte)Keys.Menu, 0, 0, 0);
        try {
            keybd_event((byte)Keys.Tab, 0, 0, 0);
            keybd_event((byte)Keys.Tab, 0, keyUp, 0);
        } finally { keybd_event((byte)Keys.Menu, 0, keyUp, 0); }
    }

    static async Task WaitFor(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 100 && !ready(); attempt++) await Task.Delay(10);
    }
}
