using Microsoft.Web.WebView2.WinForms;

internal sealed partial class SetupBrowser
{
    void AttachBrowserControl(WebView2 browser)
    {
        browser.Dock = DockStyle.Fill;
        browser.SourceChanged += (_, _) => { if (_authenticationVisible) UpdateSignInSite(); };
        Controls.Add(browser);
        browser.BringToFront();
    }

    void UpdateSignInSite()
    {
        var uri = _web.Source;
        SetSignInSite(uri is { IsAbsoluteUri: true, Scheme: "https" } ? uri.Authority : "");
    }

    void PresentSignInWindow()
    {
        var owner = Application.OpenForms.OfType<LauncherForm>().FirstOrDefault(form => form.Visible);
        PrepareSignInWindow("ChatGPT sign in", owner, PreferredSignInWindowSizeDip);
        UpdateSignInSite();
        if (owner != null) Show(owner); else Show();
        Activate();
        _web.Focus();
    }

}
