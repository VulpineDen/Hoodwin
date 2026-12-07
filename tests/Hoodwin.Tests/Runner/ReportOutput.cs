using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Used by the Windows PowerShell runner and the standalone HTML exporter.
public static class HoodwinReportOutput
{
    const uint ReplaceExisting = 1;
    const uint PosixRenameSemantics = 2;
    const int FileRenameInfoEx = 22;
    const uint GenericWriteAndDelete = 0x40000000 | 0x00010000;
    const int ErrorInvalidFunction = 1, ErrorNotSupported = 50, ErrorInvalidParameter = 87;
    const int StandardOutputHandle = -11;
    const uint EnableVirtualTerminalProcessing = 4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string source, string destination, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, FileMode creation, FileAttributes attributes, IntPtr template);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RenameInfo
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public int FileNameLength;
        public char FirstFileNameChar;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, IntPtr data, int length);

    static bool TryRenameWithReaders(SafeFileHandle file, string path)
    {
        // FILE_RENAME_INFO ends with an inline, variable-length UTF-16 path.
        char[] name = path.ToCharArray();
        int offset = Marshal.OffsetOf(typeof(RenameInfo), "FirstFileNameChar").ToInt32();
        var header = new RenameInfo { Flags = ReplaceExisting | PosixRenameSemantics,
            FileNameLength = name.Length * sizeof(char) };
        int length = Math.Max(Marshal.SizeOf(typeof(RenameInfo)), offset + header.FileNameLength + sizeof(char));
        IntPtr data = Marshal.AllocHGlobal(length);
        try {
            Marshal.StructureToPtr(header, data, false);
            Marshal.Copy(name, 0, IntPtr.Add(data, offset), name.Length);
            Marshal.WriteInt16(data, offset + header.FileNameLength, 0);
            if (SetFileInformationByHandle(file, FileRenameInfoEx, data, length)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == ErrorInvalidFunction || error == ErrorNotSupported || error == ErrorInvalidParameter)
                return false;
            throw new Win32Exception(error);
        } finally { Marshal.FreeHGlobal(data); }
    }

    public static void WriteFile(string path, string content)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
        using (var file = CreateFile(temporary, GenericWriteAndDelete, FileShare.Read | FileShare.Delete,
            IntPtr.Zero, FileMode.CreateNew, FileAttributes.Normal, IntPtr.Zero)) {
            if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try {
                using (var stream = new FileStream(file, FileAccess.Write)) {
                    byte[] bytes = Encoding.UTF8.GetBytes(content);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                    if (TryRenameWithReaders(file, path)) return;
                }
                // Older file systems can still publish with the original operation.
                if (!MoveFileEx(temporary, path, ReplaceExisting))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            } catch {
                file.Dispose();
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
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
