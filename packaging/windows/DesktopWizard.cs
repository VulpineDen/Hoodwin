using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Hoodwin.Setup
{
    internal static class DesktopWizard
    {
        // IShellWindows.Item interprets VT_UI4 as a window type, not a collection index.
        const uint DesktopWindow = 8;
        const int ShowNormal = 1;
        static readonly Guid ShellWindowsClass = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

        [DllImport("ole32.dll")]
        static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object proxy, IntPtr reserved);

        internal static void Open(string executable, string destination = null)
        {
            string path = Path.GetFullPath(executable);
            if (!File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Wizard executable is unavailable.", path);
            string arguments = "/HoodwinDesktop";
            // NSIS consumes /D= as the entire unquoted remainder, including spaces.
            if (!String.IsNullOrEmpty(destination)) arguments += " /D=" + Path.GetFullPath(destination);
            dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindowsClass, true));
            dynamic desktop = windows.Item((object)DesktopWindow);
            object shell = desktop.Document.Application;
            CoAllowSetForegroundWindow(shell, IntPtr.Zero);
            ((dynamic)shell).ShellExecute(path, arguments, Environment.SystemDirectory, "open", ShowNormal);
        }
    }
}
