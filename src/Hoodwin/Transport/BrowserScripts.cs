internal static class BrowserScripts
{
    public static string Chat { get; } = Read("ChatAdapter.js");
    public static string InspectPage { get; } = Read("InspectPage.js");
    public static string Setup { get; } = Read("SetupAdapter.js");
    public static string SignOut { get; } = Read("SignOut.js");
    public static string Service { get; } = Read("ServiceAdapter.js");

    static string Read(string name)
    {
        using var stream = typeof(BrowserScripts).Assembly.GetManifestResourceStream("Hoodwin." + name)
            ?? throw UiMessage.Resource("MissingBrowserScript", name).AsException(text => new InvalidOperationException(text));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
