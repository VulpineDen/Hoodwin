using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Used by the Windows PowerShell runner and the standalone HTML exporter.
public static class GameFoxReportOutput
{
    const uint ReplaceExisting = 1;
    const int StandardOutputHandle = -11;
    const uint EnableVirtualTerminalProcessing = 4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string source, string destination, uint flags);

    public static void WriteFile(string path, string content)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
        try {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (!MoveFileEx(temporary, path, ReplaceExisting))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        } finally {
            // A cleanup error must not hide the original publication error.
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")]
    static extern bool GetConsoleMode(IntPtr handle, out uint mode);
    [DllImport("kernel32.dll")]
    static extern bool SetConsoleMode(IntPtr handle, uint mode);

    // Send only terminal controls to the console. The visible path travels
    // through PowerShell's normal success stream, including for in-shell '>'.
    public static void WriteLinkControl(string uri)
    {
        IntPtr output = GetStdHandle(StandardOutputHandle);
        uint original;
        if (!GetConsoleMode(output, out original)) return;
        bool enable = (original & EnableVirtualTerminalProcessing) == 0;
        if (enable && !SetConsoleMode(output, original | EnableVirtualTerminalProcessing)) return;
        try { Console.Write("\x1b]8;;" + uri + "\x1b\\"); }
        finally { if (enable) SetConsoleMode(output, original); }
    }
}
