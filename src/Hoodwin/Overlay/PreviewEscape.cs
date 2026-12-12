using System.Runtime.InteropServices;
using System.Windows.Threading;

// Route bare Esc before WPF keyboard translation while the screenshot or its game has focus.
internal sealed class PreviewEscape(Dispatcher dispatcher, Func<Action?> getDismissal) : IDisposable
{
    const int LowLevelKeyboard = 13, ActionCode = 0;
    const int KeyDown = 0x0100, KeyUp = 0x0101, SystemKeyDown = 0x0104, SystemKeyUp = 0x0105;
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate IntPtr KeyboardHook(int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    static extern IntPtr SetWindowsHookEx(int type, KeyboardHook callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr message, IntPtr data);

    IntPtr hook;
    KeyboardHook? callback;
    bool enabled, queued, escapeDown;

    internal void Update(bool enabled)
    {
        this.enabled = enabled;
        if (!enabled) {
            if (!escapeDown) ReleaseHook();
            return;
        }
        if (hook != IntPtr.Zero) return;
        callback ??= HandleKeyboard;
        hook = SetWindowsHookEx(LowLevelKeyboard, callback, GetModuleHandle(null), 0);
    }

    IntPtr HandleKeyboard(int code, IntPtr message, IntPtr data)
    {
        // The first field of KBDLLHOOKSTRUCT is the virtual key code.
        if (code != ActionCode || Marshal.ReadInt32(data) != (int)Keys.Escape)
            return CallNextHookEx(hook, code, message, data);
        int keyMessage = message.ToInt32();
        if (escapeDown && keyMessage is KeyDown or KeyUp or SystemKeyDown or SystemKeyUp) {
            if (keyMessage is KeyUp or SystemKeyUp) {
                escapeDown = false;
                if (!enabled) ReleaseHook();
            }
            return new IntPtr(1);
        }
        if (!enabled || keyMessage != KeyDown || Native.HotkeyModifiersDown() || getDismissal() is not { } dismiss)
            return CallNextHookEx(hook, code, message, data);
        escapeDown = true;
        if (!queued) {
            queued = true;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => {
                queued = false;
                dismiss();
            }));
        }
        return new IntPtr(1);
    }

    public void Dispose()
    {
        enabled = escapeDown = false;
        ReleaseHook();
    }

    void ReleaseHook()
    {
        if (hook != IntPtr.Zero && UnhookWindowsHookEx(hook)) hook = IntPtr.Zero;
    }
}
