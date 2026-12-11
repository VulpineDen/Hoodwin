using System;
using System.IO;

namespace Hoodwin.Setup
{
    // The same names travel over the file-worker pipe and identify captions in the catalog.
    internal enum RejectionReason
    {
        OccupiedFile, OccupiedDirectory, SharedProfile, ForeignOwner, LinkedPath, LocalDirectory,
        OriginalUninstaller, OriginalSetup, RecoverMaintenance, InvalidMaintenance, InvalidPackage
    }

    internal sealed class SetupRejection : IOException
    {
        internal const string Response = "setup-rejected";
        readonly RejectionReason reason;
        readonly string argument;

        internal SetupRejection(RejectionReason reason, string argument = "") : base(reason.ToString())
        {
            this.reason = reason;
            this.argument = argument;
        }

        internal string ForLanguage(string language)
        {
            string text = Language.ForTag(language)[reason.ToString()];
            return argument.Length == 0 ? text : text + Environment.NewLine + argument;
        }

        internal void Send(BinaryWriter writer)
        {
            writer.Write(Response);
            writer.Write(reason.ToString());
            writer.Write(argument);
            writer.Flush();
        }

        internal static SetupRejection Read(BinaryReader reader)
        {
            string code = reader.ReadString();
            RejectionReason reason;
            if (!Enum.TryParse(code, out reason) || reason.ToString() != code || !Enum.IsDefined(typeof(RejectionReason), reason))
                throw new InvalidDataException("Unknown setup rejection code.");
            return new SetupRejection(reason, reader.ReadString());
        }
    }
}
