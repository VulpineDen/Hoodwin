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
        if (!client.Contains(point))
            throw new InvalidOperationException("The test point is outside the fixture's client area.");
        Click(fixture.Handle, point);
    }

    internal static async Task ActivateExternalAsync(nint fixture)
    {
        Native.SetForegroundWindow(fixture);
        if (Native.GetForegroundWindow() == fixture) return;

        // A separate fixture process may need a real foreground grant.
        var client = Native.ClientBounds(fixture) ?? throw new IOException("Fixture client geometry unavailable.");
        var point = new Point(client.Left + 24, client.Top + 24);
        const int topmostStyle = 0x00000008;
        const nint notTopmost = -2;
        const uint orderOnly = Native.NoMove | Native.NoSize | Native.NoActivate;
        bool wasTopmost = (Native.GetWindowLong(fixture, Native.ExtendedStyleIndex) & topmostStyle) != 0;
        try {
            Native.SetWindowPos(fixture, Native.Topmost, 0, 0, 0, 0, orderOnly);
            await WaitFor(() => WindowFromPoint(point) == fixture);
            Click(fixture, point);
            await WaitFor(() => Native.GetForegroundWindow() == fixture);
        } finally {
            if (!wasTopmost) Native.SetWindowPos(fixture, notTopmost, 0, 0, 0, 0, orderOnly);
        }
        if (Native.GetForegroundWindow() != fixture) throw new IOException("The external fixture could not acquire foreground.");
    }

    static void Click(nint fixture, Point point)
    {
        if (Native.ClientBounds(fixture)?.Contains(point) != true || WindowFromPoint(point) != fixture)
            throw new InvalidOperationException("The test window is not under the test point; no click was sent.");
        var cursor = Cursor.Position;
        try {
            Cursor.Position = point;
            if (Cursor.Position != point || WindowFromPoint(point) != fixture)
                throw new InvalidOperationException("The test window is no longer under the pointer; no click was sent.");
            mouse_event(2, 0, 0, 0, 0);
            mouse_event(4, 0, 0, 0, 0);
        } finally { Cursor.Position = cursor; }
    }

    internal static void AltTabFrom(Form fixture) => AltShortcutFrom(fixture, Keys.Tab);

    internal static void AltShortcutFrom(Form fixture, Keys key)
    {
        Keys[] modifiers = [Keys.Menu, Keys.ControlKey, Keys.ShiftKey, Keys.LWin, Keys.RWin, key];
        if (modifiers.Any(key => GetAsyncKeyState((int)key) < 0) || Native.GetForegroundWindow() != fixture.Handle)
            throw new InvalidOperationException("An Alt shortcut requires an idle keyboard and the test window in foreground.");
        const uint keyUp = 2;
        keybd_event((byte)Keys.Menu, 0, 0, 0);
        try {
            keybd_event((byte)key, 0, 0, 0);
            keybd_event((byte)key, 0, keyUp, 0);
        } finally { keybd_event((byte)Keys.Menu, 0, keyUp, 0); }
    }

    static async Task WaitFor(Func<bool> ready)
    {
        for (int attempt = 0; attempt < 100 && !ready(); attempt++) await Task.Delay(10);
    }
}
