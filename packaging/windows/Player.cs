using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Hoodwin.Setup
{
    internal static class Player
    {
        internal static string Profile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hoodwin"); } }

        internal static void RequireClosed(string root)
        {
            if (!Directory.Exists(root)) return;
            string path = Path.Combine(root, "profile.lock");
            ProgramFiles.OrdinaryPath(path);
            if (File.Exists(path)) using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }

        static void FreeFiles(string directory, bool remove, string leasePath)
        {
            foreach (string entry in Directory.GetFileSystemEntries(directory))
            {
                if (String.Equals(entry, leasePath, StringComparison.OrdinalIgnoreCase)) continue;
                var attributes = File.GetAttributes(entry);
                bool folder = (attributes & FileAttributes.Directory) != 0;
                bool link = (attributes & FileAttributes.ReparsePoint) != 0;
                if (folder && !link) FreeFiles(entry, remove, leasePath);
                if (remove)
                {
                    if (folder) Directory.Delete(entry);
                    else File.Delete(entry);
                }
                else if (!folder && !link) using (File.Open(entry, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
        }

        internal static void RemoveProfile(string root)
        {
            ProgramFiles.OrdinaryPath(root);
            if (!Directory.Exists(root)) return;
            string leasePath = Path.Combine(root, "profile.lock");
            ProgramFiles.OrdinaryPath(leasePath);
            using (new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                FreeFiles(root, false, leasePath);
                FreeFiles(root, true, leasePath);
            }
            // A concurrent new launch may now create a fresh lock. Never recursively remove its files.
            Directory.Delete(root, false);
        }

        internal static void Initialize(string appDirectory, string tag, bool confirmedChoice)
        {
            if (!Language.Offered.ContainsKey(tag)) throw new ArgumentException("Invalid package language.");
            string arguments = "--initialize-language " + tag + (confirmedChoice ? " --replace-existing" : "");
            using (var child = Process.Start(new ProcessStartInfo(Path.Combine(appDirectory, "Hoodwin.exe"), arguments)
                    { UseShellExecute = false, WorkingDirectory = appDirectory }))
            {
                child.WaitForExit();
                if (child.ExitCode != 0) throw new SetupFailure(child.ExitCode == 1 ? Package.ProfileError : Package.LanguageError, "Initializer exit " + child.ExitCode);
            }
        }

        internal static void CheckPrerequisites()
        {
            string directory = Path.GetDirectoryName(typeof(Player).Assembly.Location);
            var desktop = new ProcessStartInfo(Path.Combine(directory, @"desktop\Hoodwin.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            desktop.EnvironmentVariables["DOTNET_DISABLE_GUI_ERRORS"] = "1";
            using (var child = Process.Start(desktop))
            {
                child.WaitForExit();
                if (child.ExitCode != 0) throw new SetupFailure(Package.DotNetError, Recovery.Component(Package.DotNetError));
            }
            const string webView = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            using (var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            {
                if (!HasEvergreen(ReadVersion(machine32, webView), () => ReadVersion(Registry.CurrentUser, webView)))
                    throw new SetupFailure(Package.WebViewError, Recovery.Component(Package.WebViewError));
            }
            using (var vc = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64"))
                if (!MeetsVcMinimum(vc == null ? null : vc.GetValue("Installed"),
                    vc == null ? null : vc.GetValue("Version") as string, Recovery.MinimumVcVersion()))
                    throw new SetupFailure(Package.VcError, Recovery.Component(Package.VcError));
        }

        internal static bool MeetsVcMinimum(object installedFlag, string value, Version minimum)
        {
            Version installed;
            return value != null && Object.Equals(installedFlag, 1) &&
                Version.TryParse(value.TrimStart('v','V'), out installed) && installed >= minimum;
        }

        static string ReadVersion(RegistryKey hive, string path)
        {
            using (var key = hive.OpenSubKey(path)) return key == null ? null : key.GetValue("pv") as string;
        }

        internal static bool HasEvergreen(string machineVersion, Func<string> playerVersion)
        {
            return HasVersion(machineVersion) || HasVersion(playerVersion());
        }

        static bool HasVersion(string registration)
        {
            Version value;
            return Version.TryParse(registration, out value) && value > new Version(0, 0, 0, 0);
        }
    }
}
