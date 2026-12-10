using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Hoodwin.Setup
{
    internal static class Recovery
    {
        const int CancelColumn = 5, ActionColumn = 9, RecheckColumn = 21, EvergreenDownloadColumn = 23;
        internal static Version MinimumVcVersion()
        {
            using (var reader = new StreamReader(typeof(Recovery).Assembly.GetManifestResourceStream("vc-minimum")))
                return Version.Parse(reader.ReadToEnd().Trim());
        }

        internal static string Component(int code)
        {
            switch (code)
            {
                case Package.DotNetError: return ".NET Desktop Runtime 10 (Windows x64)";
                case Package.WebViewError: return "Microsoft Edge WebView2 Evergreen Runtime";
                case Package.VcError: return "Microsoft Visual C++ v14 Redistributable (x64) ≥ " + MinimumVcVersion();
                default: throw new ArgumentOutOfRangeException("code");
            }
        }

        static string Download(int code)
        {
            switch (code)
            {
                case Package.DotNetError: return "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
                case Package.WebViewError: return "https://developer.microsoft.com/microsoft-edge/webview2/#download-section";
                case Package.VcError: return "https://aka.ms/vc14/vc_redist.x64.exe";
                default: throw new ArgumentOutOfRangeException("code");
            }
        }

        internal static int Show(string tag, int code)
        {
            string[] row = Language.ForTag(tag);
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
                layout.Controls.Add(new Label { Text = row[ActionColumn], MaximumSize = new Size(contentWidthDip, 0), AutoSize = true });
                if (code == Package.WebViewError)
                    layout.Controls.Add(new Label { Text = row[EvergreenDownloadColumn], MaximumSize = new Size(contentWidthDip, 0), AutoSize = true });
                var link = new LinkLabel { Text = url, AutoSize = true, MaximumSize = new Size(contentWidthDip, 0) };
                link.LinkClicked += delegate {
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch (Win32Exception) { MessageBox.Show(dialog, url, "Hoodwin"); }
                };
                layout.Controls.Add(link);
                var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
                var retry = new Button { Text = row[RecheckColumn], AutoSize = true, DialogResult = DialogResult.Retry };
                var cancel = new Button { Text = row[CancelColumn], AutoSize = true, DialogResult = DialogResult.Cancel };
                buttons.Controls.Add(retry); buttons.Controls.Add(cancel);
                layout.Controls.Add(buttons); dialog.Controls.Add(layout);
                dialog.AcceptButton = retry; dialog.CancelButton = cancel;
                return dialog.ShowDialog() == DialogResult.Retry ? 0 : code;
            }
        }
    }
}
