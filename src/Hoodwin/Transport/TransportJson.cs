using System.Text.Json;

internal static class TransportJson
{
    public static JsonElement Member(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    public static string? Field(this JsonElement value, string key) =>
        value.Member(key) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;

    public static long? Number(this JsonElement value, string key) =>
        value.Member(key) is { ValueKind: JsonValueKind.Number } field && field.TryGetInt64(out var number) ? number : null;

    public static bool Flag(this JsonElement value, string key) => value.Member(key).ValueKind == JsonValueKind.True;
}
