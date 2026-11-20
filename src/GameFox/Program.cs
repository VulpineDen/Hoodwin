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
            using var singleInstance = new Mutex(true, "Local\\GameFox.Stage1", out bool firstInstance);
            if (!firstInstance) {
                MessageBox.Show("GameFox is already running. Open Settings from its system tray icon.", "GameFox");
                return;
            }
            Application.Run(new GameFoxApplication());
        }
    }
}
