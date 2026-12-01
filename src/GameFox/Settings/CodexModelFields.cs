internal sealed class CodexModelFields : FlowLayoutPanel
{
    readonly ComboBox model = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Codex model" };
    readonly ComboBox effort = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Reasoning effort" };
    IReadOnlyList<CodexModel>? listed;
    CodexModel? listedHiddenModel, effortModel;
    string? unlistedModel, unlistedEffort;
    bool rendering;
    public event Action<CodexModelChoice>? ChoiceChanged;

    public CodexModelFields()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = Padding.Empty;
        Controls.AddRange([new Label { Text = "Model", AutoSize = true }, model,
            new Label { Text = "Reasoning", AutoSize = true }, effort]);
        model.SelectedIndexChanged += (_, _) => {
            if (rendering || model.SelectedItem is not CodexModel next) return;
            ChoiceChanged?.Invoke(next.ChoiceFor(effort.SelectedItem as string));
        };
        effort.SelectedIndexChanged += (_, _) => {
            if (!rendering && model.SelectedItem is CodexModel next && effort.SelectedItem is string level)
                ChoiceChanged?.Invoke(new(next.Name, level));
        };
    }

    public void ShowChoice(CodexChannel? channel, CodexModelChoice? choice, bool enabled)
    {
        rendering = true;
        var selected = channel?.FindModel(choice?.Model);
        var hidden = selected?.Hidden == true ? selected : null;
        var missingModel = selected == null ? choice?.Model : null;
        if (listed != channel?.Models || listedHiddenModel != hidden || unlistedModel != missingModel)
        {
            listed = channel?.Models;
            listedHiddenModel = hidden;
            unlistedModel = missingModel;
            model.Items.Clear();
            if (listed != null) model.Items.AddRange(listed.Where(entry => !entry.Hidden || entry == hidden).ToArray());
            if (missingModel != null) model.Items.Add(missingModel);
        }
        model.SelectedItem = (object?)selected ?? missingModel;
        var missingEffort = choice?.Effort is { } level && selected?.Efforts.Contains(level) != true ? level : null;
        if (effortModel != selected || unlistedEffort != missingEffort)
        {
            effortModel = selected;
            unlistedEffort = missingEffort;
            effort.Items.Clear();
            if (selected != null) effort.Items.AddRange(selected.Efforts);
            if (missingEffort != null) effort.Items.Add(missingEffort);
        }
        effort.SelectedItem = choice?.Effort ?? selected?.DefaultEffort;
        Visible = channel != null;
        model.Enabled = enabled && model.Items.Count != 0;
        effort.Enabled = model.Enabled && selected?.Efforts.Length > 0;
        rendering = false;
    }
}
