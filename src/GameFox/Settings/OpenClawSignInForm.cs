internal sealed class OpenClawSignInForm : GameFoxForm
{
    const int CredentialFieldWidthPixels = 400;
    static readonly TimeSpan AccessCheckTimeout = TimeSpan.FromSeconds(45);
    readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    CancellationTokenSource? checking;
    bool authorized, dismissed;
    Exception? failure;

    internal OpenClawSignInForm(Uri endpoint, OpenClawAccess access, OpenClawChannel channel, Func<CancellationToken, Task<bool>> verify)
    {
        Text = "Authorize GameFox · " + endpoint.Authority;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = MaximizeBox = false;
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = SettingsLayout.PagePadding };
        var guidance = new Label { AutoSize = true, MaximumSize = new(CredentialFieldWidthPixels, 0), Text = channel.AccessMessage };
        var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "OpenClaw credential type" };
        kind.Items.AddRange(["Gateway token", "Gateway password"]);
        kind.SelectedIndex = 0;
        var value = new TextBox { UseSystemPasswordChar = true, Width = CredentialFieldWidthPixels, AccessibleName = "Gateway credential" };
        var submit = new Button { Text = "Use credential", AutoSize = true, Enabled = false };
        var retry = new Button { Text = "Retry", AutoSize = true, Visible = channel.PairingPending || access.RequiresSignIn(endpoint) };
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        value.TextChanged += (_, _) => submit.Enabled = checking == null && !string.IsNullOrWhiteSpace(value.Text);
        submit.Click += async (_, _) => await CheckAsync(useCredential: true);
        retry.Click += async (_, _) => await CheckAsync(useCredential: false);
        cancel.Click += (_, _) => Close();
        panel.Controls.AddRange([new Label { AutoSize = true, MaximumSize = guidance.MaximumSize, Text = endpoint.AbsoluteUri },
            guidance, kind, value, submit, retry, cancel]);
        Controls.Add(panel);
        AcceptButton = channel.PairingPending ? retry : submit;
        CancelButton = cancel;
        FormClosing += (_, e) =>
        {
            if (checking == null) return;
            dismissed = true;
            e.Cancel = true;
            checking.Cancel();
        };
        FormClosed += (_, _) => closed.TrySetResult();

        async Task CheckAsync(bool useCredential)
        {
            if (checking != null) return;
            using var timeout = new CancellationTokenSource(AccessCheckTimeout);
            checking = timeout;
            kind.Enabled = value.Enabled = submit.Enabled = retry.Enabled = false;
            guidance.Text = "Checking access to the Gateway…";
            try
            {
                if (useCredential) access.SaveCredential(endpoint, kind.SelectedIndex == 0 ? "token" : "password", value.Text);
                value.Clear();
                authorized = await verify(timeout.Token);
                if (IsDisposed) return;
                if (!dismissed && !authorized && channel.PairingPending)
                {
                    guidance.Text = channel.AccessMessage;
                    retry.Visible = retry.Enabled = kind.Enabled = value.Enabled = true;
                    AcceptButton = retry;
                    retry.Focus();
                    return;
                }
                if (!authorized) failure = new IOException(channel.AccessMessage);
            }
            catch (Exception ex) { failure = ex is OperationCanceledException ? new IOException("The OpenClaw access check timed out.") : ex; }
            finally { checking = null; }
            if (!IsDisposed) Close();
        }
    }

    internal async Task<bool> RunAsync()
    {
        Show(Form.ActiveForm);
        await closed.Task;
        return Result();
    }

    internal bool Result()
    {
        if (dismissed) return false;
        if (failure != null) throw failure;
        return authorized;
    }
}
