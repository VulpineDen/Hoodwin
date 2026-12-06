using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class GameHost
{
    internal const int FreezeMessage = 0x8000 + 0x71;
    internal static readonly TimeSpan FreezeDuration = TimeSpan.FromSeconds(7);

    internal static void Run(ProbeSession session)
    {
        using var form = new GameForm(session);
        try
        {
            System.Windows.Forms.Application.Run(form);
        }
        finally
        {
            session.StopChild();
        }
    }

    private sealed class GameForm : Form
    {
        private readonly ProbeSession session;
        private readonly Button freezeButton = new();
        private readonly Label status = new();
        private readonly Label clock = new();
        private readonly System.Windows.Forms.Timer heartbeat = new() { Interval = 250 };
        private int freezeNumber;
        private bool freezing;

        internal GameForm(ProbeSession session)
        {
            this.session = session;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "GameFox probe — synthetic game";
            ClientSize = new Size(720, 470);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(34, 52, 65);
            ForeColor = Color.White;

            var guide = new Label
            {
                Location = new Point(24, 10), Size = new Size(665, 40),
                Text = "Alt+Tab: click the companion window, then click the chat field, type a draft and press Alt+Tab once."
            };
            freezeButton.Text = "Freeze game for 7 seconds";
            freezeButton.SetBounds(24, 54, 220, 32);
            freezeButton.UseVisualStyleBackColor = true;
            freezeButton.ForeColor = SystemColors.ControlText;
            freezeButton.Click += (_, _) => FreezeGame();
            clock.SetBounds(260, 62, 370, 26);
            status.SetBounds(24, 95, 665, 38);
            status.Text = "Freeze test: watch the reply for two seconds, then click the chat field while the game clock is stopped.";
            Controls.AddRange([guide, freezeButton, clock, status]);
            heartbeat.Tick += (_, _) => UpdateClock();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int clipChildren = 0x02000000;
                var parameters = base.CreateParams;
                parameters.Style |= clipChildren;
                return parameters;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            session.WriteHandle("game", Handle);
            session.WriteHandle("freezeButton", freezeButton.Handle);
            UpdateClock();
            heartbeat.Start();
            session.StartChild(Handle);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == FreezeMessage && session.Automatic)
            {
                FreezeGame();
                return;
            }
            base.WndProc(ref message);
        }

        private void UpdateClock() => clock.Text = $"Game clock   {DateTime.Now:HH:mm:ss.fff}";

        private void FreezeGame()
        {
            if (freezing) return;
            freezing = true;
            try
            {
                freezeButton.Focus();
                UpdateClock();
                status.Text = "GAME FROZEN — watch two seconds, then click inside the chat field. The game resumes automatically.";
                status.Refresh();
                clock.Refresh();
                freezeNumber++;
                var focus = GetFocus();
                session.Log("freeze.start", $"trial={freezeNumber} ms={FreezeDuration.TotalMilliseconds:F0} buttonFocused={focus == freezeButton.Handle} focus={focus}");
                // Deliberately stop the game's message loop without pumping. The child process keeps running.
                Thread.Sleep(FreezeDuration);
                session.Log("freeze.end", $"trial={freezeNumber}");
                status.Text = $"Trial {freezeNumber} finished. You can repeat the freeze or test Alt+Tab again.";
                UpdateClock();
            }
            finally
            {
                freezing = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) heartbeat.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        private static extern nint GetFocus();
    }
}
