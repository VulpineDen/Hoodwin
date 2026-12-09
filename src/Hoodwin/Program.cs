internal static class Program
{
    const int SharingViolationHResult = unchecked((int)0x80070020);
    [STAThread] static void Main(string[] args)
    {
        if (args.FirstOrDefault() == "--initialize-language")
        {
            Environment.ExitCode = InitializeLanguage(args);
            return;
        }
        ApplicationConfiguration.Initialize();
        using var singleInstance = new Mutex(true, HoodwinProfile.SessionMutexName, out bool firstInstance);
        if (!firstInstance) {
            ReadStartupLanguage();
            MessageBox.Show(UiLanguage.Get("AlreadyRunning"), "Hoodwin");
            return;
        }

        HoodwinProfile profile;
        FileStream lease;
        try {
            profile = HoodwinProfile.CurrentUser();
            lease = profile.Acquire();
        }
        catch (IOException ex) when (ex.HResult == SharingViolationHResult) {
            ReadStartupLanguage();
            MessageBox.Show(UiLanguage.Get("ProfileBusy"), "Hoodwin");
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            MessageBox.Show(UiMessage.WithDetail("LocalDataError", ex).ToString(),
                "Hoodwin", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using var profileOwner = lease;
        ReadStartupLanguage(profile);
        if (args.Contains("--transport-poc")) {
            using var form = new NovaForm(profile, args.Contains("--minimized"));
            form.StartTransport();
            Application.Run(form);
        } else {
            Application.Run(new HoodwinApplication(profile));
        }
    }

    static void ReadStartupLanguage(HoodwinProfile? profile = null)
    {
        try { UiLanguage.Current.Select(new SettingsStore((profile ?? HoodwinProfile.CurrentUser()).Settings).ReadLanguage()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { /* Normal startup reports any profile or settings error. */ }
    }

    internal static int InitializeLanguage(string[] args, HoodwinProfile? profile = null)
    {
        const int invalidArgument = 2, profileUnavailable = 1;
        bool confirmedChoice = args is ["--initialize-language", _, "--replace-existing"];
        if ((!confirmedChoice && args is not ["--initialize-language", _]) ||
            UiLanguage.Supported(args[1]) is not { } tag) return invalidArgument;
        try
        {
            profile ??= HoodwinProfile.CurrentUser();
            using var lease = profile.Acquire();
            new SettingsStore(profile.Settings).SetInstallerLanguage(tag, confirmedChoice);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { return profileUnavailable; }
    }
}
