using System.Globalization;

internal static class ProbeReport
{
    private sealed record Entry(DateTime Time, string Process, string Event, string Detail);

    public static void Write(string directory, IEnumerable<string> timeline)
    {
        var records = timeline.Select(line => line.Split('\t', 4))
            .Select(c => new Entry(DateTime.Parse(c[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), c[1], c[2], c[3]))
            .ToList();
        using var output = File.CreateText(Path.Combine(directory, "observations.md"));
        output.WriteLine("# Child overlay observations\n");
        var altTab = records.LastOrDefault(e => e.Event == "alt-tab-outcome");
        output.WriteLine($"Alt+Tab outcome: {altTab?.Detail ?? "See the foreground transitions in the timeline for this manual run."}\n");
        foreach (var start in records.Where(e => e.Event == "freeze.start"))
        {
            var end = records.FirstOrDefault(e => e.Event == "freeze.end" && e.Time > start.Time);
            if (end == null) { output.WriteLine("Game freeze started; its end was not recorded.\n"); continue; }
            output.WriteLine($"## Freeze at {start.Time:HH:mm:ss.fff} UTC\n");
            var click = records.FirstOrDefault(e => e.Event == "editor-click-attempt" && e.Time >= start.Time && e.Time < end.Time);
            var phases = click == null
                ? new[] { ("No editor click observed", start.Time, end.Time) }
                : new[] { ("Before click attempt", start.Time, click.Time), ("After click attempt", click.Time, end.Time) };
            output.WriteLine("| Interval | Duration | Source sequence | WPF sequence | Visible marker changes | Periodic screen samples |");
            output.WriteLine("| --- | ---: | --- | --- | --- | --- |");
            foreach (var (name, from, until) in phases)
            {
                var interval = records.Where(e => e.Time >= from && e.Time < until).ToList();
                output.WriteLine($"| {name} | {(until - from).TotalSeconds:F2} s | {Range("produced")} | {Range("applied")} | {Range("visible-seq")} | {Range("visible-sample")} |");
                string Range(string type)
                {
                    var events = interval.Where(e => e.Event == type).ToList();
                    return events.Count == 0 ? "None recorded" : $"{events[0].Detail} to {events[^1].Detail} ({events.Count})";
                }
            }
            output.WriteLine();
            var relevant = records.Where(e => e.Time >= start.Time && e.Time < end.Time.AddSeconds(1)
                && e.Event is "surface" or "editor-click-attempt" or "editor-mouse-down" or "editor-focus");
            foreach (var e in relevant)
                output.WriteLine($"- +{(e.Time - start.Time).TotalSeconds:F2} s: {e.Event} {e.Detail}");
            output.WriteLine();
        }
        output.WriteLine("The visible marker changes with the text and wraps after 255. An obscured or unreadable marker does not establish a frozen frame.");
        output.WriteLine("\n[Timestamped events from all processes](timeline.tsv)");
    }
}
