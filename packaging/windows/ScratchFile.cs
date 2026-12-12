using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Hoodwin.Setup
{
    internal static class ScratchFile
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, FileMode creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass,
            ref uint disposition, uint size);

        internal static void Delete(string path, bool directory = false)
        {
            try
            {
                if (directory) Directory.Delete(path, false);
                else File.Delete(path);
            }
            catch (UnauthorizedAccessException) when ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            {
                UnlinkReadOnly(path, directory);
            }
        }

        internal static void UnlinkReadOnly(string path, bool directory)
        {
            // Unlink only this name. Clearing ReadOnly would also change every other hard link.
            const uint deleteAccess = 0x10000, openReparsePoint = 0x200000, backupSemantics = 0x2000000;
            const int fileDispositionInfoEx = 21;
            const uint delete = 0x1, posixSemantics = 0x2, ignoreReadOnly = 0x10;
            using (var file = CreateFileW(path, deleteAccess, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero))
            {
                if (file.IsInvalid) throw DeleteError(path, Marshal.GetLastWin32Error());
                uint flags = delete | posixSemantics | ignoreReadOnly;
                if (!SetFileInformationByHandle(file, fileDispositionInfoEx, ref flags, sizeof(uint)))
                    throw DeleteError(path, Marshal.GetLastWin32Error());
            }
        }

        static IOException DeleteError(string path, int error)
        {
            var failure = new Win32Exception(error);
            return new IOException(path + ": " + failure.Message, failure);
        }
    }
}
