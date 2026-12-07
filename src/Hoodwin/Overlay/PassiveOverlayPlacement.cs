internal enum NoticeAnchor { TopCenter, BottomRight, BottomLeft, BottomCenter }

internal static class PassiveOverlayPlacement
{
    const int MarginDip = 24;

    internal static Rectangle Inset(Rectangle client, double scale)
    {
        int margin = (int)Math.Round(MarginDip * scale);
        client.Inflate(-Math.Min(margin, (client.Width - 1) / 2), -Math.Min(margin, (client.Height - 1) / 2));
        return client;
    }

    internal static Rectangle Frame(Rectangle usable, Size desired, NoticeAnchor anchor)
    {
        int width = Math.Clamp(desired.Width, 1, usable.Width);
        int height = Math.Clamp(desired.Height, 1, usable.Height);
        int x = anchor switch
        {
            NoticeAnchor.BottomLeft => usable.Left,
            NoticeAnchor.BottomRight => usable.Right - width,
            _ => usable.Left + (usable.Width - width) / 2
        };
        int y = anchor == NoticeAnchor.TopCenter ? usable.Top : usable.Bottom - height;
        return new(x, y, width, height);
    }
}
