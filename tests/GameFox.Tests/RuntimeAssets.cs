using System.Windows.Media.Imaging;

namespace GameFox.Tests;

internal static class RuntimeAssets
{
    internal static void Check(string sourceRoot, GroupReport report)
    {
        (string File, string Text)[] scripts = [
            ("ChatAdapter.js", BrowserScripts.Chat),
            ("InspectPage.js", BrowserScripts.InspectPage),
            ("SetupAdapter.js", BrowserScripts.Setup),
            ("SignOut.js", BrowserScripts.SignOut),
            ("ServiceAdapter.js", BrowserScripts.Service)
        ];
        var projectDirectory = Path.Combine(sourceRoot, "src", "GameFox");
        var scriptDirectory = Path.Combine(projectDirectory, "Transport", "Scripts");
        // Older target checkouts keep all four scripts in the project root.
        if (!Directory.Exists(scriptDirectory)) scriptDirectory = projectDirectory;
        foreach (var script in scripts) {
            var source = Path.Combine(scriptDirectory, script.File);
            report.Check($"{script.File} loads verbatim from GameFox.dll", File.Exists(source) && script.Text == File.ReadAllText(source));
        }
        var bundle = Path.GetDirectoryName(typeof(BrowserScripts).Assembly.Location)!;
        report.Check("The bundle contains no loose browser scripts", !Directory.EnumerateFiles(bundle, "*.js").Any());
        report.Check("Private data resolves beside the executable", GameFoxApplication.PrivateDirectory == Path.Combine(bundle, "private"));
        CheckFoxIdentity(bundle, report);
    }

    static void CheckFoxIdentity(string bundle, GroupReport report)
    {
        var assembly = typeof(GameFoxApplication).Assembly;
        // Earlier target revisions predate the desktop identity contract.
        if (assembly.GetName().Version < new Version(0, 8, 0)) return;
        foreach (var (name, width, height) in new[] { ("main", 294, 261), ("preferences", 180, 160) }) {
            using var stream = assembly.GetManifestResourceStream($"GameFox.Assets.fox-header-{name}.png")
                ?? throw new InvalidDataException($"Missing embedded {name} fox header.");
            using var header = new Bitmap(stream);
            report.Check($"The {name} fox header loads at its intended aspect ratio with transparent corners",
                header.Size == new Size(width, height) && header.GetPixel(0, 0).A == 0 &&
                header.GetPixel(width - 1, height - 1).A == 0 && header.GetPixel(width / 2, height / 2).A >= 250);
        }

        using var ico = assembly.GetManifestResourceStream("GameFox.Assets.GameFox.ico")
            ?? throw new InvalidDataException("Missing embedded GameFox icon.");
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
            using var executable = Icon.ExtractIcon(Path.Combine(bundle, "GameFox.exe"), 0, size);
            using var actual = executable?.ToBitmap();
            report.Check($"Windows extracts the same {size}-pixel fox from GameFox.exe as the desktop resource",
                actual != null && actual.Size == new Size(size, size) && expected.Size == actual.Size &&
                Enumerable.Range(0, size).All(y => Enumerable.Range(0, size).All(x =>
                    actual.GetPixel(x, y) == expected.GetPixel(x, y))));
        }
    }
}
