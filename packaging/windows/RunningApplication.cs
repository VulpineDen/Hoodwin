using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Hoodwin.Setup
{
    internal static class RunningApplication
    {
        // Allow time for Hoodwin to drain active work, persist history and release WebView.
        const int ExitTimeoutMilliseconds = 20000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowW(string className, string caption);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint RegisterWindowMessageW(string name);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        static bool Idle(Mutex instance)
        {
            try { if (!instance.WaitOne(0)) return false; }
            catch (AbandonedMutexException) { }
            instance.ReleaseMutex();
            return true;
        }

        static void RequestExit(string appDirectory, string sessionName)
        {
            string executable = Path.Combine(appDirectory, "Hoodwin.exe");
            IntPtr tray = FindWindowW(null, sessionName + "|" + executable);
            int processId;
            if (tray == IntPtr.Zero || GetWindowThreadProcessId(tray, out processId) == 0) return;
            try
            {
                using (var app = Process.GetProcessById(processId))
                {
                    if (!String.Equals(app.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)) return;
                    uint exit = RegisterWindowMessageW("Hoodwin.RequestMaintenanceExit");
                    if (exit != 0 && PostMessageW(tray, exit, IntPtr.Zero, IntPtr.Zero) && !app.WaitForExit(ExitTimeoutMilliseconds))
                        throw new SetupFailure(Package.ManualExit, "Hoodwin is still running.");
                }
            }
            catch (ArgumentException) { } // The process may already have exited.
            catch (InvalidOperationException) { }
            catch (Win32Exception) { } // Recheck the mutex before asking for a manual exit.
        }

        internal static Mutex Reserve(string appDirectory, string profile, string sid)
        {
            string sessionName = @"Local\Hoodwin." + sid;
            Mutex instance;
            try { instance = new Mutex(false, sessionName); }
            catch (UnauthorizedAccessException) { throw new SetupFailure(Package.ManualExit, "The Hoodwin session is unavailable."); }
            try
            {
                Prepare(appDirectory, profile, sid, sessionName, instance);
                return instance;
            }
            catch { instance.Dispose(); throw; }
        }

        static void Prepare(string appDirectory, string profile, string sid, string sessionName, Mutex instance)
        {
            if (!Idle(instance))
            {
                if (new ProgramFiles(appDirectory, sid).HasOwnerMarker()) RequestExit(appDirectory, sessionName);
                if (!Idle(instance)) throw new SetupFailure(Package.ManualExit, "Hoodwin is still running.");
            }
            const int sharingViolation = 32, lockViolation = 33;
            try { Player.RequireClosed(profile); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == sharingViolation || (ex.HResult & 0xffff) == lockViolation)
            { throw new SetupFailure(Package.ManualExit, "The Hoodwin profile is in use."); }
            catch (IOException ex) { throw new SetupFailure(Package.ProfileError, ex.Message); }
            catch (UnauthorizedAccessException ex) { throw new SetupFailure(Package.ProfileError, ex.Message); }
        }
    }
}
