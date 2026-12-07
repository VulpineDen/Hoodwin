using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using W = System.Windows.Controls;

namespace GameFox.Desktop;

public partial class PreferencesView
{
    sealed record Shortcut(W.Button Button, Func<GameFoxSettings, HotkeySpec> Read,
        Func<GameFoxSettings, HotkeySpec, GameFoxSettings> Assign);
    sealed record Swap(Shortcut Source, HotkeySpec Original, Shortcut Other, HotkeySpec Requested);

    Shortcut[] shortcuts = [];
    OverlayHotkeys? overlayHotkeys, localHotkeys;
    OverlayHotkeys Recorder => overlayHotkeys ?? (localHotkeys ??= new());
    Shortcut? recording;
    HotkeySpec? chord;
    Swap? proposedSwap;

    void ConnectShortcutButtons(OverlayHotkeys? hotkeys)
    {
        overlayHotkeys = hotkeys;
        shortcuts = [
            new(AttachKey, s => s.AttachHotkey, (s, key) => s with { AttachHotkey = key }),
            new(ChatKey, s => s.ChatHotkey, (s, key) => s with { ChatHotkey = key }),
            new(CaptureKey, s => s.ScreenshotHotkey, (s, key) => s with { ScreenshotHotkey = key }),
            new(RegionKey, s => s.RegionHotkey, (s, key) => s with { RegionHotkey = key })];
        foreach (var shortcut in shortcuts)
        {
            shortcut.Button.Click += (_, _) =>
            {
                if (recording == shortcut) return;
                CancelShortcut();
                StartShortcut(shortcut);
            };
        }
        SwapShortcut.Click += (_, _) => ConfirmSwap();
        PreviewKeyDown += (_, e) => ReadShortcutKey(e, down: true);
        PreviewKeyUp += (_, e) => ReadShortcutKey(e, down: false);
        PreviewMouseDown += (_, _) =>
        {
            if (recording?.Button.IsMouseOver != true && !SwapShortcut.IsMouseOver) CancelShortcut();
        };
        PreviewLostKeyboardFocus += (_, e) =>
        {
            if (recording != null && e.NewFocus != recording.Button ||
                proposedSwap != null && e.NewFocus != SwapShortcut && e.NewFocus != proposedSwap.Source.Button)
                CancelShortcut();
        };
    }

    void RenderShortcuts(GameFoxSettings settings)
    {
        foreach (var shortcut in shortcuts)
            if (shortcut != recording) shortcut.Button.Content = shortcut.Read(settings).DisplayName;
    }

    void StartShortcut(Shortcut shortcut)
    {
        if (!shortcut.Button.IsKeyboardFocused && !shortcut.Button.Focus()) return;
        var group = (W.Panel)ShortcutFeedback.Parent;
        group.Children.Remove(ShortcutFeedback);
        const int AfterControlAndHint = 2;
        var row = (W.DockPanel)shortcut.Button.Parent;
        group.Children.Insert(group.Children.IndexOf(row) + AfterControlAndHint, ShortcutFeedback);
        Recorder.BeginRecording();
        recording = shortcut;
        shortcut.Button.Tag = "Recording";
        shortcut.Button.Content = "Press shortcut…";
        SetShortcutMessage("Hold Ctrl, Alt, Shift or Win and press a letter, digit or function key (F1–F24). Esc cancels.");
    }

    void SetShortcutMessage(string message)
    {
        ShortcutMessage.Text = message;
        ShortcutFeedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (ShortcutFeedback.IsVisible) ShortcutFeedback.BringIntoView();
    }

    internal void CancelShortcut()
    {
        proposedSwap = null;
        chord = null;
        SwapShortcut.Visibility = Visibility.Collapsed;
        string? error = StopRecording();
        SetShortcutMessage(error ?? "");
    }

    string? StopRecording()
    {
        if (recording == null) return null;
        var button = recording.Button;
        recording = null;
        chord = null;
        button.Tag = null;
        RenderShortcuts(controller.Settings);
        return Recorder.EndRecording();
    }

    void ReadShortcutKey(System.Windows.Input.KeyEventArgs e, bool down)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (down && key == Key.Escape && (recording != null || proposedSwap != null))
        {
            e.Handled = true;
            var source = proposedSwap?.Source;
            CancelShortcut();
            source?.Button.Focus();
            return;
        }
        if (recording is not { } shortcut) return;
        if (key == Key.Tab)
        {
            CancelShortcut();
            return;
        }
        e.Handled = true;
        if (down && e.IsRepeat) return;
        // WPF ModifierKeys uses the same bit values as RegisterHotKey.
        int modifiers = (int)e.KeyboardDevice.Modifiers;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            if (chord == null) shortcut.Button.Content = modifiers == 0 ? "Press shortcut…" : HotkeySpec.ModifierPrefix(modifiers) + "…";
            return;
        }
        int mainKey = KeyInterop.VirtualKeyFromKey(key);
        if (down && chord == null)
        {
            var candidate = new HotkeySpec(modifiers, mainKey);
            if (!candidate.Valid)
            {
                SetShortcutMessage("Use at least one modifier with A–Z, 0–9 or F1–F24. Esc cancels.");
                return;
            }
            chord = candidate;
            shortcut.Button.Content = candidate.DisplayName;
        }
        // Wait for release so a held key cannot trigger the newly registered overlay action.
        if (down) return;
        if (chord is { } pressed && pressed.Key == mainKey) FinishShortcut(shortcut, pressed);
        else if (chord == null && new HotkeySpec(modifiers, mainKey) is { Valid: true } missed)
        {
            // Windows can deliver only key-up when another window owns the global shortcut.
            var restoreError = StopRecording();
            SetShortcutMessage(restoreError ?? $"GameFox did not receive {missed.DisplayName}. Windows or another app may be using it.");
        }
    }

    void FinishShortcut(Shortcut source, HotkeySpec candidate)
    {
        var settings = controller.Settings;
        var other = shortcuts.FirstOrDefault(s => s != source && s.Read(settings) == candidate);
        if (other == null)
        {
            SaveShortcut(source.Assign(settings, candidate));
            return;
        }
        if (StopRecording() is { } error) { SetShortcutMessage(error); return; }
        proposedSwap = new(source, source.Read(settings), other, candidate);
        SetShortcutMessage($"{candidate.DisplayName} is already used by {AutomationProperties.GetName(other.Button)}. Swap it with {source.Read(settings).DisplayName}?");
        SwapShortcut.Visibility = Visibility.Visible;
        SwapShortcut.Focus();
    }

    void ConfirmSwap()
    {
        if (proposedSwap is not { } swap) return;
        var settings = controller.Settings;
        CancelShortcut();
        swap.Source.Button.Focus();
        if (swap.Source.Read(settings) != swap.Original || swap.Other.Read(settings) != swap.Requested)
        {
            SetShortcutMessage("The shortcuts have changed. Record the combination again.");
            return;
        }
        Recorder.BeginRecording();
        recording = swap.Source;
        SaveShortcut(swap.Other.Assign(swap.Source.Assign(settings, swap.Requested), swap.Original));
    }

    void SaveShortcut(GameFoxSettings next)
    {
        string? error = null;
        try
        {
            if (next != controller.Settings && (error = Recorder.Reserve(next)) == null)
                controller.SetHotkeys(next.AttachHotkey, next.ChatHotkey, next.SendEscapeToGame,
                    screenshot: next.ScreenshotHotkey, region: next.RegionHotkey);
        }
        catch (Exception ex) when (IsPreferenceError(ex)) { error = "Could not save shortcut. " + ex.Message; }
        finally
        {
            if (StopRecording() is { } restoreError) error = (error + " " + restoreError).Trim();
            SetShortcutMessage(error ?? "");
        }
    }
}
