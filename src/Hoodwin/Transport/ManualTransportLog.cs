using System.Text;
using System.Text.Json;

internal static class ManualTransportLog
{
    const int MaxFileBytes = 256 * 1024;
    const byte LineFeed = (byte)'\n';

    internal static void Append(string directory, object entry)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "events.jsonl");
        long length = PrepareCurrentFile(path);
        byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry) + Environment.NewLine);
        if (line.Length > MaxFileBytes) return;
        if (length + line.Length > MaxFileBytes) File.Move(path, path + ".previous", overwrite: true);
        using var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        output.Write(line);
    }

    static long PrepareCurrentFile(string path)
    {
        if (!File.Exists(path)) return 0;
        byte[] tail;
        int first, count;
        using (var input = File.OpenRead(path))
        {
            long length = input.Length;
            if (length == 0) return 0;
            input.Position = length - 1;
            if (length <= MaxFileBytes && input.ReadByte() == LineFeed) return length;

            // Read one preceding byte to distinguish a complete first line from a partial one.
            int window = (int)Math.Min(length, MaxFileBytes + 1);
            input.Position = length - window;
            tail = new byte[window];
            input.ReadExactly(tail);
            first = length <= MaxFileBytes ? 0 : Array.IndexOf(tail, LineFeed) + 1;
            count = Math.Max(0, Array.LastIndexOf(tail, LineFeed) + 1 - first);
        }
        File.WriteAllBytes(path + ".tmp", tail.AsSpan(first, count));
        WindowsFileReplacement.Commit(path);
        return count;
    }
}
