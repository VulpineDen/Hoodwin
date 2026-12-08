internal static class LayoutChecks
{
    internal static NovaForm Create(string directory) =>
#if HOODWIN_SHARED_PROFILE
        new(new HoodwinProfile(directory), minimized: true) { Opacity = 0, ShowInTaskbar = false };
#else
        new(minimized: true) { Opacity = 0, ShowInTaskbar = false };
#endif

    internal static async Task RunAsync(NovaForm form, GroupReport report)
    {
        var controls = Descendants(form).OfType<FlowLayoutPanel>().Single();
        var reply = Descendants(form).OfType<TextBox>().Single(box => box.ReadOnly);
        foreach (var mode in new[] { "minimized", "normal", "minimum", "minimized_again", "restored" }) {
            bool minimized = mode.StartsWith("minimized", StringComparison.Ordinal);
            if (minimized) form.WindowState = FormWindowState.Minimized;
            else {
                form.WindowState = FormWindowState.Normal;
                form.Size = mode == "minimum" ? form.MinimumSize : new Size(1350, 900);
            }
            await Task.Delay(150);
            form.PerformLayout();
            bool allVisible = controls.Controls.Cast<Control>().All(c => controls.ClientRectangle.Contains(c.Bounds));
            report.Add(new {
                name = mode, width = form.ClientSize.Width, height = form.ClientSize.Height, replyHeight = reply.Height,
                buttonPanel = new { controls.Width, controls.Height },
                buttonBounds = controls.Controls.Cast<Control>().Select(c => new { c.Text, c.Left, c.Top, c.Width, c.Height }).ToArray(),
                windowState = form.WindowState.ToString(), buttonsWithinPanel = allVisible,
                pass = minimized ? form.WindowState == FormWindowState.Minimized : form.WindowState == FormWindowState.Normal && allVisible && reply.Height >= 100
            });
        }
    }

    static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
}
