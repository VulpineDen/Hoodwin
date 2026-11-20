namespace GameFox.Tests;

internal static class RuntimeAssets
{
    internal static void Check(string sourceRoot, GroupReport report)
    {
        (string File, string Text)[] scripts = [
            ("ChatAdapter.js", BrowserScripts.Chat),
            ("InspectPage.js", BrowserScripts.InspectPage),
            ("SetupAdapter.js", BrowserScripts.Setup),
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
    }
}
