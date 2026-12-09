using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Hoodwin.Setup
{
    // The chosen folder may contain other files. Move only this release's owned paths.
    internal sealed class ProgramFiles
    {
        const string OwnerFile = ".hoodwin-owner";
        const string ScratchOwner = ".hoodwin-scratch-owner";
        readonly string root, staged, previous, journal, owner;
        readonly HashSet<string> files;

        internal ProgramFiles(string destination, string sid)
        {
            root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(destination) || root.Length <= Path.GetPathRoot(destination).TrimEnd('\\').Length ||
                root.StartsWith(@"\\", StringComparison.Ordinal))
                throw new IOException("Choose a local installation directory.");
            owner = Package.Name + "\n" + new SecurityIdentifier(sid).Value;
            staged = Path.Combine(root, ".hoodwin-stage");
            previous = Path.Combine(root, ".hoodwin-previous");
            journal = Path.Combine(root, ".hoodwin-transaction");
            using (var input = new StreamReader(typeof(ProgramFiles).Assembly.GetManifestResourceStream("inventory")))
                files = new HashSet<string>(input.ReadToEnd().Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
                    StringComparer.OrdinalIgnoreCase);
            files.Add(OwnerFile);
        }

        internal static void OrdinaryPath(string path)
        {
            for (var item = new DirectoryInfo(path); item != null; item = item.Parent)
            {
                try
                {
                    if ((File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Linked installation path: " + item.FullName);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        static void MoveFile(string source, string destination)
        {
            const int transientAttempts = 20, retryMilliseconds = 150;
            const int accessDenied = 5, sharingViolation = 32, lockViolation = 33;
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(source, destination); return; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    int error = ex.HResult & 0xffff;
                    if (attempt >= transientAttempts && (error == sharingViolation || error == lockViolation))
                        throw new SetupFailure(Package.FileInUse, Path.GetFileName(source));
                    if (attempt >= transientAttempts || (error != accessDenied && error != sharingViolation && error != lockViolation)) throw;
                    Thread.Sleep(retryMilliseconds);
                }
            }
        }

        void ValidateContents(string directory, string relative)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                string name = Path.Combine(relative, Path.GetFileName(entry));
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked program file: " + name);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!files.Any(file => file.StartsWith(name + "\\", StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("Unexpected program directory: " + name);
                    ValidateContents(entry, name);
                }
                else if (name != ScratchOwner && !files.Contains(name)) throw new IOException("Unexpected program file: " + name);
            }
        }

        void CheckOwned(string path)
        {
            OrdinaryPath(path);
            if (!Directory.Exists(path)) return;
            var marker = Path.Combine(path, ScratchOwner);
            OrdinaryPath(marker);
            if (!File.Exists(marker) || File.ReadAllText(marker) != owner)
                throw new IOException("This directory does not belong to this Hoodwin installation: " + path);
            ValidateContents(path, "");
        }

        void CreateScratch(string folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ScratchOwner), owner);
        }

        internal bool HasOwnerMarker()
        {
            string marker = Path.Combine(root, OwnerFile);
            OrdinaryPath(marker);
            bool installed = File.Exists(marker);
            if (installed && File.ReadAllText(marker) != owner) throw new IOException("This folder belongs to a different Hoodwin installation or Windows user.");
            return installed;
        }

        bool IsInstalled()
        {
            bool installed = HasOwnerMarker();
            foreach (string name in files)
            {
                string path = Path.Combine(root, name);
                OrdinaryPath(path);
                if (Directory.Exists(path) || (!installed && File.Exists(path)))
                    throw new IOException("A file or directory already occupies " + path);
            }
            return installed;
        }

        void Transfer(string source, string target, string name)
        {
            string from = Path.Combine(source, name), to = Path.Combine(target, name);
            OrdinaryPath(from);
            OrdinaryPath(to);
            if (!File.Exists(from)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            MoveFile(from, to);
        }

        void RetireRuntime()
        {
            foreach (string name in files.OrderBy(name => name != "Hoodwin.exe")) Transfer(root, previous, name);
        }

        internal static void TryRemoveEmptyDirectory(string directory)
        {
            OrdinaryPath(directory);
            // Once the files are gone, an open folder or a player's own file
            // can keep the directory in place without invalidating the removal.
            const int currentDirectory = 16, sharingViolation = 32, lockViolation = 33, directoryNotEmpty = 145;
            try { Directory.Delete(directory, false); }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException ex) when ((ex.HResult & 0xffff) == currentDirectory ||
                (ex.HResult & 0xffff) == sharingViolation || (ex.HResult & 0xffff) == lockViolation ||
                (ex.HResult & 0xffff) == directoryNotEmpty) { }
        }

        void RemoveEmptyRuntimeDirectories()
        {
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in files)
                for (string part = Path.GetDirectoryName(name); !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                    directories.Add(Path.Combine(root, part));
            foreach (string dir in directories.OrderByDescending(path => path.Length))
                TryRemoveEmptyDirectory(dir);
        }

        void RemoveOwned(string directory)
        {
            CheckOwned(directory);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        string Pending()
        {
            OrdinaryPath(journal);
            if (!File.Exists(journal)) return null;
            string[] lines = File.ReadAllText(journal).Split('\n');
            if (lines.Length != 3 || lines[0] + "\n" + lines[1] != owner ||
                (lines[2] != "first" && lines[2] != "replace" && lines[2] != "remove"))
                throw new IOException("Unrecognized Hoodwin maintenance record.");
            return lines[2];
        }

        void Begin(string kind)
        {
            using (var output = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(owner + "\n" + kind);
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
        }

        internal void Recover()
        {
            OrdinaryPath(root);
            string pending = Pending();
            if (pending == null) return;
            CheckOwned(previous);
            if (pending != "remove")
            {
                CheckOwned(staged);
                if (!Directory.Exists(staged)) throw new IOException("Missing recovery inventory.");
                // Each new file absent from the stage was already moved into the installation.
                foreach (string name in files.OrderBy(name => name != "Hoodwin.exe"))
                    if (!File.Exists(Path.Combine(staged, name))) Transfer(root, staged, name);
            }
            foreach (string name in files.OrderBy(name => name == "Hoodwin.exe")) Transfer(previous, root, name);
            File.Delete(journal);
            RemoveOwned(staged);
            RemoveOwned(previous);
            RemoveEmptyRuntimeDirectories();
        }

        internal void Prepare(Stream payload)
        {
            OrdinaryPath(root);
            Directory.CreateDirectory(root);
            if (Pending() != null) throw new IOException("Recover the interrupted transaction first.");
            bool installed = IsInstalled();
            RemoveOwned(previous);
            RemoveOwned(staged);
            CreateScratch(staged);
            File.WriteAllText(Path.Combine(staged, OwnerFile), owner);
            try
            {
                var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var zip = new ZipArchive(payload, ZipArchiveMode.Read, true))
                {
                    foreach (var entry in zip.Entries)
                    {
                        string name = entry.FullName.Replace('/', '\\');
                        if (!files.Contains(name) || name == OwnerFile || !written.Add(name) ||
                            Path.IsPathRooted(name) || name.Split('\\').Contains(".."))
                            throw new InvalidDataException("Invalid package member: " + name);
                        string path = Path.Combine(staged, name);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using (Stream source = entry.Open())
                        using (var target = new FileStream(path, FileMode.CreateNew)) source.CopyTo(target);
                    }
                }
                if (written.Count != files.Count - 1) throw new InvalidDataException("Incomplete runtime.");
                CreateScratch(previous);
                Begin(installed ? "replace" : "first");
                if (installed) RetireRuntime();
                foreach (string name in files.OrderBy(name => name == "Hoodwin.exe")) Transfer(staged, root, name);
            }
            catch { Recover(); RemoveOwned(staged); throw; }
        }

        internal void PrepareRemoval()
        {
            if (!IsInstalled()) throw new DirectoryNotFoundException(root);
            RemoveOwned(previous);
            CreateScratch(previous);
            Begin("remove");
            try { RetireRuntime(); } catch { Recover(); throw; }
        }

        internal void Commit()
        {
            if (Pending() == null) throw new IOException("Missing Hoodwin maintenance record.");
            // After this point, interruption leaves only an owned backup for the next cleanup.
            File.Delete(journal);
            RemoveOwned(previous);
            RemoveOwned(staged);
            RemoveEmptyRuntimeDirectories();
        }
    }
}
