using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Hoodwin.Setup
{
    internal static class Language
    {
        // The installer catalog supplies the LANGIDs and tags in the same order as the picker.
        internal static readonly Dictionary<string, int> Offered = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly List<Dictionary<string, string>> catalog = new List<Dictionary<string, string>>();

        static Language()
        {
            using (var input = new StreamReader(typeof(Language).Assembly.GetManifestResourceStream("languages")))
            {
                string[] columns = input.ReadLine().TrimStart('#').Split('|');
                string line;
                while ((line = input.ReadLine()) != null)
                {
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var fields = line.Split('|');
                    if (fields.Length != columns.Length) throw new InvalidDataException("Invalid language catalog row.");
                    var row = new Dictionary<string, string>();
                    for (int i = 0; i < columns.Length; i++) row.Add(columns[i], fields[i]);
                    Offered.Add(row["LanguageTag"], int.Parse(row["LangId"], CultureInfo.InvariantCulture));
                    catalog.Add(row);
                }
            }
        }

        internal static int SuggestForPlayer()
        {
            return Suggest(Path.Combine(Player.Profile, "settings.json"), WindowsPreferences());
        }

        internal static Dictionary<string, string> ForTag(string tag)
        {
            return catalog.First(row => string.Equals(row["LanguageTag"], tag, StringComparison.OrdinalIgnoreCase));
        }

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(uint processId);

        internal static int Pick(int suggested, uint wizardProcess)
        {
            Application.EnableVisualStyles();
            using (var artwork = typeof(Language).Assembly.GetManifestResourceStream("picker-fox"))
            using (var logo = Image.FromStream(artwork))
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var titleFont = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold))
            using (var dialog = new Form { Text = "Hoodwin", Icon = icon, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Font = SystemFonts.MessageBoxFont, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi })
            {
                const int pickerWidth = 340, margin = 16, logoSize = 44;
                var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
                var header = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill,
                    Margin = Padding.Empty, Padding = new Padding(margin, margin / 2, margin, margin / 2),
                    BackColor = SystemInformation.HighContrast ? SystemColors.Highlight : ColorTranslator.FromHtml("#24262D") };
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var prompt = new Label { AutoSize = true, Font = titleFont, Anchor = AnchorStyles.Left,
                    ForeColor = SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White };
                header.Controls.Add(prompt);
                header.Controls.Add(new PictureBox { Size = new Size(logoSize, logoSize), SizeMode = PictureBoxSizeMode.Zoom,
                    Image = logo, Margin = Padding.Empty, TabStop = false });
                var languages = new ComboBox { Width = pickerWidth, Margin = new Padding(margin, margin, margin, 0),
                    DropDownStyle = ComboBoxStyle.DropDownList, TabIndex = 0 };
                languages.Items.AddRange(catalog.Select(row => (object)row["NativeName"]).ToArray());
                var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, TabIndex = 1,
                    Margin = new Padding(margin, margin / 2, margin, margin) };
                var ok = new Button { AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { AutoSize = true, DialogResult = DialogResult.Cancel };
                languages.SelectedIndexChanged += delegate
                {
                    var selected = catalog[languages.SelectedIndex];
                    prompt.Text = selected["LanguagePrompt"];
                    languages.AccessibleName = prompt.Text;
                    cancel.Text = selected["Cancel"];
                    ok.Text = selected["OK"];
                };
                languages.SelectedIndex = catalog.FindIndex(row => Offered[row["LanguageTag"]] == suggested);
                buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
                layout.Controls.Add(header); layout.Controls.Add(languages); layout.Controls.Add(buttons);
                dialog.Controls.Add(layout);
                dialog.AcceptButton = ok; dialog.CancelButton = cancel;
                dialog.Shown += delegate
                {
                    dialog.WindowState = FormWindowState.Normal;
                    dialog.TopMost = true;
                    dialog.Activate();
                    languages.Focus();
                };
                // Let the player switch away normally after the initial prompt.
                dialog.Deactivate += delegate { dialog.TopMost = false; };
                dialog.FormClosing += delegate
                {
                    if (dialog.DialogResult == DialogResult.OK)
                        AllowSetForegroundWindow(wizardProcess);
                };
                return dialog.ShowDialog() == DialogResult.OK ? Offered[catalog[languages.SelectedIndex]["LanguageTag"]] : 0;
            }
        }

        const uint MuiLanguageName = 8;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserPreferredUILanguages(uint flags, out uint count, [Out] char[] buffer, ref uint length);

        internal static IEnumerable<string> WindowsPreferences()
        {
            uint count, length = 0;
            GetUserPreferredUILanguages(MuiLanguageName, out count, null, ref length);
            if (length > 0)
            {
                var buffer = new char[length];
                if (GetUserPreferredUILanguages(MuiLanguageName, out count, buffer, ref length))
                    return new string(buffer).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            }
            return new string[] { CultureInfo.CurrentUICulture.Name };
        }

        internal static int Suggest(string settings, IEnumerable<string> windows)
        {
            int id;
            try
            {
                if (File.Exists(settings))
                {
                    var json = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(settings));
                    object tag;
                    if (json != null && json.TryGetValue("UiLanguage", out tag) && tag is string && Offered.TryGetValue((string)tag, out id)) return id;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException) { }
            foreach (string preference in windows)
            {
                string tag = preference;
                if (tag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) || tag.Equals("zh-SG", StringComparison.OrdinalIgnoreCase))
                    tag = "zh-Hans";
                while (!String.IsNullOrEmpty(tag))
                {
                    if (Offered.TryGetValue(tag, out id)) return id;
                    int separator = tag.LastIndexOf('-');
                    tag = separator < 0 ? null : tag.Substring(0, separator);
                }
            }
            return Offered["en"];
        }
    }
}
