using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hoodwin.Setup
{
    internal static class InstallerInventory
    {
        const int MaximumComponentCharacters = 255;
        static readonly char[] InvalidCharacters = Path.GetInvalidFileNameChars();
        static readonly Regex DeviceName = new Regex(
            @"\A(?:CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static HashSet<string> Names(IEnumerable<string> names)
        {
            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        internal static IEnumerable<string> Sorted(IEnumerable<string> names)
        {
            return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
        }

        internal static HashSet<string> ParentDirectories(IEnumerable<string> files)
        {
            var directories = Names(new string[0]);
            foreach (string name in files)
                for (string part = Path.GetDirectoryName(name); !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                    directories.Add(part);
            return directories;
        }

        internal static HashSet<string> Parse(IEnumerable<string> names)
        {
            if (names == null) throw new SetupRejection(RejectionReason.InvalidPackage);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                if (String.IsNullOrEmpty(name)) throw new SetupRejection(RejectionReason.InvalidPackage);
                string path = name.Replace('/', '\\');
                foreach (string part in path.Split('\\'))
                    if (!IsValidComponent(part)) throw new SetupRejection(RejectionReason.InvalidPackage, name);
                if (!files.Add(path)) throw new SetupRejection(RejectionReason.InvalidPackage, name);
            }
            foreach (string path in files)
            {
                for (int end = path.LastIndexOf('\\'); end > 0; end = path.LastIndexOf('\\', end - 1))
                    if (files.Contains(path.Substring(0, end)))
                        throw new SetupRejection(RejectionReason.InvalidPackage, path);
            }
            return files;
        }

        static bool IsValidComponent(string part)
        {
            // Reserve installer metadata and the tilde used in DOS short-name aliases.
            if (part.Length == 0 || part.Length > MaximumComponentCharacters || part[0] == ' ' ||
                part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal) ||
                part.StartsWith(".hoodwin-", StringComparison.OrdinalIgnoreCase) || part.Contains("~") ||
                part.IndexOfAny(InvalidCharacters) >= 0) return false;
            int extension = part.IndexOf('.');
            string stem = extension < 0 ? part : part.Substring(0, extension);
            return !DeviceName.IsMatch(stem.TrimEnd(' '));
        }
    }
}
