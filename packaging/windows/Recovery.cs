using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Hoodwin.Setup
{
    internal static class Recovery
    {
        internal static string Component(int code)
        {
            if (code != Package.WebViewError) throw new ArgumentOutOfRangeException("code");
            return "Microsoft Edge WebView2 Evergreen Runtime";
        }

        static string Download(int code)
        {
            if (code != Package.WebViewError) throw new ArgumentOutOfRangeException("code");
            return "https://developer.microsoft.com/microsoft-edge/webview2/#download-section";
        }

        internal static int Show(string tag, int code)
        {
            var row = Language.ForTag(tag);
            string url = Download(code);
            const int contentWidthDip = 440, marginDip = 12;
            Application.EnableVisualStyles();
            using (var dialog = new Form { Text = "Hoodwin", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Font = SystemFonts.MessageBoxFont, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi })
            using (var title = new Font(dialog.Font, FontStyle.Bold))
            {
                var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(marginDip) };
                layout.Controls.Add(new Label { Text = Component(code), Font = title, AutoSize = true });
                layout.Controls.Add(new Label { Text = row["Prerequisite"], MaximumSize = new Size(contentWidthDip, 0), AutoSize = true });
                layout.Controls.Add(new Label { Text = row["EvergreenDownload"], MaximumSize = new Size(contentWidthDip, 0), AutoSize = true });
                var link = new LinkLabel { Text = url, AutoSize = true, MaximumSize = new Size(contentWidthDip, 0) };
                link.LinkClicked += delegate {
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch (Win32Exception) { MessageBox.Show(dialog, url, "Hoodwin"); }
                };
                layout.Controls.Add(link);
                var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
                var retry = new Button { Text = row["CheckAgain"], AutoSize = true, DialogResult = DialogResult.Retry };
                var cancel = new Button { Text = row["Cancel"], AutoSize = true, DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(retry); buttons.Controls.Add(cancel);
                layout.Controls.Add(buttons); dialog.Controls.Add(layout);
                dialog.AcceptButton = retry; dialog.CancelButton = cancel;
                return dialog.ShowDialog() == DialogResult.Retry ? 0 : code;
            }
        }
    }
}
