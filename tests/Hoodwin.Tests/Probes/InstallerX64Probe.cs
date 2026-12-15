using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// Compiled beside the installed fixture and launched with its actual deps.json and runtimeconfig.
internal static class InstallerX64Probe
{
    [STAThread]
    static int Main(string[] args)
    {
        int result = 1;
        using var form = new Form { ShowInTaskbar = false, Opacity = 0 };
        using var view = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(view);
        form.Shown += async (_, _) => {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, args[0]);
                await view.EnsureCoreWebView2Async(environment);
                foreach (var assembly in new[] { typeof(Form).Assembly, typeof(System.Windows.Application).Assembly })
                    if (!string.Equals(assembly.Location, Path.Combine(AppContext.BaseDirectory, assembly.GetName().Name + ".dll"),
                        StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Desktop assembly outside the package: " + assembly.Location);
                using var process = Process.GetCurrentProcess();
                var loader = Path.Combine(AppContext.BaseDirectory, "WebView2Loader.dll");
                if (!process.Modules.Cast<ProcessModule>().Any(m => string.Equals(m.FileName, loader, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("The packaged x64 WebView2 loader was not loaded.");
                var core = view.CoreWebView2;
                var loaded = new TaskCompletionSource<bool>();
                core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
                core.NavigateToString("<title>Hoodwin local x64 probe</title>");
                if (await loaded.Task && await core.ExecuteScriptAsync("document.title") == "\"Hoodwin local x64 probe\"") result = 0;
            }
            catch (Exception ex) { File.WriteAllText(Path.Combine(Path.GetDirectoryName(args[0]), "webview-error.txt"), ex.ToString()); }
            finally { form.Close(); }
        };
        Application.Run(form);
        return result;
    }
}
