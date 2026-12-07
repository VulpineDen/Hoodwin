internal static class HermesEfforts
{
    public const string Default = "Profile default";
    public static string? Value(string? selection) => selection == Default ? null : selection;
    public static ComboBox Combo(string name)
    {
        var field = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = name };
        field.Items.Add(Default);
        field.Items.AddRange(HermesProvider.Efforts);
        field.SelectedItem = Default;
        return field;
    }
}
