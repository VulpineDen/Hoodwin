internal static class BrowserScripts
{
    static readonly string Dom = Read("ChatGptDom.js");
    static readonly string Projection = "(" + Read("MessageProjection.js") + ")";
    public static string Chat { get; } = Bind("ChatAdapter.js", Projection + "()");
    public static string InspectPage { get; } = Bind("InspectPage.js");
    public static string Setup { get; } = Bind("SetupAdapter.js");
    public static string SignOut { get; } = Bind("SignOut.js");
    public static string Service { get; } = Bind("ServiceAdapter.js", Projection);

    static string Bind(string name, string arguments = "") =>
        "(dom => (\n" + Read(name).TrimEnd().TrimEnd(';') + arguments + "\n))(" + Dom + ")";

    static string Read(string name)
    {
        using var stream = typeof(BrowserScripts).Assembly.GetManifestResourceStream("Hoodwin." + name)
            ?? throw UiMessage.Resource("MissingBrowserScript", name).AsException(text => new InvalidOperationException(text));
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
