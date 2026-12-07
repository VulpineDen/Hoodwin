using System.Windows.Controls;
using System.Windows.Input;

namespace Hoodwin.Desktop;

internal sealed class PreferencesTabItem : TabItem
{
    protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus == this && !e.Handled)
        {
            // Select the page and let the incoming focus land on its header.
            // TabItem's default handler can redirect this same request into the page.
            SetCurrentValue(IsSelectedProperty, true);
            return;
        }
        base.OnPreviewGotKeyboardFocus(e);
    }
}
