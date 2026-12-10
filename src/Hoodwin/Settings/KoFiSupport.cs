using System.ComponentModel;
using System.Diagnostics;

internal static class KoFiSupport
{
    static readonly Uri Page = new("https://ko-fi.com/hoodwin");

    internal static void Open(Form owner, Action<Uri>? openPage)
    {
        try { (openPage ?? OpenBrowser)(Page); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(owner, UiLanguage.Get("KoFiOpenFailed") + Environment.NewLine + Page.AbsoluteUri,
                owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static void OpenBrowser(Uri page)
    {
        using var browser = Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
    }
}
