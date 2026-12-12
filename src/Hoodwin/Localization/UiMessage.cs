namespace Hoodwin.Localization;

// Keep the arguments of a visible status until the owning operation replaces it.
// Literal arguments can contain arbitrary provider output or player text.
internal readonly struct UiMessage
{
    readonly string? key, literal;
    readonly object?[]? arguments;

    UiMessage(string? key, string? literal, object?[]? arguments) =>
        (this.key, this.literal, this.arguments) = (key, literal, arguments);

    internal static UiMessage Resource(string key, params object?[] arguments) => new(key, null, arguments);
    internal static UiMessage From(Exception error) => error switch
    {
        Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException => Resource("WebViewRuntimeRecovery",
            "https://developer.microsoft.com/microsoft-edge/webview2/#download-section"),
        _ => error.Data[typeof(UiMessage)] is UiMessage message ? message : error.Message
    };
    internal static UiMessage WithDetail(string key, Exception error) =>
        Resource("MessageDetail", Resource(key), From(error));

    internal T AttachTo<T>(T error) where T : Exception
    {
        error.Data[typeof(UiMessage)] = this;
        return error;
    }
    internal T AsException<T>(Func<string, T> create) where T : Exception => AttachTo(create(ToString()));
    public static implicit operator UiMessage(string? literal) => new(null, literal, null);
    public override string ToString() => key == null ? literal ?? "" :
        arguments is { Length: > 0 } ? UiLanguage.Format(key, arguments) : UiLanguage.Get(key);
}

internal class LocalizedIOException : IOException
{
    readonly UiMessage description;
    protected LocalizedIOException(UiMessage description) : base(description.ToString())
    {
        this.description = description;
        description.AttachTo(this);
    }

    public override string Message => description.ToString();
}
