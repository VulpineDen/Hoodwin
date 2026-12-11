using System.Globalization;
using System.Text;
using System.Text.Json;

internal static class AgentIdentity
{
    public const string Fallback = "ChatGPT";
    internal const int MinNameRunes = 1;
    internal const int MaxNameRunes = 64;

    public static string? Validate(string? name)
    {
        const int maxRawNameCodeUnits = 256;
        if (string.IsNullOrWhiteSpace(name) || name.Length > maxRawNameCodeUnits) return null;
        if (name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)) return null;
        try { name = name.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return null; }
        name = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.EnumerateRunes().Count() is >= MinNameRunes and <= MaxNameRunes ? name : null;
    }

    public static string? ParseAcknowledgement(string response, string requestId)
    {
        const int AcknowledgementLines = 2;
        var lines = response.Trim().Replace("\r\n", "\n").Split('\n');
        return lines.Length == AcknowledgementLines && lines[0] == "HOODWIN_OK " + requestId
            ? Parse(lines[1]) : null;
    }

    // Optional metadata from the completed, request-associated service answer only.
    // Never read a name from ordinary response text or from another turn.
    public static string? Parse(string? response)
    {
        const int maxResponseCodeUnits = 16_384;
        if (response == null || response.Length > maxResponseCodeUnits) return null;
        const string prefix = "HOODWIN_NAME ";
        var fields = response.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (fields.Length != 1) return null;
        try { return Validate(JsonSerializer.Deserialize<string>(fields[0][prefix.Length..])); }
        catch (JsonException) { return null; }
    }
}
