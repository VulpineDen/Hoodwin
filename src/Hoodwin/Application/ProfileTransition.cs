using System;
using System.Security.Principal;
using System.Threading;

// Setup and every application copy serialize opening or renaming this player's profile across Windows sessions.
internal sealed class ProfileTransition : IDisposable
{
    readonly Mutex gate;

    internal ProfileTransition()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            gate = new Mutex(false, @"Global\Hoodwin.ProfileTransition." + identity.User!.Value);
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
    }

    internal static string PendingRecord(string profile) { return profile + ".remove-pending"; }

    public void Dispose()
    {
        gate.ReleaseMutex();
        gate.Dispose();
    }
}
