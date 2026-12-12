using System.Windows.Input;
using ScrollViewer = System.Windows.Controls.ScrollViewer;

internal static class HistoryNavigationFixture
{
    internal static void ReadTurn(this ChatHistoryView history, ChatTurn turn)
    {
        var scroll = MemorySelfTest.Visuals(history).OfType<ScrollViewer>().First();
        // Suspend following through the same wheel event used by the player. When
        // older turns are needed, each gesture at the boundary requests one page.
        void Wheel(int delta) => history.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) {
            RoutedEvent = Mouse.PreviewMouseWheelEvent
        });
        Wheel(-120);
        while (!history.Items.Contains(turn)) {
            int before = history.Items.Count;
            scroll.ScrollToTop();
            history.UpdateLayout();
            Wheel(120);
            history.UpdateLayout();
            if (history.Items.Count == before && !history.Items.Contains(turn))
                throw new InvalidOperationException("The history did not load an older page at the scroll boundary.");
        }
        history.ScrollIntoView(turn);
    }
}
