using System.ComponentModel;
using System.Diagnostics;

internal static class ProjectLinks
{
    static readonly Uri KoFiPage = new("https://ko-fi.com/hoodwin");
    internal static readonly Uri GitHubPage = new("https://github.com/VulpineDen/Hoodwin");

    internal static void OpenKoFi(Form owner, Action<Uri>? openPage) => Open(owner, KoFiPage, "KoFiOpenFailed", openPage);

    internal static void OpenGitHub(Form owner, Action<Uri>? openPage) => Open(owner, GitHubPage, "GitHubOpenFailed", openPage);

    static void Open(Form owner, Uri page, string errorKey, Action<Uri>? openPage)
    {
        try { (openPage ?? OpenBrowser)(page); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(owner, UiLanguage.Get(errorKey) + Environment.NewLine + page.AbsoluteUri,
                owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static void OpenBrowser(Uri page)
    {
        using var browser = Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
    }
}
