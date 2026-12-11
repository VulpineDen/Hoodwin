using System;
using System.IO;
using System.Text;

namespace Hoodwin.Setup
{
    // The player owns this transaction even if program maintenance requires another account's elevation.
    internal sealed class ProfileRemoval
    {
        const string Signature = "Hoodwin profile removal 1";
        readonly string profile, pending, cleanup;
        string staged;
        internal string Installation { get; private set; }
        internal bool Committed { get; private set; }

        internal ProfileRemoval(string path)
        {
            profile = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            pending = ProfileTransition.PendingRecord(profile);
            cleanup = profile + ".remove-cleanup";
        }

        internal FileStream AcquireMaintenance()
        {
            string path = profile + ".maintenance-lock";
            ProgramFiles.OrdinaryPath(path);
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        internal static bool DirectoryPresent(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) == 0) throw new SetupRejection(RejectionReason.OccupiedFile, path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal bool Load()
        {
            ProgramFiles.OrdinaryPath(pending);
            ProgramFiles.OrdinaryPath(cleanup);
            if (Directory.Exists(pending) || Directory.Exists(cleanup)) throw new SetupRejection(RejectionReason.OccupiedDirectory, Directory.Exists(pending) ? pending : cleanup);
            Committed = File.Exists(cleanup);
            if (!Committed && !File.Exists(pending)) return false;
            if (Committed && File.Exists(pending)) throw new SetupRejection(RejectionReason.InvalidMaintenance, pending);
            string[] lines = File.ReadAllLines(Committed ? cleanup : pending);
            Guid id;
            if (lines.Length != 3 || lines[0] != Signature || !Guid.TryParseExact(lines[1], "N", out id) ||
                !String.Equals(Path.GetFullPath(lines[2]), lines[2], StringComparison.OrdinalIgnoreCase))
                throw new SetupRejection(RejectionReason.InvalidMaintenance, Committed ? cleanup : pending);
            Installation = lines[2];
            staged = profile + ".removed-" + id.ToString("N");
            ProgramFiles.OrdinaryPath(staged);
            return true;
        }

        internal void Stage(string installation)
        {
            using (new ProfileTransition()) StageUnderTransition(installation);
        }

        void StageUnderTransition(string installation)
        {
            ProgramFiles.OrdinaryPath(profile);
            if (!DirectoryPresent(profile)) return;
            if (Load()) throw new SetupRejection(RejectionReason.RecoverMaintenance, profile);
            Player.RequireClosed(profile);
            string id = Guid.NewGuid().ToString("N");
            staged = profile + ".removed-" + id;
            ProgramFiles.OrdinaryPath(staged);
            if (Directory.Exists(staged) || File.Exists(staged)) throw new SetupRejection(RejectionReason.RecoverMaintenance, staged);
            string temporary = staged + ".tmp";
            bool created = false;
            try
            {
                using (var record = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    var contents = Encoding.UTF8.GetBytes(Signature + "\n" + id + "\n" + installation);
                    record.Write(contents, 0, contents.Length);
                    record.Flush(true);
                }
                File.Move(temporary, pending);
            }
            finally { if (created) File.Delete(temporary); }
            Installation = installation;
            // New launches see the durable guard. An existing launch must release its profile first.
            Player.RequireClosed(profile);
            Directory.Move(profile, staged);
        }

        internal void Restore()
        {
            using (new ProfileTransition())
            {
                ProgramFiles.OrdinaryPath(staged);
                ProgramFiles.OrdinaryPath(profile);
                if (DirectoryPresent(staged))
                {
                    if (DirectoryPresent(profile))
                    {
                        // An older source or ZIP copy can start after the interruption. Preserve its separate data.
                        Player.RequireClosed(profile);
                        Directory.Move(profile, profile + ".after-removal-" + Guid.NewGuid().ToString("N"));
                    }
                    Directory.Move(staged, profile);
                }
                else if (!DirectoryPresent(profile)) throw new SetupRejection(RejectionReason.InvalidMaintenance, profile);
                File.Delete(pending);
                Installation = null;
            }
        }

        static void DeleteTree(string directory)
        {
            ProgramFiles.OrdinaryPath(directory);
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) == 0) ScratchFile.Delete(entry);
                else if ((attributes & FileAttributes.ReparsePoint) != 0) ScratchFile.Delete(entry, true);
                else DeleteTree(entry);
            }
            ScratchFile.Delete(directory, true);
        }

        internal void Complete()
        {
            try
            {
                if (!Committed)
                {
                    File.Move(pending, cleanup);
                    Committed = true;
                }
                ProgramFiles.OrdinaryPath(staged);
                if (DirectoryPresent(staged)) DeleteTree(staged);
                // NSIS removes the old shortcuts and registration before it acknowledges this receipt.
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new SetupFailure(Package.ProfileCleanupPending, ex.Message);
            }
        }

        internal void Acknowledge(string installation)
        {
            if (!Load()) return;
            if (!Committed || !String.Equals(Installation, installation, StringComparison.OrdinalIgnoreCase) || DirectoryPresent(staged))
                throw new SetupRejection(RejectionReason.RecoverMaintenance, profile);
            File.Delete(cleanup);
            Installation = null;
        }
    }
}
