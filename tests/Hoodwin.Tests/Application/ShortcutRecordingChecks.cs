using System.Runtime.InteropServices;
using Hoodwin.Desktop;
using C = System.Windows.Controls;

internal static partial class LauncherChecks
{
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    static async Task CheckShortcutRecordingAsync(StartupRun run, PreferencesForm form, PreferencesView view,
        SettingsStore store, string directory, Action<string, bool> check)
    {
        var saved = store.Load();
        using var probe = new OverlayHotkeys();
        var probeChat = new HotkeySpec(4, (int)Keys.F22);
        var probeCapture = new HotkeySpec(4, (int)Keys.F23);
        var probeRegion = new HotkeySpec(4, (int)Keys.F24);
        bool IsRegistered(HotkeySpec key)
        {
            bool occupied = probe.Configure(true, key, probeChat, probeCapture, probeRegion) != null;
            probe.Configure(false, key, probeChat, probeCapture, probeRegion);
            return occupied;
        }
        async Task Chord(C.Button button, Keys key, Action? afterKeyDown = null, Action? afterFirstModifier = null, Keys[]? modifiers = null)
        {
            var held = new Stack<Keys>();
            void Press(Keys part)
            {
                if (!button.IsKeyboardFocused || Native.GetForegroundWindow() != form.Handle)
                    throw new InvalidOperationException("The shortcut fixture must own keyboard input.");
                held.Push(part);
                keybd_event((byte)part, 0, 0, 0);
            }
            if (Native.HotkeyModifiersDown()) throw new InvalidOperationException("The fixture requires an idle keyboard.");
            try
            {
                foreach (var modifier in modifiers ?? [Keys.ControlKey, Keys.Menu, Keys.ShiftKey])
                {
                    Press(modifier);
                    if (held.Count == 1 && afterFirstModifier != null) { await Task.Delay(30); afterFirstModifier(); }
                }
                Press(key);
                await Task.Delay(30);
                afterKeyDown?.Invoke();
            }
            finally { while (held.TryPop(out var part)) keybd_event((byte)part, 0, 2, 0); }
            await Task.Delay(50);
        }
        void Send(string keys)
        {
            if (Native.GetForegroundWindow() != form.Handle)
                throw new InvalidOperationException("The shortcut fixture must own keyboard input.");
            SendKeys.SendWait(keys);
        }
        await ClickPreferenceAsync(form, view.ChatKey);
        check("Clicking Record suspends the registered overlay shortcuts", Equals(view.ChatKey.Content, "Press shortcut…") &&
            !IsRegistered(saved.AttachHotkey) && !IsRegistered(saved.RegionHotkey));
        var actions = new List<int>();
        void Fired(int id, IntPtr window) => actions.Add(id);
        run.Overlay!.Shortcuts.Pressed += Fired;
        try
        {
            await Chord(view.ChatKey, Keys.A, modifiers: []);
            check("A letter alone keeps recording and explains the valid chords", view.ShortcutMessage.Text.Contains("at least one") &&
                store.Load().ChatHotkey == saved.ChatHotkey);
            Send("{ESC}");
            check("Escape cancels recording and restores the original native set", !view.ShortcutFeedback.IsVisible &&
                Equals(view.ChatKey.Content, saved.ChatHotkey.DisplayName) && IsRegistered(saved.RegionHotkey));
            view.AttachKey.BringIntoView();
            view.UpdateLayout();
            check("Keyboard focus reaches the Attach shortcut button", view.AttachKey.Focus() && view.AttachKey.IsKeyboardFocused);
            Send("{ENTER}");
            await Task.Delay(60);
            check("Enter starts recording on the focused button", Equals(view.AttachKey.Content, "Press shortcut…"));
            await Chord(view.AttachKey, Keys.F15, afterFirstModifier: () =>
            {
                check("Held modifiers appear before a main key is pressed", Equals(view.AttachKey.Content, "Ctrl+…"));
                Capture(view, directory, "shortcut-recording");
            });
            check("An internal conflict asks for a swap without writing either shortcut",
                view.SwapShortcut.IsVisible && view.ShortcutMessage.Text.Contains("Toggle chat") &&
                store.Load().AttachHotkey == saved.AttachHotkey && store.Load().ChatHotkey == saved.ChatHotkey &&
                IsRegistered(saved.AttachHotkey));
            Capture(view, directory, "shortcut-conflict");
            Send("{ESC}");
            check("Declining a swap preserves both shortcuts", !view.SwapShortcut.IsVisible && store.Load().AttachHotkey == saved.AttachHotkey);
            await ClickPreferenceAsync(form, view.AttachKey);
            await Chord(view.AttachKey, Keys.F15);
            await ClickPreferenceAsync(form, view.SwapShortcut);
            check("One explicit swap persists both shortcuts and updates the two buttons",
                store.Load().ChatHotkey == saved.AttachHotkey && store.Load().AttachHotkey == saved.ChatHotkey &&
                Equals(view.ChatKey.Content, saved.AttachHotkey.DisplayName) && Equals(view.AttachKey.Content, saved.ChatHotkey.DisplayName));
            await ClickPreferenceAsync(form, view.CaptureKey);
            await ClickPreferenceAsync(form, view.Fox);
            check("Clicking outside cancels capture from a third button", !view.ShortcutFeedback.IsVisible && IsRegistered(saved.ScreenshotHotkey));
            await ClickPreferenceAsync(form, view.RegionKey);
            view.MemoryTab.IsSelected = true;
            check("Leaving Overlay restores registration without changing the region shortcut", IsRegistered(saved.RegionHotkey) &&
                store.Load().RegionHotkey == saved.RegionHotkey);
            view.OverlayTab.IsSelected = true;
            await ClickPreferenceAsync(form, view.RegionKey);
            run.Window.Activate();
            await Until(() => Native.GetForegroundWindow() == run.Window.Handle);
            check("Leaving Preferences cancels recording and restores the region shortcut",
                !view.ShortcutFeedback.IsVisible && IsRegistered(saved.RegionHotkey));
            form.Activate();
            await Until(() => Native.GetForegroundWindow() == form.Handle);

            var occupied = new HotkeySpec(7, (int)Keys.F20);
            using (var otherWindow = new OverlayHotkeys())
            {
                await ClickPreferenceAsync(form, view.ChatKey);
                await Chord(view.ChatKey, Keys.F20, afterKeyDown: () =>
                    check("A second fixture window owns the candidate before key release", otherWindow.Configure(true, occupied, new(7, (int)Keys.F21), new(7, (int)Keys.F22), new(7, (int)Keys.F23)) == null));
                check("Windows registration failure leaves the prior file and all bindings active",
                    view.ShortcutMessage.Text.Contains("Cannot register") && store.Load().ChatHotkey == saved.AttachHotkey &&
                    IsRegistered(saved.AttachHotkey) && IsRegistered(saved.ChatHotkey) && IsRegistered(saved.ScreenshotHotkey) && IsRegistered(saved.RegionHotkey));
                await ClickPreferenceAsync(form, view.ChatKey);
                await Chord(view.ChatKey, Keys.F20);
                check("A shortcut intercepted by another window is reported and the saved binding becomes active again",
                    view.ShortcutMessage.Text.Contains("did not receive " + occupied.DisplayName) &&
                    IsRegistered(saved.AttachHotkey) && store.Load().ChatHotkey == saved.AttachHotkey);
            }
            var blockedWrite = Path.Combine(store.DataDirectory, "settings.json.tmp");
            Directory.CreateDirectory(blockedWrite);
            try
            {
                await ClickPreferenceAsync(form, view.ChatKey);
                await Chord(view.ChatKey, Keys.F20);
                check("A settings write failure releases the candidate and restores the old binding",
                    view.ShortcutMessage.Text.Contains("Could not save") && !IsRegistered(occupied) &&
                    IsRegistered(saved.AttachHotkey) && store.Load().ChatHotkey == saved.AttachHotkey);
            }
            finally { Directory.Delete(blockedWrite); }
            run.Controller.SaveOverlayEnabled(false);
            await ClickPreferenceAsync(form, view.ChatKey);
            await Chord(view.ChatKey, Keys.D7);
            check("Digits display as keyboard labels and persist as virtual keys", Equals(view.ChatKey.Content, "Ctrl+Alt+Shift+7") &&
                store.Load().ChatHotkey.Key == (int)Keys.D7);
            var digit = store.Load().ChatHotkey;
            check("Recording while the overlay is off keeps the saved shortcut inactive", !IsRegistered(digit) && !store.Load().OverlayEnabled);
            run.Controller.SaveOverlayEnabled(true);
            check("Re-enabling the overlay registers the shortcut saved while it was off", IsRegistered(digit));
            await ClickPreferenceAsync(form, view.ChatKey);
            await Chord(view.ChatKey, Keys.G, modifiers: [Keys.ControlKey, Keys.ShiftKey]);
            await Until(() => store.Load().ChatHotkey == new HotkeySpec(6, (int)Keys.G));
            check("A physical keyboard chord saves on release without firing an overlay action",
                Equals(view.ChatKey.Content, "Ctrl+Shift+G") && IsRegistered(store.Load().ChatHotkey) && actions.Count == 0);
        }
        finally { run.Overlay.Shortcuts.Pressed -= Fired; }
    }
}
