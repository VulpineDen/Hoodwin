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
    internal enum ConflictDecision { Cancel, Replace, ReplaceAll }

    internal sealed class ProgramFiles
    {
        const string OwnerFile = ".hoodwin-owner";
        const string ScratchOwner = ".hoodwin-scratch-owner";
        const string InventoryFormat = "inventory-v1";
        const string TransactionFormat = "transaction-v1";
        const string PublishSection = ":publish";
        const string NewDirectoriesSection = ":new-directories";
        const int OwnerLineCount = 2, FormatLine = OwnerLineCount, FirstRecordField = FormatLine + 1;
        const int PolicyLine = FirstRecordField, FirstInventoryPath = PolicyLine + 1;
        readonly string root, staged, previous, journal, cleanup, owner;
        readonly HashSet<string> incoming;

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
            cleanup = Path.Combine(root, ".hoodwin-cleanup");
            using (var input = new StreamReader(typeof(ProgramFiles).Assembly.GetManifestResourceStream("inventory")))
                incoming = InstallerInventory.Parse(input.ReadToEnd().Split(new[] {'\r', '\n'}, StringSplitOptions.RemoveEmptyEntries));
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

        static HashSet<string> Names(IEnumerable<string> names)
        {
            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        static IEnumerable<string> Sorted(IEnumerable<string> names)
        {
            return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
        }

        static bool Executable(string name)
        {
            return String.Equals(name, "Hoodwin.exe", StringComparison.OrdinalIgnoreCase);
        }

        void CheckFileLocation(string path)
        {
            OrdinaryPath(path);
            if (Directory.Exists(path)) throw new IOException("A directory already occupies " + path);
        }

        string[] ReadRecord(string path)
        {
            CheckFileLocation(path);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length < OwnerLineCount || lines[0] + "\n" + lines[1] != owner)
                throw new IOException("This record belongs to a different Hoodwin installation or Windows user: " + path);
            return lines;
        }

        string[] LegacyNames(string folder)
        {
            string uninstaller = Path.Combine(folder, "Uninstall.exe");
            CheckFileLocation(uninstaller);
            return LegacyInstallerInventory.Identify(uninstaller);
        }

        internal bool HasOwnerMarker()
        {
            return ReadRecord(Path.Combine(root, OwnerFile)) != null;
        }

        HashSet<string> InstalledFiles(string[] record, out bool remember, bool removing)
        {
            remember = false;
            if (record == null) return Names(new string[0]);
            HashSet<string> installed;
            if (record.Length == OwnerLineCount)
            {
                var known = LegacyNames(root);
                if (known == null && removing)
                    throw new IOException("Use the original Hoodwin uninstaller to remove this older installation.");
                installed = InstallerInventory.Parse(known ?? new string[0]);
            }
            else
            {
                if (record.Length <= FirstInventoryPath || record[FormatLine] != InventoryFormat ||
                    (record[PolicyLine] != "ask" && record[PolicyLine] != "replace-all"))
                    throw new IOException("Unrecognized Hoodwin installation inventory.");
                remember = record[PolicyLine] == "replace-all";
                installed = InstallerInventory.Parse(record.Skip(FirstInventoryPath));
            }
            installed.Add(OwnerFile);
            return installed;
        }

        // Retired files go to the backup. Published files come from the complete staging directory.
        sealed class Transaction
        {
            internal readonly HashSet<string> Retire, Publish, NewDirectories;
            internal Transaction(HashSet<string> retire, HashSet<string> publish, HashSet<string> newDirectories)
            {
                Retire = retire;
                Publish = publish;
                NewDirectories = newDirectories;
            }
        }

        static HashSet<string> JournalNames(IEnumerable<string> names)
        {
            var entries = names.ToList();
            bool includesMarker = entries.Remove(OwnerFile);
            var result = InstallerInventory.Parse(entries);
            if (includesMarker) result.Add(OwnerFile);
            return result;
        }

        Transaction ReadTransaction(string path)
        {
            var lines = ReadRecord(path);
            if (lines == null) return null;
            if (lines.Length == FirstRecordField &&
                (lines[FormatLine] == "first" || lines[FormatLine] == "replace" || lines[FormatLine] == "remove"))
            {
                // In the old layout the initiating package's uninstaller moves from stage to root,
                // or from root to the backup during removal.
                bool remove = lines[FormatLine] == "remove";
                string first = remove ? previous : staged;
                var binary = Path.Combine(first, "Uninstall.exe");
                CheckFileLocation(binary);
                var known = LegacyNames(File.Exists(binary) ? first : root);
                if (known == null)
                    throw new IOException("Run the original Hoodwin setup to recover this older maintenance operation.");
                var legacy = InstallerInventory.Parse(known);
                legacy.Add(OwnerFile);
                var legacyPlan = new Transaction(lines[FormatLine] == "first" ? Names(new string[0]) : legacy,
                    remove ? Names(new string[0]) : legacy, Names(new string[0]));
                // Keep the initiating list available even after its binary has been rolled back or deleted.
                WriteRecord(path, legacyPlan, true);
                return legacyPlan;
            }
            int section = Array.IndexOf(lines, PublishSection);
            int directories = Array.IndexOf(lines, NewDirectoriesSection);
            if (section < FirstRecordField || directories <= section || lines[FormatLine] != TransactionFormat)
                throw new IOException("Unrecognized Hoodwin maintenance record.");
            var publish = JournalNames(lines.Skip(section + 1).Take(directories - section - 1));
            var newDirectories = Names(lines.Skip(directories + 1));
            if (!newDirectories.IsSubsetOf(ParentDirectories(publish)))
                throw new IOException("Invalid directory in Hoodwin maintenance record.");
            return new Transaction(JournalNames(lines.Skip(FirstRecordField).Take(section - FirstRecordField)), publish, newDirectories);
        }

        void ValidateContents(string directory, string relative, HashSet<string> names)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                string name = Path.Combine(relative, Path.GetFileName(entry));
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked program file: " + name);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!names.Any(file => file.StartsWith(name + "\\", StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("Unexpected program directory: " + name);
                    ValidateContents(entry, name, names);
                }
                else if (name != ScratchOwner && !names.Contains(name)) throw new IOException("Unexpected program file: " + name);
            }
        }

        void CheckScratch(string path, HashSet<string> names, bool cleaning)
        {
            OrdinaryPath(path);
            if (File.Exists(path)) throw new IOException("A file already occupies " + path);
            if (!Directory.Exists(path)) return;
            var marker = Path.Combine(path, ScratchOwner);
            CheckFileLocation(marker);
            string recordedOwner = File.Exists(marker) ? File.ReadAllText(marker) : null;
            // A crash creating the marker can leave an empty directory or a partial marker.
            if (cleaning && owner.StartsWith(recordedOwner ?? "", StringComparison.Ordinal) &&
                Directory.EnumerateFileSystemEntries(path).All(entry => entry == marker)) return;
            if (recordedOwner != owner)
                throw new IOException("This directory does not belong to this Hoodwin installation: " + path);
            ValidateContents(path, "", names);
        }

        void CreateScratch(string folder)
        {
            Directory.CreateDirectory(folder);
            using (var output = new StreamWriter(new FileStream(Path.Combine(folder, ScratchOwner), FileMode.CreateNew)))
                output.Write(owner);
        }

        void Transfer(string source, string target, string name)
        {
            string from = Path.Combine(source, name), to = Path.Combine(target, name);
            CheckFileLocation(from);
            CheckFileLocation(to);
            if (!File.Exists(from)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            MoveFile(from, to);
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

        static HashSet<string> ParentDirectories(IEnumerable<string> files)
        {
            var directories = Names(new string[0]);
            foreach (string name in files)
                for (string part = Path.GetDirectoryName(name); !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                    directories.Add(part);
            return directories;
        }

        static void RemoveEmptyDirectories(string folder, IEnumerable<string> directories)
        {
            foreach (string dir in directories.OrderByDescending(path => path.Length))
                TryRemoveEmptyDirectory(Path.Combine(folder, dir));
        }

        void RemoveScratch(string directory, HashSet<string> names)
        {
            CheckScratch(directory, names, true);
            if (!Directory.Exists(directory)) return;
            foreach (string name in names)
            {
                string path = Path.Combine(directory, name);
                OrdinaryPath(path);
                if (File.Exists(path)) ScratchFile.Delete(path);
            }
            // A locked child must leave the scratch marker in place so cleanup can retry.
            foreach (string part in ParentDirectories(names).OrderByDescending(name => name.Length))
            {
                string path = Path.Combine(directory, part);
                OrdinaryPath(path);
                if (Directory.Exists(path)) Directory.Delete(path, false);
            }
            File.Delete(Path.Combine(directory, ScratchOwner));
            Directory.Delete(directory, false);
        }

        void ClearScratch(Transaction plan)
        {
            RemoveScratch(staged, plan.Publish);
            RemoveScratch(previous, plan.Retire);
        }

        void CheckAvailableScratch()
        {
            foreach (string path in new[] { staged, previous })
            {
                OrdinaryPath(path);
                if (File.Exists(path) || Directory.Exists(path))
                    throw new IOException("An existing maintenance directory must be recovered first: " + path);
            }
        }

        void RecoverLegacyScratch()
        {
            if (!Directory.Exists(staged) && !Directory.Exists(previous)) return;
            // Older workers removed the journal before removing either scratch directory.
            // A verified original uninstaller identifies the paths that cleanup may remove.
            var known = LegacyNames(staged) ?? LegacyNames(root) ?? LegacyNames(previous);
            if (known == null) throw new IOException("Run the original Hoodwin setup to clean up its maintenance directory.");
            var legacy = InstallerInventory.Parse(known);
            legacy.Add(OwnerFile);
            CheckScratch(staged, legacy, false);
            CheckScratch(previous, legacy, false);
            var plan = new Transaction(legacy, legacy, Names(new string[0]));
            WriteRecord(cleanup, plan, false);
            ClearScratch(plan);
            File.Delete(cleanup);
        }

        void WriteRecord(string path, Transaction plan, bool replace)
        {
            var lines = new[] { owner, TransactionFormat }.Concat(Sorted(plan.Retire))
                .Concat(new[] { PublishSection }).Concat(Sorted(plan.Publish))
                .Concat(new[] { NewDirectoriesSection }).Concat(Sorted(plan.NewDirectories));
            string temporary = Path.Combine(root, ".hoodwin-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    byte[] bytes = Encoding.UTF8.GetBytes(String.Join("\n", lines));
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                if (replace) File.Replace(temporary, path, null);
                else MoveFile(temporary, path);
            }
            finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
        }

        void Finish(Transaction plan, IEnumerable<string> directories)
        {
            RemoveEmptyDirectories(root, directories);
            MoveFile(journal, cleanup);
            ClearScratch(plan);
            File.Delete(cleanup);
        }

        internal void Recover()
        {
            OrdinaryPath(root);
            var plan = ReadTransaction(journal);
            var cleaning = ReadTransaction(cleanup);
            if (cleaning != null)
            {
                if (plan != null) throw new IOException("Conflicting Hoodwin maintenance records.");
                ClearScratch(cleaning);
                File.Delete(cleanup);
                return;
            }
            if (plan == null)
            {
                RecoverLegacyScratch();
                return;
            }
            CheckScratch(previous, plan.Retire, false);
            CheckScratch(staged, plan.Publish, false);
            if (!Directory.Exists(previous) || (plan.Publish.Count != 0 && !Directory.Exists(staged)))
                throw new IOException("Missing recovery inventory.");
            foreach (string name in plan.Publish.OrderByDescending(Executable))
            {
                string source = Path.Combine(staged, name);
                CheckFileLocation(source);
                if (!File.Exists(source)) Transfer(root, staged, name);
            }
            foreach (string name in plan.Retire.OrderBy(Executable)) Transfer(previous, root, name);
            Finish(plan, plan.NewDirectories);
        }

        void Extract(Stream payload, bool remember)
        {
            CreateScratch(staged);
            var written = Names(new string[0]);
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read, true))
            {
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('/', '\\');
                    if (!incoming.Contains(name) || !written.Add(name))
                        throw new InvalidDataException("Invalid package member: " + name);
                    string path = Path.Combine(staged, name);
                    CheckFileLocation(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (Stream source = entry.Open())
                    using (var target = new FileStream(path, FileMode.CreateNew)) source.CopyTo(target);
                }
            }
            if (written.Count != incoming.Count) throw new InvalidDataException("Incomplete runtime.");
            string marker = String.Join("\n", new[] { owner, InventoryFormat, remember ? "replace-all" : "ask" }.Concat(Sorted(incoming)));
            File.WriteAllText(Path.Combine(staged, OwnerFile), marker);
        }

        void Apply(Transaction plan, Stream payload, bool remember)
        {
            if (ReadRecord(journal) != null || ReadRecord(cleanup) != null)
                throw new IOException("Recover the interrupted transaction first.");
            CheckAvailableScratch();
            // While extracting, interruption only requires scratch cleanup.
            WriteRecord(cleanup, plan, false);
            try
            {
                if (payload != null) Extract(payload, remember);
                CreateScratch(previous);
                MoveFile(cleanup, journal);
                foreach (string name in plan.Retire.OrderByDescending(Executable)) Transfer(root, previous, name);
                foreach (string name in plan.Publish.OrderBy(Executable)) Transfer(staged, root, name);
            }
            catch { Recover(); throw; }
        }

        internal void Prepare(Stream payload, Func<string, ConflictDecision> resolve)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            OrdinaryPath(root);
            Directory.CreateDirectory(root);
            var record = ReadRecord(Path.Combine(root, OwnerFile));
            bool remember;
            var retire = InstalledFiles(record, out remember, false);
            foreach (string name in Sorted(incoming))
            {
                string path = Path.Combine(root, name);
                CheckFileLocation(path);
                if (retire.Contains(name) || !File.Exists(path)) continue;
                if (record == null || (!remember && resolve == null))
                    throw new IOException("A file already occupies " + path);
                if (!remember)
                {
                    var decision = resolve(path);
                    if (decision == ConflictDecision.Cancel) throw new OperationCanceledException();
                    if (decision != ConflictDecision.Replace && decision != ConflictDecision.ReplaceAll)
                        throw new IOException("Unknown file replacement decision.");
                    remember = decision == ConflictDecision.ReplaceAll;
                }
                retire.Add(name);
            }
            foreach (string name in retire) CheckFileLocation(Path.Combine(root, name));
            var publish = Names(incoming);
            publish.Add(OwnerFile);
            var newDirectories = Names(new string[0]);
            foreach (string part in ParentDirectories(publish))
            {
                string path = Path.Combine(root, part);
                if (File.Exists(path)) throw new IOException("A file already occupies " + path);
                if (!Directory.Exists(path)) newDirectories.Add(part);
            }
            Apply(new Transaction(retire, publish, newDirectories), payload, remember);
        }

        internal void PrepareRemoval()
        {
            var record = ReadRecord(Path.Combine(root, OwnerFile));
            if (record == null) throw new DirectoryNotFoundException(root);
            bool remember;
            var retire = InstalledFiles(record, out remember, true);
            foreach (string name in retire) CheckFileLocation(Path.Combine(root, name));
            Apply(new Transaction(retire, Names(new string[0]), Names(new string[0])), null, false);
        }

        internal void Commit()
        {
            var plan = ReadTransaction(journal);
            if (plan == null) throw new IOException("Missing Hoodwin maintenance record.");
            Finish(plan, ParentDirectories(plan.Retire));
        }
    }
}
