using System.Text.Json;

internal sealed class GroupReport(string group, string directory)
{
    readonly List<JsonElement> results = [];

    public void Add(object item)
    {
        var row = JsonSerializer.SerializeToElement(item);
        results.Add(row);
        File.AppendAllText(Path.Combine(directory, "checks.jsonl"), row.GetRawText() + Environment.NewLine);
    }

    public void Check(string name, bool pass)
    {
        Add(new { name, pass });
        if (!pass) throw new InvalidOperationException(name);
    }

    public int Finish(Exception? error)
    {
        bool passed = error == null && results.Count > 0 && results.All(row => row.GetProperty("pass").GetBoolean());
        var status = error switch {
            TimeoutException => "timed-out",
            EndOfStreamException => "incomplete",
            null when results.Count == 0 => "incomplete",
            _ when passed => "passed",
            _ => "failed"
        };
        var json = JsonSerializer.Serialize(new {
            group, status, error = error?.ToString(), results,
            hoodwinAssembly = typeof(SetupController).Assembly.Location,
            testVersion = typeof(GroupReport).Assembly.GetName().Version?.ToString()
        }, new JsonSerializerOptions { WriteIndented = true });
        var path = Path.Combine(directory, "group.json");
        File.WriteAllText(path + ".tmp", json);
        File.Move(path + ".tmp", path);
        return status switch { "passed" => 0, "incomplete" => 3, "timed-out" => 124, _ => 1 };
    }
}
