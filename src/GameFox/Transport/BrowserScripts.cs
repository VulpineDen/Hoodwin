internal static class BrowserScripts
{
    public static string Chat { get; } = Read("ChatAdapter.js");
    public static string InspectPage { get; } = Read("InspectPage.js");
    public static string Setup { get; } = Read("SetupAdapter.js");
    public static string SignOut { get; } = Read("SignOut.js");
    public static string Service { get; } = Read("ServiceAdapter.js");

    static string Read(string name)
    {
        using var stream = typeof(BrowserScripts).Assembly.GetManifestResourceStream("GameFox." + name)
            ?? throw new InvalidOperationException($"Missing embedded browser script: {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
