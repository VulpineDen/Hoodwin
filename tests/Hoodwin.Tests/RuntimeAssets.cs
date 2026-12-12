using System.Windows.Media.Imaging;

namespace Hoodwin.Tests;

internal static class RuntimeAssets
{
    internal static void Check(string sourceRoot, GroupReport report)
    {
        (string File, string Text)[] scripts = [
            ("ChatAdapter.js", BrowserScripts.Chat),
            ("InspectPage.js", BrowserScripts.InspectPage),
            ("SetupAdapter.js", BrowserScripts.Setup),
            ("SignOut.js", BrowserScripts.SignOut)
        ];
        var projectDirectory = Path.Combine(sourceRoot, "src", "Hoodwin");
        var scriptDirectory = Path.Combine(projectDirectory, "Transport", "Scripts");
        // Older target checkouts keep the scripts in the project root.
        if (!Directory.Exists(scriptDirectory)) scriptDirectory = projectDirectory;
        var assembly = typeof(BrowserScripts).Assembly;
        var domPath = Path.Combine(scriptDirectory, "ChatGptDom.js");
        var projectionPath = Path.Combine(scriptDirectory, "MessageProjection.js");
        string? dom = File.Exists(domPath) ? File.ReadAllText(domPath) : null;
        string? projection = File.Exists(projectionPath) ? File.ReadAllText(projectionPath) : null;
        string Bound(string source, string arguments = "") =>
            "(dom => (\n" + source.TrimEnd().TrimEnd(';') + arguments + "\n))(" + dom + ")";
        foreach (var script in scripts) {
            string source = File.ReadAllText(Path.Combine(scriptDirectory, script.File));
            if (dom != null)
                Embedded(script.File, source);
            report.Check($"{script.File} loads from its embedded resources",
                script.Text == (dom == null ? source : Bound(source, script.File == "ChatAdapter.js" ? "(" + projection + ")()" : "")));
        }
        var adapter = File.ReadAllText(Path.Combine(scriptDirectory, "ServiceAdapter.js"));
        if (projection != null) {
            Embedded("ServiceAdapter.js", adapter);
            Embedded("MessageProjection.js", projection);
            if (dom != null)
                Embedded("ChatGptDom.js", dom);
            report.Check("The WebView receives the service adapter bound to the embedded message projection",
                BrowserScripts.Service == (dom == null ? adapter + "(" + projection + ")" : Bound(adapter, "(" + projection + ")")));
        } else {
            report.Check("The original single-file service adapter loads verbatim", BrowserScripts.Service == adapter);
        }
        var bundle = Path.GetDirectoryName(assembly.Location)!;
        report.Check("The bundle contains no loose browser scripts", !Directory.EnumerateFiles(bundle, "*.js").Any());
#if HOODWIN_SHARED_PROFILE
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        report.Check("Application data resolves to the current Windows user's Hoodwin folder",
            HoodwinProfile.CurrentUser().Root == Path.Combine(local, "Hoodwin"));
#else
        report.Check("Private data resolves beside the executable", HoodwinApplication.PrivateDirectory == Path.Combine(bundle, "private"));
#endif
        CheckFoxIdentity(bundle, report);

        void Embedded(string file, string source)
        {
            using var stream = assembly.GetManifestResourceStream("Hoodwin." + file);
            using var reader = stream == null ? null : new StreamReader(stream);
            report.Check($"{file} is embedded verbatim in Hoodwin.dll", reader?.ReadToEnd() == source);
        }
    }

    static void CheckFoxIdentity(string bundle, GroupReport report)
    {
        var assembly = typeof(HoodwinApplication).Assembly;
        // Earlier target revisions predate the desktop identity contract.
        if (assembly.GetName().Version < new Version(0, 8, 0)) return;
        foreach (var (name, width, height) in new[] { ("main", 294, 261), ("preferences", 180, 160) }) {
            using var stream = assembly.GetManifestResourceStream($"Hoodwin.Assets.fox-header-{name}.png")
                ?? throw new InvalidDataException($"Missing embedded {name} fox header.");
            using var header = new Bitmap(stream);
            report.Check($"The {name} fox header loads at its intended aspect ratio with transparent corners",
                header.Size == new Size(width, height) && header.GetPixel(0, 0).A == 0 &&
                header.GetPixel(width - 1, height - 1).A == 0 && header.GetPixel(width / 2, height / 2).A >= 250);
        }

        using var ico = assembly.GetManifestResourceStream("Hoodwin.Assets.Hoodwin.ico")
            ?? throw new InvalidDataException("Missing embedded Hoodwin icon.");
        var decoder = new IconBitmapDecoder(ico, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        int[] sizes = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256];
        report.Check("The application ICO includes native frames for tray, desktop and high-DPI sizes",
            sizes.All(size => decoder.Frames.Any(frame => frame.PixelWidth == size && frame.PixelHeight == size)));

        foreach (var size in new[] { 16, 32, 256 }) {
            var frame = decoder.Frames.Single(frame => frame.PixelWidth == size);
            var png = new PngBitmapEncoder();
            png.Frames.Add(frame);
            using var stream = new MemoryStream();
            png.Save(stream);
            stream.Position = 0;
            using var expected = new Bitmap(stream);
            using var executable = Icon.ExtractIcon(Path.Combine(bundle, "Hoodwin.exe"), 0, size);
            using var actual = executable?.ToBitmap();
            report.Check($"Windows extracts the same {size}-pixel fox from Hoodwin.exe as the desktop resource",
                actual != null && actual.Size == new Size(size, size) && expected.Size == actual.Size &&
                Enumerable.Range(0, size).All(y => Enumerable.Range(0, size).All(x =>
                    actual.GetPixel(x, y) == expected.GetPixel(x, y))));
        }
    }
}
