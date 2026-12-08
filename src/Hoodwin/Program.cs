internal static class Program
{
    const int SharingViolationHResult = unchecked((int)0x80070020);
    [STAThread] static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var singleInstance = new Mutex(true, HoodwinProfile.SessionMutexName, out bool firstInstance);
        if (!firstInstance) {
            MessageBox.Show("Hoodwin is already running. Open Hoodwin from its system tray icon.", "Hoodwin");
            return;
        }

        HoodwinProfile profile;
        FileStream lease;
        try {
            profile = HoodwinProfile.CurrentUser();
            lease = profile.Acquire();
        }
        catch (IOException ex) when (ex.HResult == SharingViolationHResult) {
            MessageBox.Show("Your Hoodwin profile is in use. Close the other copy before starting Hoodwin.", "Hoodwin");
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            MessageBox.Show("Hoodwin could not open your local data folder. " + ex.Message,
                "Hoodwin", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using var profileOwner = lease;
        if (args.Contains("--transport-poc")) {
            using var form = new NovaForm(profile, args.Contains("--minimized"));
            form.StartTransport();
            Application.Run(form);
        } else {
            Application.Run(new HoodwinApplication(profile));
        }
    }
}
