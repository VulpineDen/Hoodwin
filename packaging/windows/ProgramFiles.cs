using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using static Hoodwin.Setup.InstallerInventory;
using static Hoodwin.Setup.InstallerRecords;
using System.Text;
using System.Threading;

namespace Hoodwin.Setup
{
    internal enum ConflictDecision { Cancel, Replace, ReplaceAll }

    internal sealed class ProgramFiles
    {
        const string ScratchOwner = ".hoodwin-scratch-owner";
        readonly string root, staged, previous, journal, cleanup;
        readonly InstallerRecords records;
        readonly HashSet<string> incoming;

        internal ProgramFiles(string destination, string sid)
        {
            root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
            if (!Path.IsPathRooted(destination) || root.Length <= Path.GetPathRoot(destination).TrimEnd('\\').Length ||
                root.StartsWith(@"\\", StringComparison.Ordinal))
                throw new SetupRejection(RejectionReason.LocalDirectory, destination);
            records = new InstallerRecords(root, sid);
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
                        throw new SetupRejection(RejectionReason.LinkedPath, item.FullName);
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

        static bool Executable(string name)
        {
            return String.Equals(name, "Hoodwin.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static void CheckFileLocation(string path)
        {
            OrdinaryPath(path);
            if (Directory.Exists(path)) throw new SetupRejection(RejectionReason.OccupiedDirectory, path);
        }

        internal bool HasOwnerMarker()
        {
            return records.HasRecord(Path.Combine(root, OwnerFile));
        }

        void ValidateContents(string directory, string relative, HashSet<string> names)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                string name = Path.Combine(relative, Path.GetFileName(entry));
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new SetupRejection(RejectionReason.LinkedPath, entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!names.Any(file => file.StartsWith(name + "\\", StringComparison.OrdinalIgnoreCase)))
                        throw new SetupRejection(RejectionReason.OccupiedDirectory, entry);
                    ValidateContents(entry, name, names);
                }
                else if (name != ScratchOwner && !names.Contains(name)) throw new SetupRejection(RejectionReason.OccupiedFile, entry);
            }
        }

        void CheckScratch(string path, HashSet<string> names, bool cleaning)
        {
            OrdinaryPath(path);
            if (File.Exists(path)) throw new SetupRejection(RejectionReason.OccupiedFile, path);
            if (!Directory.Exists(path)) return;
            var marker = Path.Combine(path, ScratchOwner);
            CheckFileLocation(marker);
            string recordedOwner = File.Exists(marker) ? File.ReadAllText(marker) : null;
            // A crash creating the marker can leave an empty directory or a partial marker.
            if (cleaning && records.Owner.StartsWith(recordedOwner ?? "", StringComparison.Ordinal) &&
                Directory.EnumerateFileSystemEntries(path).All(entry => entry == marker)) return;
            if (recordedOwner != records.Owner)
                throw new SetupRejection(RejectionReason.ForeignOwner, path);
            ValidateContents(path, "", names);
        }

        void CreateScratch(string folder)
        {
            Directory.CreateDirectory(folder);
            using (var output = new StreamWriter(new FileStream(Path.Combine(folder, ScratchOwner), FileMode.CreateNew)))
                output.Write(records.Owner);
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
                    throw new SetupRejection(RejectionReason.RecoverMaintenance, path);
            }
        }

        void RecoverLegacyScratch()
        {
            if (!Directory.Exists(staged) && !Directory.Exists(previous)) return;
            // Older workers removed the journal before removing either scratch directory.
            // A verified original uninstaller identifies the paths that cleanup may remove.
            var known = LegacyNames(staged) ?? LegacyNames(root) ?? LegacyNames(previous);
            if (known == null) throw new SetupRejection(RejectionReason.OriginalSetup, root);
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
            string temporary = Path.Combine(root, ".hoodwin-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    byte[] bytes = Encoding.UTF8.GetBytes(records.EncodeTransaction(plan));
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                if (replace) File.Replace(temporary, path, null);
                else MoveFile(temporary, path);
            }
            finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
        }

        void MigrateLegacyRecord(string path, Transaction plan)
        {
            // Persist the recognized inventory before any move or cleanup can remove its identifying binary.
            if (plan.Legacy) WriteRecord(path, plan, true);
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
            var plan = records.ReadTransaction(journal, staged, previous);
            var cleaning = records.ReadTransaction(cleanup, staged, previous);
            if (cleaning != null)
            {
                if (plan != null) throw new SetupRejection(RejectionReason.InvalidMaintenance, root);
                MigrateLegacyRecord(cleanup, cleaning);
                ClearScratch(cleaning);
                File.Delete(cleanup);
                return;
            }
            if (plan == null)
            {
                RecoverLegacyScratch();
                return;
            }
            MigrateLegacyRecord(journal, plan);
            CheckScratch(previous, plan.Retire, false);
            CheckScratch(staged, plan.Publish, false);
            if (!Directory.Exists(previous) || (plan.Publish.Count != 0 && !Directory.Exists(staged)))
                throw new SetupRejection(RejectionReason.InvalidMaintenance, root);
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
                        throw new SetupRejection(RejectionReason.InvalidPackage, name);
                    string path = Path.Combine(staged, name);
                    CheckFileLocation(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (Stream source = entry.Open())
                    using (var target = new FileStream(path, FileMode.CreateNew)) source.CopyTo(target);
                }
            }
            if (written.Count != incoming.Count) throw new SetupRejection(RejectionReason.InvalidPackage);
            File.WriteAllText(Path.Combine(staged, OwnerFile), records.EncodeInventory(incoming, remember));
        }

        void Apply(Transaction plan, Stream payload, bool remember)
        {
            if (records.HasRecord(journal) || records.HasRecord(cleanup))
                throw new SetupRejection(RejectionReason.RecoverMaintenance, root);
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
            bool remember;
            var installed = records.ReadInventory(false, out remember);
            var retire = installed ?? Names(new string[0]);
            foreach (string name in Sorted(incoming))
            {
                string path = Path.Combine(root, name);
                CheckFileLocation(path);
                if (retire.Contains(name) || !File.Exists(path)) continue;
                if (installed == null || (!remember && resolve == null))
                    throw new SetupRejection(RejectionReason.OccupiedFile, path);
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
                if (File.Exists(path)) throw new SetupRejection(RejectionReason.OccupiedFile, path);
                if (!Directory.Exists(path)) newDirectories.Add(part);
            }
            Apply(new Transaction(retire, publish, newDirectories), payload, remember);
        }

        internal void PrepareRemoval()
        {
            bool remember;
            var retire = records.ReadInventory(true, out remember);
            if (retire == null) throw new DirectoryNotFoundException(root);
            foreach (string name in retire) CheckFileLocation(Path.Combine(root, name));
            Apply(new Transaction(retire, Names(new string[0]), Names(new string[0])), null, false);
        }

        internal void Commit()
        {
            var plan = records.ReadTransaction(journal, staged, previous);
            if (plan == null) throw new SetupRejection(RejectionReason.InvalidMaintenance, journal);
            MigrateLegacyRecord(journal, plan);
            Finish(plan, ParentDirectories(plan.Retire));
        }
    }
}
