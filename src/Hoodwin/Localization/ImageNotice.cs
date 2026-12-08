namespace Hoodwin.Localization;

// Archive only the Hoodwin-owned reason and its arguments. Detail may be verbatim server output.
internal sealed record ImageNotice(string Key, string? Provider = null, int? HttpStatus = null,
    string? Detail = null, string? DetailKey = null)
{
    internal string? Render(string? fallback = null)
    {
        if (!UiLanguage.Current.Contains(Key) || DetailKey != null && !UiLanguage.Current.Contains(DetailKey)) return fallback;
        if (Key == "ImageHttp" && (HttpStatus == null || Provider == null)) return fallback;
        var summary = Key == "ImageHttp" ? UiLanguage.Format(Key, HttpStatus, Provider) : UiLanguage.Get(Key);
        var detail = DetailKey == null ? Detail : UiLanguage.Get(DetailKey);
        return string.IsNullOrEmpty(detail) ? summary : summary + " · " + detail;
    }

    internal ReceivedImage Missing(string id) => new(id, "unavailable", UnavailableReason: Render()) { Notice = this };
}
