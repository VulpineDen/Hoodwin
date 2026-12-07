internal sealed class OpenClawReasoningField : FlowLayoutPanel
{
    const string AgentDefault = "Agent default";
    readonly Label label = new() { AutoSize = true };
    readonly ComboBox levels = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "OpenClaw reasoning level" };
    OpenClawReasoning? displayed;
    bool rendering;
    internal event Action<string>? Edited;

    internal OpenClawReasoningField()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = Padding.Empty;
        Controls.Add(label);
        Controls.Add(levels);
        levels.SelectedIndexChanged += (_, _) => {
            if (!rendering && levels.SelectedItem is string value)
                Edited?.Invoke(value == AgentDefault ? OpenClawReasoning.Reset : value);
        };
    }

    internal void ShowReasoning(OpenClawReasoning? reasoning, string? draft, bool enabled, string caption)
    {
        Visible = reasoning != null;
        if (reasoning == null) return;
        rendering = true;
        label.Text = caption;
        if (displayed != reasoning)
        {
            displayed = reasoning;
            levels.Items.Clear();
            levels.Items.Add(AgentDefault);
            levels.Items.AddRange(reasoning.Levels);
        }
        var value = draft ?? reasoning.Level;
        levels.SelectedItem = value == null || value == OpenClawReasoning.Reset ? AgentDefault : value;
        levels.Enabled = enabled && reasoning.Levels.Length > 0;
        rendering = false;
    }
}
