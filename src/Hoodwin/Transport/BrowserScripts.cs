internal static class BrowserScripts
{
    public static string Chat { get; } = Read("ChatAdapter.js");
    public static string InspectPage { get; } = Read("InspectPage.js");
    public static string Setup { get; } = Read("SetupAdapter.js");
    public static string SignOut { get; } = Read("SignOut.js");
    // Both resources are function expressions; bind the reader locally before passing a command.
    public static string Service { get; } = Read("ServiceAdapter.js") + "(" + Read("MessageProjection.js") + ")";

    static string Read(string name)
    {
        using var stream = typeof(BrowserScripts).Assembly.GetManifestResourceStream("Hoodwin." + name)
            ?? throw UiMessage.Resource("MissingBrowserScript", name).AsException(text => new InvalidOperationException(text));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
