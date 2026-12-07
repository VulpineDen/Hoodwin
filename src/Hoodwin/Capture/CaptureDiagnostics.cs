using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal sealed record CaptureWindow(string Role, IntPtr Handle, bool WpfVisible);
internal sealed record CaptureRectangle(int Left, int Top, int Width, int Height)
{
    public static CaptureRectangle From(Rectangle rect) => new(rect.Left, rect.Top, rect.Width, rect.Height);
    public static CaptureRectangle From(Native.RECT rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
}

// Structural diagnostics only, invoked by the explicit screenshot action.
// Never read window titles, document text, pixels, clipboard or browser state.
internal sealed class CaptureDiagnostics(string path, AttachedWindow target, Func<CaptureWindow[]> ownWindows)
{
    const int LogFormatVersion = 1, LogNewlineBytes = 2;
    internal const long MaxLogBytes = 256 * 1024;
    public static string DefaultPath => Path.Combine(HoodwinApplication.PrivateDirectory, "screenshot-diagnostics.jsonl");
    readonly string attempt = Guid.NewGuid().ToString("N");
    public bool LastWriteSucceeded { get; private set; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int maximum);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Native.RECT rect);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", SetLastError = true)] static extern bool GetLayeredWindowAttributes(IntPtr window, out uint color, out byte alpha, out uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetFrameBounds(IntPtr window, int attribute, out Native.RECT value, int size);

    internal static object Describe(IntPtr handle)
    {
        bool exists = handle != IntPtr.Zero && Native.IsWindow(handle);
        int pid = exists ? Native.ProcessId(handle) : 0;
        string? processName = null;
        if (pid > 0) {
            try { using var process = Process.GetProcessById(pid); processName = process.ProcessName; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        const int classNameCapacity = 256;
        var className = new StringBuilder(classNameCapacity);
        if (exists) GetClassName(handle, className, className.Capacity);
        const int styleIndex = -16, layeredStyle = 0x80000, topmostStyle = 0x8;
        const uint alphaLayerFlag = 2, ownerWindow = 4;
        const int dwmCloaked = 14, dwmExtendedFrameBounds = 9;
        uint style = exists ? unchecked((uint)Native.GetWindowLong(handle, styleIndex)) : 0;
        uint extended = exists ? unchecked((uint)Native.GetWindowLong(handle, Native.ExtendedStyleIndex)) : 0;
        bool layered = (extended & layeredStyle) != 0;
        uint layerFlags = 0; byte alpha = 0; int? layerError = null;
        bool layerAvailable = false;
        if (layered) {
            layerAvailable = GetLayeredWindowAttributes(handle, out _, out alpha, out layerFlags);
            if (!layerAvailable) layerError = Marshal.GetLastWin32Error();
        }
        int? cloaked = exists && DwmGetWindowAttribute(handle, dwmCloaked, out int cloak, sizeof(int)) == 0 ? cloak : null;
        CaptureRectangle? rect = exists && GetWindowRect(handle, out var r) ? CaptureRectangle.From(r) : null;
        CaptureRectangle? frame = exists && DwmGetFrameBounds(handle, dwmExtendedFrameBounds, out var f, Marshal.SizeOf<Native.RECT>()) == 0 ? CaptureRectangle.From(f) : null;
        return new {
            handle = Hex(handle), exists, pid, processName, className = className.ToString(),
            isHoodwinProcess = pid == Environment.ProcessId,
            visible = exists && Native.IsWindowVisible(handle), minimized = exists && Native.IsIconic(handle),
            style = "0x" + style.ToString("X8"), extendedStyle = "0x" + extended.ToString("X8"),
            topmost = (extended & topmostStyle) != 0, transparentStyle = (extended & Native.TransparentStyle) != 0,
            noActivate = (extended & Native.NoActivateStyle) != 0, layered, layerAvailable, layerError,
            layerFlags = layerAvailable ? (uint?)layerFlags : null,
            globalAlpha = layerAvailable && (layerFlags & alphaLayerFlag) != 0 ? (byte?)alpha : null,
            cloaked, rect, frame, owner = exists ? Hex(GetWindow(handle, ownerWindow)) : null,
            dpi = exists ? Native.GetDpiForWindow(handle) : 0
        };
    }
    static string Hex(IntPtr handle) => "0x" + handle.ToInt64().ToString("X");

    public void Record(string phase, IntPtr blocker = default, Rectangle? client = null)
    {
        LastWriteSucceeded = false;
        try {
            var own = ownWindows();
            var entry = new {
                version = LogFormatVersion, utc = DateTime.UtcNow, attempt, phase,
                target = Describe(target.Handle), foreground = Describe(Native.GetForegroundWindow()),
                client = client.HasValue ? CaptureRectangle.From(client.Value) : null,
                blocker = blocker != IntPtr.Zero ? Describe(blocker) : null,
                blockerRole = own.FirstOrDefault(window => window.Handle == blocker && blocker != IntPtr.Zero)?.Role,
                ownWindows = own.Select(window => new { role = window.Role, wpfVisible = window.WpfVisible, native = Describe(window.Handle) }).ToArray()
            };
            string json = JsonSerializer.Serialize(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(json) + LogNewlineBytes > MaxLogBytes)
                File.Move(path, path + ".previous", true);
            File.AppendAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
            LastWriteSucceeded = true;
        } catch (Exception) {
            // Diagnostics must never enable a rejected capture or fail a valid one.
        }
    }
}
