internal static class Program
{
    [STAThread] static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--transport-poc")) {
            using var form = new NovaForm(args.Contains("--minimized"));
            form.StartTransport();
            Application.Run(form);
        } else {
            using var singleInstance = new Mutex(true, "Local\\Hoodwin.Stage1", out bool firstInstance);
            if (!firstInstance) {
                MessageBox.Show("Hoodwin is already running. Open Hoodwin from its system tray icon.", "Hoodwin");
                return;
            }
            Application.Run(new HoodwinApplication());
        }
    }
}
