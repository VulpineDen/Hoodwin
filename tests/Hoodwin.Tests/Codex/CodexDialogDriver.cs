using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

// Drive only a native common dialog opened by this launcher's STA thread.
internal sealed class CodexDialogDriver : IDisposable
{
    delegate bool WindowVisitor(nint window, nint unused);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, WindowVisitor visitor, nint unused);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    readonly System.Windows.Forms.Timer timer = new() { Interval = 30 };

    internal Task<bool> CancelNext(IWin32Window owner, string title)
    {
        const uint getOwner = 4, wmCommand = 0x0111, wmClose = 0x0010;
        const int idCancel = 2;
        var thread = GetCurrentThreadId();
        var launcher = owner.Handle;
        var deadline = Stopwatch.StartNew();
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool matched = false, found = false;
        timer.Tick += Poll;
        timer.Start();
        return closed.Task;

        void Poll(object? sender, EventArgs args)
        {
            bool shown = false;
            EnumThreadWindows(thread, (window, _) =>
            {
                if (GetWindow(window, getOwner) != launcher || !Native.IsWindowVisible(window)) return true;
                var value = new StringBuilder(256);
                GetClassName(window, value, value.Capacity);
                if (value.ToString() != "#32770") return true;
                found = shown = true;
                GetWindowText(window, value, value.Capacity);
                if (value.ToString() == title)
                {
                    matched = true;
                    PostMessageW(window, wmCommand, idCancel, 0);
                }
                if (deadline.Elapsed > TimeSpan.FromSeconds(3)) PostMessageW(window, wmClose, 0, 0);
                return false;
            }, 0);
            if ((!found || shown) && deadline.Elapsed < TimeSpan.FromSeconds(8)) return;
            timer.Stop();
            timer.Tick -= Poll;
            closed.SetResult(matched && !shown);
        }
    }

    public void Dispose() => timer.Dispose();
}
