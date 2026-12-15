using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Hoodwin.Tests
{
    // Exercise the real picker and NSIS pages. Foreground checks use the interactive desktop.
    // Close the wizard before changing the current player's installation.
    public static class InstallerWizardProbe
    {
        delegate bool WindowVisitor(IntPtr window, IntPtr context);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Startup {
            public int size; public string reserved, desktop, title;
            public int x, y, width, height, columns, rows, attributes, flags;
            public short show, reservedBytes; public IntPtr bytes, input, output, error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Handles { public IntPtr process, thread; public int pid, tid; }
        [StructLayout(LayoutKind.Sequential)]
        struct Bounds { public int left, top, right, bottom; }
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr security);
        [DllImport("user32")] static extern bool CloseDesktop(IntPtr desk);
        [DllImport("user32")] static extern bool EnumDesktopWindows(IntPtr desk, WindowVisitor visitor, IntPtr context);
        [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent, WindowVisitor visitor, IntPtr context);
        [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);
        [DllImport("user32")] static extern IntPtr GetThreadDesktop(uint threadId);
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int size);
        [DllImport("user32")] static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32")] static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wparam, StringBuilder lparam);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wparam, string lparam);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
        [DllImport("user32")] static extern bool GetWindowRect(IntPtr hwnd, out Bounds bounds);
        [DllImport("user32")] static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
        [DllImport("user32", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string app, string cmd, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, int flags,
            IntPtr env, string directory, ref Startup startup, out Handles handles);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);
        [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
        [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr process, uint exitCode);

        public static int RunOnPrivateDesktop(string executable, string arguments, string directory, uint timeout)
        {
            string name = "HoodwinRuntime" + Guid.NewGuid().ToString("N");
            IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var startup = new Startup { size = Marshal.SizeOf(typeof(Startup)), desktop = name };
                Handles handles;
                const int createNoWindow = 0x08000000;
                if (!CreateProcess(executable, "\"" + executable + "\" " + arguments, IntPtr.Zero, IntPtr.Zero,
                    false, createNoWindow, IntPtr.Zero, directory, ref startup, out handles))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(handles.thread);
                try
                {
                    if (WaitForSingleObject(handles.process, timeout) != 0)
                    {
                        TerminateProcess(handles.process, 1);
                        throw new TimeoutException("The private-desktop package probe did not exit.");
                    }
                    int code;
                    if (!GetExitCodeProcess(handles.process, out code)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    return code;
                }
                finally { CloseHandle(handles.process); }
            }
            finally { CloseDesktop(desktop); }
        }

        static List<IntPtr> Windows(IntPtr handle, bool desktop)
        {
            var result = new List<IntPtr>();
            WindowVisitor visit = delegate(IntPtr w, IntPtr _) { if (IsWindowVisible(w)) result.Add(w); return true; };
            if (desktop) EnumDesktopWindows(handle, visit, IntPtr.Zero); else EnumChildWindows(handle, visit, IntPtr.Zero);
            return result;
        }
        static string Class(IntPtr w) { var buffer = new StringBuilder(160); GetClassName(w, buffer, buffer.Capacity); return buffer.ToString(); }
        static string TextOf(IntPtr w)
        {
            var buffer = new StringBuilder(1500);
            SendMessage(w, 0x000D, (IntPtr)buffer.Capacity, buffer);
            return buffer.ToString();
        }
        static IntPtr Wait(Func<IntPtr> find, string description)
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                var match = find();
                if (match != IntPtr.Zero) return match;
                Thread.Sleep(60);
            }
            throw new TimeoutException(description);
        }
        static void Capture(IntPtr w, string file)
        {
            // NSIS can publish the child HWND while it is still laying out the first frame.
            Thread.Sleep(250);
            using (var picture = RenderWindow(w)) picture.Save(file, ImageFormat.Png);
        }
        static Bitmap RenderWindow(IntPtr w)
        {
            RedrawWindow(w,IntPtr.Zero,IntPtr.Zero,0x0185);
            Bounds bounds; GetWindowRect(w, out bounds);
            var picture = new Bitmap(bounds.right - bounds.left, bounds.bottom - bounds.top, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(picture))
            {
                var dc = g.GetHdc();
                try
                {
                    if (!PrintWindow(w, dc, 2)) throw new IOException("PrintWindow failed.");
                    SendMessage(w, 0x0317, dc, (IntPtr)0x1e);
                }
                finally { g.ReleaseHdc(dc); }
            }
            return picture;
        }
        static int WindowProcess(IntPtr window)
        {
            int processId;
            GetWindowThreadProcessId(window, out processId);
            return processId;
        }

        static Bitmap RenderButton(IntPtr button, string caption)
        {
            SendMessage(button, 0x000c, IntPtr.Zero, caption);
            IntPtr dialog = GetParent(button);
            Bounds bounds, outer;
            GetWindowRect(button, out bounds);
            GetWindowRect(dialog, out outer);
            using (var image = RenderWindow(dialog))
                return image.Clone(Rectangle.FromLTRB(bounds.left-outer.left, bounds.top-outer.top,
                    bounds.right-outer.left, bounds.bottom-outer.top), image.PixelFormat);
        }

        static Rectangle CaptionBounds(IntPtr button, string caption)
        {
            using (var empty = RenderButton(button, ""))
            using (var text = RenderButton(button, caption))
            {
                int left = text.Width, right = -1, top = text.Height, bottom = -1;
                for (int y = 0; y < text.Height; ++y)
                    for (int x = 0; x < text.Width; ++x)
                        if (text.GetPixel(x,y) != empty.GetPixel(x,y))
                        {
                            left = Math.Min(x,left); right = Math.Max(x,right);
                            top = Math.Min(y,top); bottom = Math.Max(y,bottom);
                        }
                if (right < left) throw new Exception("No rendered text for " + caption);
                return Rectangle.FromLTRB(left,top,right+1,bottom+1);
            }
        }

        // On the isolated desktop, compare this native button to its own unclipped rendering.
        // Use an even width increase to preserve the pixel alignment of centered glyphs.
        static string CheckMaintenanceButton(IntPtr button, string caption, string capture)
        {
            string original = TextOf(button);
            Bounds bounds;
            GetWindowRect(button, out bounds);
            int width = bounds.right - bounds.left, height = bounds.bottom - bounds.top;
            var origin = new Point(bounds.left, bounds.top);
            ScreenToClient(GetParent(button), ref origin);
            const uint keepOrderAndFocus = 0x0004 | 0x0010;
            try
            {
                var normal = CaptionBounds(button, caption);
                if (capture != null)
                    using (var image = RenderButton(button, caption)) image.Save(capture, ImageFormat.Png);
                if (!SetWindowPos(button, IntPtr.Zero, origin.X - 2*width, origin.Y, 3*width, height, keepOrderAndFocus))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var full = CaptionBounds(button, caption);
                if (normal.Size != full.Size || Math.Min(normal.Left, width - normal.Right) < 3)
                    throw new Exception("Clipped maintenance button: " + caption + " (" + normal + " vs " + full + ", width " + width + ")");
                return caption + " (" + normal.Width + "/" + width + " px)";
            }
            finally
            {
                SetWindowPos(button, IntPtr.Zero, origin.X, origin.Y, width, height, keepOrderAndFocus);
                SendMessage(button, 0x000c, IntPtr.Zero, original);
            }
        }

        public static void CheckFinish(string fixture, string[] row, bool launch, bool shortcut, string capture)
        {
            string desktopName = "HoodwinFinish" + Guid.NewGuid().ToString("N");
            IntPtr desk = CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            if (desk == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var startup = new Startup { size = Marshal.SizeOf(typeof(Startup)), desktop = desktopName };
                Handles handles;
                if (!CreateProcess(fixture, "\"" + fixture + "\" /lang=" + row[1], IntPtr.Zero, IntPtr.Zero,
                    false, 0, IntPtr.Zero, Path.GetDirectoryName(fixture), ref startup, out handles))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(handles.thread);
                using (var processHandle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(handles.process,true))
                using (var child = Process.GetProcessById(handles.pid))
                {
                    try
                    {
                        var page = Wait(() => Windows(desk,true).FirstOrDefault(w => WindowProcess(w) == child.Id &&
                            Windows(w,false).Any(c => TextOf(c) == row[15])), "Finish page in " + row[0]);
                        var controls = Windows(page,false);
                        var run = controls.Single(w => TextOf(w) == row[14]);
                        var link = controls.Single(w => TextOf(w) == row[15]);
                        if ((int)SendMessage(run,0x00f0,IntPtr.Zero,IntPtr.Zero) != 1 ||
                            (int)SendMessage(link,0x00f0,IntPtr.Zero,IntPtr.Zero) != 1)
                            throw new Exception("Finish options must both be checked initially");
                        if (capture != null) Capture(page,capture);
                        if (!launch) SendMessage(run,0x00f5,IntPtr.Zero,IntPtr.Zero);
                        if (!shortcut) SendMessage(link,0x00f5,IntPtr.Zero,IntPtr.Zero);
                        PostMessage(GetDlgItem(page,1),0x00f5,IntPtr.Zero,IntPtr.Zero);
                        int exitCode;
                        if (!child.WaitForExit(6000) || !GetExitCodeProcess(processHandle.DangerousGetHandle(),out exitCode) || exitCode != 0)
                            throw new Exception("Finish confirmation");
                    }
                    finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
                }
            }
            finally { CloseDesktop(desk); }
        }

        static int PickerProcess(int setupPid)
        {
            using (var search = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId=" +
                setupPid + " AND Name='Hoodwin.Package.exe'"))
            using (var processes = search.Get())
                foreach (ManagementObject item in processes)
                    using (item) return Convert.ToInt32(item["ProcessId"]);
            return 0;
        }

        public static string[] Run(string setup, string catalog, string evidence, string installedRoot, bool repair, bool interactive,
            int attachedSetupPid = 0, string requestedDirectory = null, bool cancelTerms = false)
        {
            string desktopName = interactive ? null : "HoodwinInstaller" + Guid.NewGuid().ToString("N");
            IntPtr desk = interactive ? GetThreadDesktop(GetCurrentThreadId()) :
                CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            if (desk == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var results = new List<string>();
                bool uninstall = Path.GetFileName(setup).Equals("Uninstall.exe",StringComparison.OrdinalIgnoreCase);
                string[][] rows = File.ReadAllLines(catalog).Where(s => s.Length > 0 && !s.StartsWith("#")).Select(s => s.Split('|')).ToArray();
                Directory.CreateDirectory(evidence);
                for (int index = 0; index < rows.Length; index++)
                {
                    string[] row = rows[index];
                    if (cancelTerms && row[0] != "en") continue;
                    if (interactive && row[0] != "ru") continue;
                    int pid = attachedSetupPid;
                    if (pid == 0)
                    {
                        var startup = new Startup { size = Marshal.SizeOf(typeof(Startup)), desktop = desktopName };
                        // Simulate a shell requesting an initially minimized wizard. The picker has its own process.
                        if (!interactive && index == 0) { startup.flags = 1; startup.show = 2; }
                        Handles handles;
                        string command = uninstall && (interactive || !String.IsNullOrEmpty(installedRoot)) ?
                            "\"" + setup + "\" _?=" + (String.IsNullOrEmpty(installedRoot) ? Path.GetDirectoryName(setup) : installedRoot) : null;
                        if (!CreateProcess(setup, command, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero,
                            Path.GetDirectoryName(setup), ref startup, out handles)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        CloseHandle(handles.thread); CloseHandle(handles.process);
                        pid = handles.pid;
                    }
                    using (var child = Process.GetProcessById(pid))
                    {
                        IntPtr picker = IntPtr.Zero;
                        try
                        {
                            int pickerPid = interactive ? Wait(() => (IntPtr)PickerProcess(child.Id), "Installer's picker process").ToInt32() : 0;
                            picker = Wait(() => Windows(desk,true).FirstOrDefault(w => (!interactive || WindowProcess(w) == pickerPid) && Windows(w,false)
                                .Any(c => Class(c).IndexOf("COMBOBOX",StringComparison.OrdinalIgnoreCase) >= 0)), "Setup language picker");
                            var controls = Windows(picker,false);
                            var combo = controls.First(w => Class(w).IndexOf("COMBOBOX",StringComparison.OrdinalIgnoreCase) >= 0);
                            if (interactive)
                            {
                                Wait(() =>
                                {
                                    Bounds bounds;
                                    GetWindowRect(combo, out bounds);
                                    var center = new Point((bounds.left + bounds.right) / 2,(bounds.top + bounds.bottom) / 2);
                                    return !IsIconic(picker) && GetAncestor(WindowFromPoint(center),2) == picker ? picker : IntPtr.Zero;
                                }, "Language picker visible above other windows before interaction");
                                results.Add("Language selector visible above other windows before probe interaction.");
                            }
                            if (interactive && GetForegroundWindow() != picker)
                            {
                                // Put the picker in the same initial state as a user selecting a language.
                                if (!SetForegroundWindow(picker))
                                    System.Windows.Automation.AutomationElement.FromHandle(combo).SetFocus();
                                Wait(() => GetForegroundWindow() == picker ? picker : IntPtr.Zero, "Language picker foreground before confirming");
                            }
                            if ((int)SendMessage(combo,0x0146,IntPtr.Zero,IntPtr.Zero) != rows.Length) throw new Exception("Picker language count");
                            SendMessage(combo,0x014e,(IntPtr)index,IntPtr.Zero);
                            SendMessage(GetParent(combo),0x0111,(IntPtr)((1 << 16) | (GetDlgCtrlID(combo) & 0xffff)),combo);
                            controls = Windows(picker,false);
                            if (!controls.Any(w => TextOf(w) == row[4]) || !controls.Any(w => TextOf(w) == row[5]))
                                throw new Exception("Picker captions: " + row[0]);
                            var confirm = controls.First(w => Class(w).IndexOf("BUTTON",StringComparison.OrdinalIgnoreCase) >= 0 && TextOf(w) != row[5]);
                            Capture(picker,Path.Combine(evidence,row[0] + "-picker.png"));
                            PostMessage(confirm,0x00f5,IntPtr.Zero,IntPtr.Zero);
                            if (!uninstall)
                            {
                                var terms = Wait(() => Windows(desk,true).FirstOrDefault(w => WindowProcess(w) == child.Id &&
                                    Windows(w,false).Any(c => GetDlgCtrlID(c) == 1000 && Class(c).StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase))),
                                    "Microsoft terms " + row[0]);
                                var editor = Windows(terms,false).Single(c => GetDlgCtrlID(c) == 1000);
                                var agreement = new StringBuilder(65536);
                                SendMessage(editor, 0x000D, (IntPtr)agreement.Capacity, agreement);
                                string button = TextOf(GetDlgItem(terms,1));
                                Capture(terms,Path.Combine(evidence,row[0] + "-terms.png"));
                                if (!agreement.ToString().Contains("MICROSOFT .NET LIBRARY") ||
                                    !agreement.ToString().Contains("EULAID:WIN10SDK") ||
                                    !agreement.ToString().Contains("GNU GPL version 3 only") ||
                                    String.IsNullOrWhiteSpace(button) || (row[0] == "en" && !button.Replace("&","").Contains("Agree")))
                                    throw new Exception("Incomplete Microsoft terms or button: " + row[0] + " / " + agreement.Length + " / " + button);
                                if (cancelTerms)
                                {
                                    var processHandle = child.Handle;
                                    PostMessage(GetDlgItem(terms,2),0x00f5,IntPtr.Zero,IntPtr.Zero);
                                    int exitCode;
                                    if (!child.WaitForExit(6000) || !GetExitCodeProcess(processHandle,out exitCode) || exitCode == 0)
                                        throw new Exception("Terms cancellation");
                                    results.Add("Cancelled at Microsoft terms before destination selection.");
                                    continue;
                                }
                                results.Add(row[0] + ": Microsoft terms / " + button);
                                PostMessage(GetDlgItem(terms,1),0x00f5,IntPtr.Zero,IntPtr.Zero);
                            }
                            var wizard = Wait(() => Windows(desk,true).FirstOrDefault(w => (!interactive || WindowProcess(w) == child.Id) && Windows(w,false).Any(c =>
                                uninstall ? TextOf(c) == row[6] : GetDlgCtrlID(c) == 1019)), "NSIS page " + row[0]);
                            Wait(() => !IsIconic(wizard) && (!interactive || GetForegroundWindow() == wizard) ? wizard : IntPtr.Zero,
                                "Wizard restored and active after language selection");
                            if (interactive) results.Add("Picker active before confirmation. Wizard restored and foreground without probe activation after confirmation.");
                            string page = uninstall ? "removal" : "directory";
                            Capture(wizard,Path.Combine(evidence,row[0] + "-" + page + ".png"));
                            var captions = Windows(wizard,false).Select(TextOf).Where(s => !String.IsNullOrWhiteSpace(s)).ToArray();
                            File.WriteAllLines(Path.Combine(evidence,row[0] + "-" + page + ".txt"),captions);
                            if (uninstall)
                            {
                                var buttons = Windows(wizard,false).Where(c => Class(c).Equals("Button",StringComparison.OrdinalIgnoreCase)).ToArray();
                                var keep = buttons.First(c => TextOf(c) == row[6]);
                                var delete = buttons.First(c => TextOf(c) == row[7]);
                                if (!captions.Contains(row[8]) || (int)SendMessage(keep,0x00f0,IntPtr.Zero,IntPtr.Zero) != 1)
                                    throw new Exception("Removal warning or default choice");
                                SendMessage(delete,0x00f5,IntPtr.Zero,IntPtr.Zero);
                                if ((int)SendMessage(delete,0x00f0,IntPtr.Zero,IntPtr.Zero) != 1) throw new Exception("Delete data choice");
                                results.Add(row[0] + ": " + row[6] + " | " + row[7]);
                            }
                            else
                            {
                                var edit = Windows(wizard,false).First(c => GetDlgCtrlID(c) == 1019);
                                string selected = TextOf(edit);
                                string expected = String.IsNullOrEmpty(installedRoot) ?
                                    (requestedDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Hoodwin")) : installedRoot;
                                if (!String.Equals(selected, expected, StringComparison.OrdinalIgnoreCase)) throw new Exception("Default path: " + selected);
                                var required = Windows(wizard,false).First(c => GetDlgCtrlID(c) == 1023);
                                if (!System.Text.RegularExpressions.Regex.IsMatch(TextOf(required), @"[1-9]"))
                                    throw new Exception("Displayed runtime size: " + TextOf(required));
                                if (String.IsNullOrEmpty(installedRoot))
                                {
                                    string custom = Path.Combine(evidence, "Custom install path");
                                    SendMessage(edit,0x000c,IntPtr.Zero,custom);
                                    if (!String.Equals(TextOf(edit),custom,StringComparison.Ordinal)) throw new Exception("Editable destination");
                                }
                                else if (IsWindowEnabled(edit) || TextOf(GetDlgItem(wizard,1)) != row[repair ? 12 : 13])
                                    throw new Exception("Maintenance destination or action");
                                results.Add(row[0] + ": " + TextOf(GetDlgItem(wizard,1)) + " | " + selected);
                                if (!interactive)
                                {
                                    var button = GetDlgItem(wizard,1);
                                    File.WriteAllText(Path.Combine(evidence,row[0] + "-maintenance.txt"), row[0] + ": " +
                                        CheckMaintenanceButton(button,row[13],Path.Combine(evidence,row[0] + "-update-button.png")) + ", " +
                                        CheckMaintenanceButton(button,row[12],null));
                                }
                            }
                            PostMessage(GetDlgItem(wizard,2),0x00f5,IntPtr.Zero,IntPtr.Zero);
                            Wait(() => Windows(desk,true).Contains(wizard) ? IntPtr.Zero : (IntPtr)1, "Wizard closed");
                            if (!child.WaitForExit(6000)) throw new TimeoutException("Wizard cancellation");
                        }
                        finally
                        {
                            if (!child.HasExited && picker != IntPtr.Zero && IsWindowVisible(picker))
                                PostMessage(picker,0x0010,IntPtr.Zero,IntPtr.Zero);
                            if (!child.HasExited && !child.WaitForExit(1000)) { child.Kill(); child.WaitForExit(); }
                        }
                    }
                }
                return results.ToArray();
            }
            finally { if (!interactive) CloseDesktop(desk); }
        }
    }
}
