// All application copies opened by a Windows user share this layout.
internal sealed class HoodwinProfile
{
    public HoodwinProfile(string localApplicationData)
    {
        if (!Path.IsPathFullyQualified(localApplicationData))
            throw UiMessage.Resource("LocalDataUnavailable").AsException(text => new IOException(text));
        Root = Path.Combine(localApplicationData, "Hoodwin");
    }

    public static HoodwinProfile CurrentUser() => new(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));

    public static string SessionMutexName
    {
        get
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return @"Local\Hoodwin." + identity.User!.Value;
        }
    }

    public string Root { get; }
    public string Settings => Path.Combine(Root, "settings.json");
    public string Browser => Path.Combine(Root, "browser-profile");
    public string Providers => Path.Combine(Root, "providers");
    public string Recovery => Path.Combine(Root, "recovery");
    public string UserJournal => Path.Combine(Recovery, "user-journal.json");
    public string Diagnostics => Path.Combine(Root, "diagnostics");
    public string Temporary => Path.Combine(Root, "temp");
    public string HistorySpill => Path.Combine(Temporary, "history");
    public string ManualTransport => Path.Combine(Root, "manual-transport");

    // A user can open the same profile from different Windows sessions.
    public FileStream Acquire()
    {
        using var transition = new ProfileTransition();
        if (File.Exists(ProfileTransition.PendingRecord(Root)))
            throw UiMessage.Resource("ProfileRemovalPending").AsException(text => new IOException(text));
        Directory.CreateDirectory(Root);
        return new FileStream(Path.Combine(Root, "profile.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }
}
