using System.Diagnostics;

internal static class WindowsFolder
{
    public static void Open(string directory)
    {
        var folder = Directory.CreateDirectory(directory);
        using var process = Process.Start(new ProcessStartInfo(folder.FullName) { UseShellExecute = true, Verb = "open" });
    }
}
