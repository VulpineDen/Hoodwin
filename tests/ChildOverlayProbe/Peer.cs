using System.Drawing;
using System.Windows.Forms;

internal static class Peer
{
    internal static void Run(ProbeSession session)
    {
        using var form = new Form
        {
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            Text = "GameFox probe — Alt+Tab companion",
            StartPosition = FormStartPosition.Manual,
            ClientSize = new Size(355, 170),
            BackColor = Color.FromArgb(33, 75, 58), ForeColor = Color.White
        };
        if (Screen.PrimaryScreen is { } primary)
        {
            var workArea = primary.WorkingArea;
            form.Location = new Point(Math.Max(workArea.Left, workArea.Right - form.Width - 24), workArea.Top + 48);
        }
        var prompt = new Label
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Click here first to make this the previous window.\r\n\r\n" +
                   "Then click the chat field in the synthetic game, type a draft and press Alt+Tab once. " +
                   "Check which window comes to the front."
        };
        form.Controls.Add(prompt);
        form.Shown += (_, _) => session.WriteHandle("peer", form.Handle);
        form.Activated += (_, _) => session.Log("peer.activated");
        form.Deactivate += (_, _) => session.Log("peer.deactivated");
        System.Windows.Forms.Application.Run(form);
    }
}
