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
        foreach (var script in scripts) {
            var source = Path.Combine(scriptDirectory, script.File);
            report.Check($"{script.File} loads verbatim from Hoodwin.dll", File.Exists(source) && script.Text == File.ReadAllText(source));
        }
        var assembly = typeof(BrowserScripts).Assembly;
        var adapter = File.ReadAllText(Path.Combine(scriptDirectory, "ServiceAdapter.js"));
        var projectionPath = Path.Combine(scriptDirectory, "MessageProjection.js");
        if (File.Exists(projectionPath)) {
            var projection = File.ReadAllText(projectionPath);
            foreach (var (file, source) in new[] { ("ServiceAdapter.js", adapter), ("MessageProjection.js", projection) }) {
                using var stream = assembly.GetManifestResourceStream("Hoodwin." + file);
                using var reader = stream == null ? null : new StreamReader(stream);
                report.Check($"{file} is embedded verbatim in Hoodwin.dll", reader?.ReadToEnd() == source);
            }
            report.Check("The WebView receives the service adapter bound to the embedded message projection",
                BrowserScripts.Service == adapter + "(" + projection + ")");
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
