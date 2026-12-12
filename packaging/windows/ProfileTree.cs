using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Hoodwin.Setup
{
    internal static class ProfileTree
    {
        const uint InvalidAttributes = uint.MaxValue;
        const int FileNotFound = 2, PathNotFound = 3, AccessDenied = 5, NoMoreFiles = 18;
        const string ExtendedPath = @"\\?\", ExtendedUncPath = @"\\?\UNC\";

        internal static void Delete(string directory)
        {
            // The caller has validated the absolute staged root. Use extended Win32 paths only for its tree.
            string path = directory.StartsWith(@"\\", StringComparison.Ordinal)
                ? ExtendedUncPath + directory.Substring(2) : ExtendedPath + directory;
            DeleteEntry(path, path.Length);
        }

        static void DeleteEntry(string path, int rootLength)
        {
            CheckParents(path, rootLength);
            uint value = GetFileAttributesW(path);
            if (value == InvalidAttributes)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == FileNotFound || error == PathNotFound) return;
                throw Failure(path, error);
            }

            var attributes = (FileAttributes)value;
            bool directory = (attributes & FileAttributes.Directory) != 0;
            if (directory && (attributes & FileAttributes.ReparsePoint) == 0)
            {
                foreach (string child in Entries(path)) DeleteEntry(path + "\\" + child, rootLength);
                CheckParents(path, rootLength);
            }

            bool removed = directory ? RemoveDirectoryW(path) : DeleteFileW(path);
            if (removed) return;
            int failure = Marshal.GetLastWin32Error();
            if (failure == FileNotFound || failure == PathNotFound) return;
            if (failure == AccessDenied && (attributes & FileAttributes.ReadOnly) != 0)
            {
                ScratchFile.UnlinkReadOnly(path, directory);
                return;
            }
            throw Failure(path, failure);
        }

        static void CheckParents(string path, int rootLength)
        {
            for (int separator = path.LastIndexOf('\\'); separator >= rootLength; separator = path.LastIndexOf('\\', separator - 1))
            {
                string parent = path.Substring(0, separator);
                uint attributes = GetFileAttributesW(parent);
                if (attributes == InvalidAttributes) throw Failure(parent, Marshal.GetLastWin32Error());
                if ((attributes & (uint)FileAttributes.ReparsePoint) != 0)
                    throw new SetupRejection(RejectionReason.LinkedPath, parent);
            }
        }

        static List<string> Entries(string directory)
        {
            var entries = new List<string>();
            Entry entry;
            using (var search = FindFirstFileW(directory + @"\*", out entry))
            {
                if (search.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == FileNotFound || error == PathNotFound) return entries;
                    throw Failure(directory, error);
                }

                do
                {
                    if (entry.Name != "." && entry.Name != "..") entries.Add(entry.Name);
                } while (FindNextFileW(search, out entry));
                int failure = Marshal.GetLastWin32Error();
                if (failure != NoMoreFiles) throw Failure(directory, failure);
            }
            return entries;
        }

        static IOException Failure(string path, int error)
        {
            var cause = new Win32Exception(error);
            return new IOException(cause.Message + Environment.NewLine + path, cause);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Entry
        {
            const int NameCapacity = 260, ShortNameCapacity = 14;
            public uint Attributes;
            public FileTime CreationTime, AccessTime, WriteTime;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = NameCapacity)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = ShortNameCapacity)] public string ShortName;
        }

        sealed class SearchHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SearchHandle() : base(true) { }
            protected override bool ReleaseHandle() { return FindClose(handle); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern SearchHandle FindFirstFileW(string path, out Entry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool FindNextFileW(SearchHandle search, out Entry entry);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool FindClose(IntPtr search);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool DeleteFileW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool RemoveDirectoryW(string path);
    }
}
