using System;
using System.Drawing;
using System.Windows.Forms;

namespace Hoodwin.Setup
{
    internal static class FileConflictDialog
    {
        const int TextWidthDip = 440, MarginDip = 12;

        sealed class WizardWindow : IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal WizardWindow(IntPtr handle) { Handle = handle; }
        }

        internal static ConflictDecision Show(string tag, string path, IntPtr wizardHandle)
        {
            var row = Language.ForTag(tag);
            Application.EnableVisualStyles();
            using (var dialog = new Form { Text = "Hoodwin", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Font = SystemFonts.MessageBoxFont, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi })
            {
                var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(MarginDip) };
                layout.Controls.Add(new Label { Text = row["ConflictPrompt"], MaximumSize = new Size(TextWidthDip, 0), AutoSize = true });
                layout.Controls.Add(new TextBox { Text = path, ReadOnly = true, Width = TextWidthDip, TabStop = true,
                    AccessibleName = row["ConflictPrompt"] });
                layout.Controls.Add(new Label { Text = row["RememberReplaceAll"], MaximumSize = new Size(TextWidthDip, 0), AutoSize = true });

                var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
                var replace = new Button { Text = row["ReplaceOnce"], AutoSize = true, DialogResult = DialogResult.OK };
                var all = new Button { Text = row["ReplaceAll"], AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = row["Cancel"], AutoSize = true, DialogResult = DialogResult.Cancel };
                var choice = ConflictDecision.Cancel;
                replace.Click += delegate { choice = ConflictDecision.Replace; };
                all.Click += delegate { choice = ConflictDecision.ReplaceAll; };
                buttons.Controls.Add(replace);
                buttons.Controls.Add(all);
                buttons.Controls.Add(cancel);
                layout.Controls.Add(buttons);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = cancel;
                dialog.CancelButton = cancel;
                dialog.Shown += delegate { cancel.Select(); };
                return dialog.ShowDialog(new WizardWindow(wizardHandle)) == DialogResult.OK ? choice : ConflictDecision.Cancel;
            }
        }
    }
}
