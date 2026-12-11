using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using static Hoodwin.Setup.InstallerInventory;

namespace Hoodwin.Setup
{
    // Retired files go to the backup. Published files come from the complete staging directory.
    internal sealed class Transaction
    {
        internal readonly HashSet<string> Retire, Publish, NewDirectories;
        internal readonly bool Legacy;
        internal Transaction(HashSet<string> retire, HashSet<string> publish, HashSet<string> newDirectories, bool legacy = false)
        {
            Retire = retire;
            Publish = publish;
            NewDirectories = newDirectories; Legacy = legacy;
        }
    }

    // Decode and encode the persisted formats without changing the files being interpreted.
    internal sealed class InstallerRecords
    {
        internal const string OwnerFile = ".hoodwin-owner";
        const string InventoryFormat = "inventory-v1";
        const string TransactionFormat = "transaction-v1";
        const string PublishSection = ":publish";
        const string NewDirectoriesSection = ":new-directories";
        const int OwnerLineCount = 2, FormatLine = OwnerLineCount, FirstRecordField = FormatLine + 1;
        const int PolicyLine = FirstRecordField, FirstInventoryPath = PolicyLine + 1;
        readonly string root;
        internal readonly string Owner;

        internal InstallerRecords(string root, string sid)
        {
            this.root = root;
            Owner = Package.Name + "\n" + new SecurityIdentifier(sid).Value;
        }

        string[] ReadRecord(string path)
        {
            ProgramFiles.CheckFileLocation(path);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length < OwnerLineCount || lines[0] + "\n" + lines[1] != Owner)
                throw new SetupRejection(RejectionReason.ForeignOwner, path);
            return lines;
        }

        internal bool HasRecord(string path) { return ReadRecord(path) != null; }

        internal static string[] LegacyNames(string folder)
        {
            string uninstaller = Path.Combine(folder, "Uninstall.exe");
            ProgramFiles.CheckFileLocation(uninstaller);
            return LegacyInstallerInventory.Identify(uninstaller);
        }

        internal HashSet<string> ReadInventory(bool removing, out bool remember)
        {
            remember = false;
            string[] record = ReadRecord(Path.Combine(root, OwnerFile));
            if (record == null) return null;
            HashSet<string> installed;
            if (record.Length == OwnerLineCount)
            {
                var known = LegacyNames(root);
                if (known == null && removing)
                    throw new SetupRejection(RejectionReason.OriginalUninstaller, root);
                installed = InstallerInventory.Parse(known ?? new string[0]);
            }
            else
            {
                if (record.Length <= FirstInventoryPath || record[FormatLine] != InventoryFormat ||
                    (record[PolicyLine] != "ask" && record[PolicyLine] != "replace-all"))
                    throw new SetupRejection(RejectionReason.InvalidMaintenance, Path.Combine(root, OwnerFile));
                remember = record[PolicyLine] == "replace-all";
                installed = InstallerInventory.Parse(record.Skip(FirstInventoryPath));
            }
            installed.Add(OwnerFile);
            return installed;
        }

        static HashSet<string> JournalNames(IEnumerable<string> names)
        {
            var entries = names.ToList();
            bool includesMarker = entries.Remove(OwnerFile);
            var result = InstallerInventory.Parse(entries);
            if (includesMarker) result.Add(OwnerFile);
            return result;
        }

        internal Transaction ReadTransaction(string path, string staged, string previous)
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
                ProgramFiles.CheckFileLocation(binary);
                var known = LegacyNames(File.Exists(binary) ? first : root);
                if (known == null)
                    throw new SetupRejection(RejectionReason.OriginalSetup, root);
                var legacy = InstallerInventory.Parse(known);
                legacy.Add(OwnerFile);
                return new Transaction(lines[FormatLine] == "first" ? Names(new string[0]) : legacy,
                    remove ? Names(new string[0]) : legacy, Names(new string[0]), legacy: true);
            }
            int section = Array.IndexOf(lines, PublishSection);
            int directories = Array.IndexOf(lines, NewDirectoriesSection);
            if (section < FirstRecordField || directories <= section || lines[FormatLine] != TransactionFormat)
                throw new SetupRejection(RejectionReason.InvalidMaintenance, path);
            var publish = JournalNames(lines.Skip(section + 1).Take(directories - section - 1));
            var newDirectories = Names(lines.Skip(directories + 1));
            if (!newDirectories.IsSubsetOf(ParentDirectories(publish)))
                throw new SetupRejection(RejectionReason.InvalidMaintenance, path);
            return new Transaction(JournalNames(lines.Skip(FirstRecordField).Take(section - FirstRecordField)), publish, newDirectories);
        }

        internal string EncodeTransaction(Transaction plan)
        {
            var lines = new[] { Owner, TransactionFormat }.Concat(Sorted(plan.Retire))
                .Concat(new[] { PublishSection }).Concat(Sorted(plan.Publish))
                .Concat(new[] { NewDirectoriesSection }).Concat(Sorted(plan.NewDirectories));
            return String.Join("\n", lines);
        }

        internal string EncodeInventory(IEnumerable<string> incoming, bool remember)
        {
            return String.Join("\n", new[] { Owner, InventoryFormat, remember ? "replace-all" : "ask" }.Concat(Sorted(incoming)));
        }
    }
}
