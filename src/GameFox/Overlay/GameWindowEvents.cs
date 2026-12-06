using System.Runtime.InteropServices;
using System.Windows.Threading;

// WinEvents are delivered by the message pump on the registering UI thread.
internal sealed class GameWindowEvents(Dispatcher dispatcher, Action refreshPlacement) : IDisposable
{
    const uint ObjectDestroy = 0x8001, ObjectHide = 0x8003, ObjectReorder = 0x8004, ObjectLocationChange = 0x800B;
    const uint ObjectCloaked = 0x8017, ObjectUncloaked = 0x8018;
    const uint Foreground = 0x0003, MoveSizeEnd = 0x000B, MinimizeStart = 0x0016, MinimizeEnd = 0x0017;
    const uint OutOfContext = 0, SkipOwnProcess = 0x0002;
    const int WindowObject = 0, ClientObject = -4, ObjectItself = 0;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void WinEventProc(IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
        WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);

    AttachedWindow? target;
    readonly List<IntPtr> hooks = [];
    WinEventProc? callback;
    bool queued, disposed;

    internal void Watch(AttachedWindow? window)
    {
        if (window == target) return;
        Unhook();
        if (window == null) return;
        var thread = Native.GetWindowThreadProcessId(window.Handle, out uint pid);
        if (thread == 0 || pid != window.Process.Pid) return;
        target = window;
        callback = OnEvent;
        Register(ObjectLocationChange, ObjectLocationChange, pid, thread);
        Register(ObjectDestroy, ObjectHide, pid, thread);
        Register(ObjectCloaked, ObjectUncloaked, pid, thread);
        Register(MoveSizeEnd, MoveSizeEnd, pid, thread);
        Register(MinimizeStart, MinimizeEnd, pid, thread);
        Register(Foreground, Foreground, 0, 0);
        Register(ObjectReorder, ObjectReorder, 0, 0, SkipOwnProcess);

        void Register(uint first, uint last, uint processId, uint threadId, uint flags = OutOfContext)
        {
            var handle = SetWinEventHook(first, last, IntPtr.Zero, callback, processId, threadId, flags);
            if (handle != IntPtr.Zero) hooks.Add(handle);
        }
    }

    void OnEvent(IntPtr hook, uint type, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (target == null || !hooks.Contains(hook) || childId != ObjectItself) return;
        if (type == Foreground ||
            (type == ObjectReorder && IsTopLevelReorder(window, objectId)) ||
            (window == target.Handle && objectId == WindowObject))
            QueueRefresh();
    }

    static bool IsTopLevelReorder(IntPtr window, int objectId)
    {
        const uint rootWindow = 2;
        if (window == IntPtr.Zero || window == Native.GetDesktopWindow()) return objectId is WindowObject or ClientObject;
        return objectId == WindowObject && GetAncestor(window, rootWindow) == window;
    }

    internal void QueueRefresh()
    {
        if (disposed || queued) return;
        queued = true;
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => {
            queued = false;
            if (!disposed) refreshPlacement();
        }));
    }

    void Unhook()
    {
        target = null;
        foreach (var handle in hooks) UnhookWinEvent(handle);
        hooks.Clear();
        callback = null;
    }

    public void Dispose()
    {
        disposed = true;
        Unhook();
    }
}
