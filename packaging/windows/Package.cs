using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace Hoodwin.Setup
{
    internal sealed class SetupFailure : Exception
    {
        internal readonly int Code;
        internal SetupFailure(int code, string message) : base(message) { Code = code; }
    }

    internal static class Package
    {
        internal const string Name = "Hoodwin.ClassicInstallerTest";
        internal const int ProfileError = 21, LanguageError = 22, WebViewError = 24;
        internal const int FileInUse = 29, ManualExit = 30;
        const string FileInUseResponse = "file-in-use";
        const string InteractiveInstall = "install-interactive", FileConflict = "file-conflict", ConflictCancelled = "conflict-cancelled";
        const int ConflictCancelledExit = 31;
        internal const int ProfileCleanupPending = 32;
        const int RemovalFinished = 33;
        const string RecoverRemoval = "recover-removal";

        const int PackageError = 26, AccountError = 27, Cancelled = 28;
        const int ConsentTimeoutMilliseconds = 120000;

        [STAThread]
        static int Main(string[] args)
        {
            return ReportResult(args, Execute);
        }

        static int ReportResult(string[] args, Func<string[], TextWriter, int> execute)
        {
            try
            {
                if (args.Length >= 3 && args[0] == "--wizard")
                {
                    if (!Language.Offered.ContainsKey(args[1])) return LanguageError;
                    // The Unicode wizard reads this file explicitly as UTF-16LE. The console code page
                    // may represent neither the selected language nor the player's installation path.
                    string result = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Hoodwin.result");
                    using (var writer = new StreamWriter(new FileStream(result, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                        new System.Text.UnicodeEncoding(false, false)))
                        return RunCommand(args.Skip(2).ToArray(), args[1], writer, writer, execute);
                }
                string language = args.Length >= 3 && args[0] == "install" && Language.Offered.ContainsKey(args[2]) ? args[2] : "en";
                return RunCommand(args, language, Console.Out, Console.Error, execute);
            }
            // Opening, flushing or closing the result can fail after program maintenance has finished.
            catch (Exception ex) { Console.Error.Write(ex.Message); return PackageError; }
        }

        static int RunCommand(string[] args, string language, TextWriter output, TextWriter error, Func<string[], TextWriter, int> execute)
        {
            try { return execute(args, output); }
            catch (SetupRejection ex) { error.Write(ex.ForLanguage(language)); return PackageError; }
            catch (SetupFailure ex) { error.Write(ex.Message); return ex.Code; }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Cancelled; }
            catch (Exception ex) { error.Write(ex.Message); return PackageError; }
        }

        static int Execute(string[] args, TextWriter output)
        {
            int component;
            if ((args.Length == 1 && args[0] == "resume-profile") || (args.Length == 2 && args[0] == "finish-profile"))
            {
                if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return AccountError;
                var removal = new ProfileRemoval(Player.Profile);
                if (!removal.Load()) return 0;
                using (var current = WindowsIdentity.GetCurrent())
                using (removal.AcquireMaintenance())
                {
                    if (!removal.Load()) return 0;
                    if (args[0] == "finish-profile")
                    {
                        removal.Finish(Path.GetFullPath(args[1]));
                        return 0;
                    }
                    string previousInstallation = removal.Installation;
                    int result = ResolveRemoval(removal, current);
                    if (result == RemovalFinished) output.Write(previousInstallation);
                    return result;
                }
            }
            if (args.Length == 3 && args[0] == "recover" && int.TryParse(args[2], out component))
                return Recovery.Show(args[1], component);
            if (args.Length == 1 && args[0] == "language") return Language.SuggestForPlayer();
            if (args.Length == 2 && args[0] == "desktop-uninstall")
            {
                DesktopWizard.Open(Path.Combine(args[1], "Uninstall.exe"));
                return 0;
            }
            if (args.Length == 3 && args[0] == "desktop-install")
            {
                DesktopWizard.Open(args[1], args[2]);
                return 0;
            }
            uint wizardProcess;
            if (args.Length == 2 && args[0] == "pick" && uint.TryParse(args[1], out wizardProcess) &&
                wizardProcess != 0 && wizardProcess != uint.MaxValue)
                return Language.Pick(Language.SuggestForPlayer(), wizardProcess);
            if (args.Length == 3 && args[0] == "files") return RunFileWorker(args[1], args[2]);
            bool confirmedChoice = (args.Length == 4 || args.Length == 5) && args[0] == "install" && args[3] == "--replace-existing";
            if (!confirmedChoice && (args.Length != 3 || (args[0] != "install" && args[0] != "uninstall"))) return PackageError;
            long wizardHandle = 0;
            if (args.Length == 5 && (!long.TryParse(args[4], out wizardHandle) || wizardHandle == 0)) return PackageError;
            if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return AccountError;
            return Maintain(args[0], args[1], args[2], confirmedChoice, new IntPtr(wizardHandle), output);
        }

        static bool NeedsElevation(string root)
        {
            var directory = new DirectoryInfo(root);
            while (directory != null && !directory.Exists) directory = directory.Parent;
            if (directory == null) throw new DirectoryNotFoundException(root);
            try
            {
                using (new FileStream(Path.Combine(directory.FullName, Path.GetRandomFileName()), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return false;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        static void ValidateDestination(string root, string profile)
        {
            if (root.TrimEnd(Path.DirectorySeparatorChar).Equals(profile, StringComparison.OrdinalIgnoreCase) ||
                root.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new SetupRejection(RejectionReason.SharedProfile, root);
            ProgramFiles.OrdinaryPath(root);
        }

        static int Maintain(string operation, string root, string choice, bool confirmedChoice, IntPtr wizardHandle, TextWriter output)
        {
            root = Path.GetFullPath(root);
            string profile = Player.Profile.TrimEnd(Path.DirectorySeparatorChar);
            ValidateDestination(root, profile);
            bool install = operation == "install";
            if (install)
            {
                if (!Language.Offered.ContainsKey(choice)) return LanguageError;
                Player.CheckPrerequisites();
            }
            else if (choice != "keep" && choice != "delete") return PackageError;
            using (var current = WindowsIdentity.GetCurrent())
            using (var instance = new Mutex(false, @"Local\Hoodwin.Setup." + current.User.Value))
            {
                bool acquired;
                try { acquired = instance.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return ProfileError;
                try
                {
                    // Hoodwin starts an interactive instance only when it creates this named mutex.
                    // Keep the handle alive until the maintenance transaction has finished.
                    using (var appInstance = RunningApplication.Reserve(root, Player.Profile, current.User.Value))
                    {
                        var removal = new ProfileRemoval(profile);
                        using (removal.AcquireMaintenance())
                        {
                            if (removal.Load() && ResolveRemoval(removal, current) == RemovalFinished)
                            {
                                output.Write(removal.Installation);
                                return RemovalFinished;
                            }
                            try
                            {
                                int result = ApplyFiles(operation, root, choice, confirmedChoice, current, wizardHandle, removal);
                                if (result == RemovalFinished) output.Write(removal.Installation);
                                return result;
                            }
                            catch (Exception)
                            {
                                // The file worker may have committed even if its acknowledgement was lost.
                                if (removal.Load() && ResolveRemoval(removal, current) == RemovalFinished && !install)
                                {
                                    output.Write(removal.Installation);
                                    return RemovalFinished;
                                }
                                throw;
                            }
                        }
                    }
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        static int ResolveRemoval(ProfileRemoval removal, WindowsIdentity current)
        {
            if (!removal.Committed)
            {
                int outcome = ApplyFiles(RecoverRemoval, removal.Installation, null, false, current, IntPtr.Zero, null);
                if (outcome != RemovalFinished)
                {
                    removal.Restore();
                    return 0;
                }
            }
            removal.MarkCommitted();
            return RemovalFinished;
        }

        static int ApplyFiles(string operation, string root, string choice, bool confirmedChoice, WindowsIdentity current, IntPtr wizardHandle, ProfileRemoval removal)
        {
            bool install = operation == "install";
            string pipeName = "Hoodwin.Setup." + Guid.NewGuid().ToString("N");
            var acl = new PipeSecurity();
            acl.AddAccessRule(new PipeAccessRule(current.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            using (var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, acl))
            {
                var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "files " + pipeName + " " + current.User.Value)
                    { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                // Only the file helper carries the installation archive. The player
                // coordinator can still perform removal and recovery without it.
                bool elevate = NeedsElevation(root);
                if (install || elevate)
                {
                    start.FileName = Path.Combine(Path.GetDirectoryName(start.FileName), "Hoodwin.Files.exe");
                    start.Arguments = pipeName + " " + current.User.Value;
                    start.WorkingDirectory = Environment.SystemDirectory;
                    if (elevate) start.Verb = "runas";
                }
                using (var child = Process.Start(start))
                {
                    var connecting = server.BeginWaitForConnection(null, null);
                    if (!connecting.AsyncWaitHandle.WaitOne(ConsentTimeoutMilliseconds)) throw new IOException("File worker did not connect.");
                    server.EndWaitForConnection(connecting);
                    using (var input = new BinaryReader(server, System.Text.Encoding.UTF8, true))
                    using (var output = new BinaryWriter(server, System.Text.Encoding.UTF8, true))
                    {
                        output.Write(root);
                        output.Write(wizardHandle == IntPtr.Zero ? operation : InteractiveInstall);
                        output.Flush();
                        string result = ReadWorkerResponse(input);
                        if (operation == RecoverRemoval)
                        {
                            if (result != "installed" && result != "removed") throw new IOException(result);
                            child.WaitForExit();
                            if (child.ExitCode != 0) throw new IOException("Program maintenance recovery did not finish.");
                            return result == "removed" ? RemovalFinished : 0;
                        }
                        while (result == FileConflict && wizardHandle != IntPtr.Zero)
                        {
                            var decision = FileConflictDialog.Show(choice, input.ReadString(), wizardHandle);
                            output.Write(decision == ConflictDecision.ReplaceAll ? "replace-all" :
                                decision == ConflictDecision.Replace ? "replace" : "cancel");
                            output.Flush();
                            result = ReadWorkerResponse(input);
                        }
                        if (result == ConflictCancelled)
                        {
                            child.WaitForExit();
                            return ConflictCancelledExit;
                        }
                        if (result != "ready") throw new IOException(result);
                        try
                        {
                            if (install) Player.Initialize(root, choice, confirmedChoice);
                            if (!install && choice == "delete") removal.Stage(root);
                        }
                        catch
                        {
                            output.Write("rollback");
                            output.Flush();
                            if (ReadWorkerResponse(input) != "done") throw new IOException("Program-file rollback failed.");
                            throw;
                        }
                        output.Write("commit");
                        output.Flush();
                        result = ReadWorkerResponse(input);
                        if (result != "done") throw new IOException(result);
                    }
                    child.WaitForExit();
                    if (child.ExitCode == 0 && removal.Installation != null)
                    {
                        removal.MarkCommitted();
                        return RemovalFinished;
                    }
                    return child.ExitCode;
                }
            }
        }

        static string ReadWorkerResponse(BinaryReader input)
        {
            string response = input.ReadString();
            if (response == SetupRejection.Response) throw SetupRejection.Read(input);
            if (response == FileInUseResponse) throw new SetupFailure(FileInUse, input.ReadString());
            return response;
        }

        static ConflictDecision RequestConflictDecision(BinaryReader input, BinaryWriter output, string path)
        {
            output.Write(FileConflict);
            output.Write(path);
            output.Flush();
            switch (input.ReadString())
            {
                case "replace": return ConflictDecision.Replace;
                case "replace-all": return ConflictDecision.ReplaceAll;
                case "cancel": return ConflictDecision.Cancel;
                default: throw new IOException("Unknown file replacement decision.");
            }
        }

        static int RunFileWorker(string name, string sid)
        {
            if (!name.StartsWith("Hoodwin.Setup.", StringComparison.Ordinal)) return PackageError;
            using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(ConsentTimeoutMilliseconds);
                using (var input = new BinaryReader(pipe, System.Text.Encoding.UTF8, true))
                using (var output = new BinaryWriter(pipe, System.Text.Encoding.UTF8, true))
                {
                    try
                    {
                        string root = input.ReadString();
                        string operation = input.ReadString();
                        var files = new ProgramFiles(root, sid);
                        ProgramFiles.OrdinaryPath(root);
                        if (operation == RecoverRemoval && !ProfileRemoval.DirectoryPresent(root))
                        {
                            output.Write("removed");
                            output.Flush();
                            return 0;
                        }
                        Directory.CreateDirectory(root);
                        var lockFile = Path.Combine(root, ".hoodwin-maintenance.lock");
                        ProgramFiles.OrdinaryPath(lockFile);
                        using (new FileStream(lockFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose))
                        {
                            files.Recover();
                            if (operation == RecoverRemoval)
                            {
                                // Recover finishes a committed cleanup or restores the previous ownership marker.
                                output.Write(files.HasOwnerMarker() ? "installed" : "removed");
                                output.Flush();
                                return 0;
                            }
                            if (operation == "install" || operation == InteractiveInstall)
                            {
                                using (var payload = typeof(Package).Assembly.GetManifestResourceStream("payload"))
                                {
                                    if (payload == null) throw new IOException("Installation payload is unavailable.");
                                    Func<string, ConflictDecision> resolve = null;
                                    if (operation == InteractiveInstall)
                                        resolve = path => RequestConflictDecision(input, output, path);
                                    files.Prepare(payload, resolve);
                                }
                            }
                            else if (operation == "uninstall") files.PrepareRemoval();
                            else throw new IOException("Unknown maintenance operation.");
                            string command;
                            try { output.Write("ready"); output.Flush(); command = input.ReadString(); }
                            catch { files.Recover(); throw; }
                            if (command == "commit") files.Commit();
                            else files.Recover();
                        }
                        if (operation == "uninstall") ProgramFiles.TryRemoveEmptyDirectory(root);
                        output.Write("done");
                        output.Flush();
                        return 0;
                    }
                    catch (SetupRejection ex) { ex.Send(output); return PackageError; }
                    catch (SetupFailure ex) when (ex.Code == FileInUse)
                    {
                        output.Write(FileInUseResponse);
                        output.Write(ex.Message);
                        output.Flush();
                        return ex.Code;
                    }
                    catch (OperationCanceledException)
                    {
                        output.Write(ConflictCancelled);
                        output.Flush();
                        return ConflictCancelledExit;
                    }
                    catch (Exception ex) { output.Write(ex.Message); output.Flush(); return PackageError; }
                }
            }
        }
    }
}
