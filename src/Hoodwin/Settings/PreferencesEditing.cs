using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using W = System.Windows.Controls;
using P = System.Windows.Controls.Primitives;

namespace Hoodwin.Desktop;

public partial class PreferencesView
{
    sealed record Editor(W.TextBlock Feedback, Func<HoodwinSettings, string> SavedText,
        Func<HoodwinSettings, HoodwinSettings> ReadEdit);
    readonly Dictionary<W.TextBox, Editor> editors = [];
    readonly HashSet<W.TextBox> edited = [];
    readonly Dictionary<W.TextBox, UiMessage> editErrors = [];
    UiMessage? memoryApplyError;

    void ConnectEditors()
    {
        Number(TimeoutInput, TimeoutMessage, HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds,
            s => s.HandshakeTimeoutSeconds, (s, n) => s with { HandshakeTimeoutSeconds = n });
        Number(Dim, OverlayResult, RegionSelection.MinDimmingPercent, RegionSelection.MaxDimmingPercent,
            s => s.RegionDimmingPercent, (s, n) => s with { RegionDimmingPercent = n });
        Number(Duration, OverlayResult, ResponseNotification.MinSeconds, ResponseNotification.MaxSeconds,
            s => s.ResponseNotificationSeconds, (s, n) => s with { ResponseNotificationSeconds = n });
        Number(TextBudget, MemoryResult, HistoryLimits.MinTextMiB, HistoryLimits.MaxTextMiB,
            s => s.HistoryTextMemoryMiB, (s, n) => s with { HistoryTextMemoryMiB = n });
        Number(ImageBudget, MemoryResult, HistoryLimits.MinImageMiB, HistoryLimits.MaxImageMiB,
            s => s.HistoryImageMemoryMiB, (s, n) => s with { HistoryImageMemoryMiB = n });
        Number(Depth, MemoryResult, HistoryLimits.MinHistoryTurns, HistoryLimits.MaxHistoryTurns,
            s => s.HistoryDepth, (s, n) => s with { HistoryDepth = n });
        Number(Preload, MemoryResult, HistoryLimits.MinHistoryTurns, HistoryLimits.MaxHistoryTurns,
            s => s.HistoryPreload, (s, n) => s with { HistoryPreload = n });

        PreviewMouseDown += (_, e) => { if (IsPassive(e.OriginalSource as DependencyObject)) EndEditing(); };
        // All editors are single-line. The page owns wheel scrolling, even over the focused field.
        PreviewMouseWheel += (_, _) => EndEditing();
    }

    // Buttons inside the scrollbar must still page and drag normally after focus leaves the editor.
    bool IsPassive(DependencyObject? element)
    {
        for (; element != null && element != Surface; element = element is Visual
            ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is P.ScrollBar) return true;
            if (element is UIElement { IsEnabled: true } &&
                element is P.TextBoxBase or W.TabItem or W.ComboBox or W.ComboBoxItem or P.ButtonBase and not P.RepeatButton)
                return false;
        }
        return true;
    }

    internal void EndEditing()
    {
        if (Keyboard.FocusedElement is W.TextBox editor && editors.ContainsKey(editor)) Surface.Focus();
    }

    static bool OnlyDigits(string text) => text.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0;

    static int? BoundedNumber(string text, int min, int max)
    {
        if (text.Length == 0 || !OnlyDigits(text)) return null;
        // An unsigned decimal too large for Int32 exceeds every Preferences maximum.
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? Math.Clamp(value, min, max) : max;
    }

    void Number(W.TextBox field, W.TextBlock feedback, int min, int max, Func<HoodwinSettings, int> read,
        Func<HoodwinSettings, int, HoodwinSettings> write)
    {
        InputMethod.SetIsInputMethodEnabled(field, false);
        field.PreviewTextInput += (_, e) => { if (!OnlyDigits(e.Text)) e.Handled = true; };
        field.PreviewKeyDown += (_, e) => { if (e.Key == Key.Space) e.Handled = true; };
        System.Windows.DataObject.AddPastingHandler(field, (_, e) =>
        {
            if (e.DataObject.GetData(System.Windows.DataFormats.UnicodeText) is string text && OnlyDigits(text))
                e.FormatToApply = System.Windows.DataFormats.UnicodeText;
            else e.CancelCommand();
        });
        // UI Automation and routed edits can replace the text without a composition event.
        string previous = field.Text;
        field.TextChanged += (_, _) =>
        {
            if (OnlyDigits(field.Text)) { previous = field.Text; return; }
            int caret = field.CaretIndex;
            field.Text = previous;
            field.CaretIndex = Math.Min(caret, previous.Length);
        };
        Register(field, feedback, s => read(s).ToString(CultureInfo.InvariantCulture),
            s => write(s, BoundedNumber(field.Text, min, max) ?? throw UiMessage.Resource("NumberError", min, max, read(s)).AsException(text => new InvalidDataException(text))));
    }

    void Register(W.TextBox field, W.TextBlock feedback, Func<HoodwinSettings, string> read, Func<HoodwinSettings, HoodwinSettings> edit)
    {
        editors.Add(field, new(feedback, read, edit));
        field.TextChanged += (_, _) => { if (!rendering && controller.SettingsLoaded) edited.Add(field); };
        field.LostKeyboardFocus += (_, _) => CommitEditor(field);
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            EndEditing();
            e.Handled = true;
        };
    }

    internal string? CommitEdits()
    {
        string? failure = null;
        foreach (var field in edited.ToArray())
            if (CommitEditor(field) is { } error) failure = error;
        return failure;
    }

    string? CommitEditor(W.TextBox field)
    {
        if (released || !edited.Remove(field)) return null;
        var editor = editors[field];
        try
        {
            var saved = controller.Settings;
            var next = editor.ReadEdit(saved);
            if (next != saved)
            {
                if (field == TimeoutInput) controller.SetHandshakeTimeoutSeconds(next.HandshakeTimeoutSeconds);
                else if (editor.Feedback == MemoryResult)
                    _ = ObserveMemoryUpdateAsync(controller.SetHistoryMemoryAsync(next.HistoryTextMemoryMiB, next.HistoryImageMemoryMiB,
                        next.HistoryDepth, next.HistoryPreload));
                else controller.SetHotkeys(next.AttachHotkey, next.ChatHotkey, next.SendEscapeToGame, next.ResponseNotificationSeconds,
                    next.ScreenshotHotkey, next.RegionHotkey, next.RegionDimmingPercent);
            }
            ShowSavedField(field, editor);
            editErrors.Remove(field);
            ShowEditorFeedback(editor.Feedback);
            return null;
        }
        catch (Exception ex) when (IsPreferenceError(ex))
        {
            edited.Add(field);
            bool writeFailed = ex is IOException or UnauthorizedAccessException;
            editErrors[field] = writeFailed ? UiMessage.WithDetail("CannotSave", ex) : UiMessage.From(ex);
            ShowEditorFeedback(editor.Feedback);
            return writeFailed ? editor.Feedback.Text : null;
        }
    }

    void ShowSavedField(W.TextBox field, Editor editor)
    {
        string saved = editor.SavedText(controller.Settings);
        if (field.Text != saved) field.Text = saved;
        edited.Remove(field);
    }

    async Task ObserveMemoryUpdateAsync(Task applying)
    {
        try { await applying; memoryApplyError = null; }
        catch (Exception ex) when (IsPreferenceError(ex)) { memoryApplyError = UiMessage.From(ex); }
        if (!released) ShowEditorFeedback(MemoryResult);
    }

    void ShowEditorFeedback(W.TextBlock feedback)
    {
        var errors = editErrors.Where(pair => editors[pair.Key].Feedback == feedback).Select(pair => AutomationProperties.GetName(pair.Key) + " — " + pair.Value);
        if (feedback == MemoryResult && memoryApplyError is { } message) errors = errors.Append(message.ToString());
        feedback.Text = string.Join(Environment.NewLine, errors);
    }
}
