using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace Hoodwin.Localization;

internal sealed record LanguageChoice(string Tag, string Name);

internal sealed class UiLanguage : INotifyPropertyChanged
{
    internal static readonly LanguageChoice[] Choices = [
        new("en", "English"), new("es", "Español"), new("de", "Deutsch"), new("fr", "Français"),
        new("zh-Hans", "简体中文"), new("ru", "Русский"), new("uk", "Українська"), new("ko", "한국어"),
        new("ja", "日本語"), new("el", "Ελληνικά"), new("tlh", "tlhIngan Hol")
    ];
    internal static UiLanguage Current { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? Changed;
    internal string Tag { get; private set; } = "en";
    Dictionary<string, string> entries = Read("en");
    CultureInfo format = CultureInfo.GetCultureInfo("en");

    internal static Dictionary<string, string> Read(string tag)
    {
        using var resource = typeof(UiLanguage).Assembly.GetManifestResourceStream($"Hoodwin.Localization.{tag}.json")
            ?? throw new InvalidDataException($"Missing language catalog: {tag}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)!;
    }

    internal static string? Supported(string? tag) => Array.Find(Choices,
        choice => string.Equals(choice.Tag, tag, StringComparison.OrdinalIgnoreCase))?.Tag;

    internal void Select(string? saved)
    {
        var next = Supported(saved) ?? "en";
        if (next == Tag) return;
        entries = Read(next);
        format = next == "tlh" ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(next);
        Tag = next;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        Changed?.Invoke();
    }

    public string this[string key] => entries[key];
    internal bool Contains(string key) => key != null && entries.ContainsKey(key);
    internal static System.Windows.Data.Binding Binding(string key, params object?[] values) =>
        new($"[{key}]") { Source = Current, Mode = BindingMode.OneWay,
            Converter = values.Length == 0 ? null : FormatBinding.Instance, ConverterParameter = values };
    sealed class FormatBinding : IValueConverter
    {
        internal static readonly FormatBinding Instance = new();
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            string.Format(Current.format, (string)value, (object?[])parameter);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
    internal static string Get(string key) => Current[key];
    internal static string Format(string key, params object?[] values) =>
        string.Format(Current.format, Current[key], values);
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        UiLanguage.Binding(key).ProvideValue(serviceProvider);
}
