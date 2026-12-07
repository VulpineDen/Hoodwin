using System.Text.Json;

internal sealed record OpenClawReasoning(string[] Levels, string? Level, string? Effective)
{
    internal const string Reset = "reset";
    internal bool Allows(string effort) => Levels.Length > 0 && (effort == Reset || Levels.Contains(effort));

    internal static OpenClawReasoning Read(JsonElement row)
    {
        var levels = OpenClawChannel.Items(row.Member("thinkingLevels")).Select(entry => entry.Field("id"))
            .OfType<string>().Where(id => id.Length > 0).Distinct().ToArray();
        var current = row.Field("thinkingLevel");
        return new(levels, current, row.Field("effectiveThinkingLevel") ?? current ?? row.Field("thinkingDefault"));
    }
}
