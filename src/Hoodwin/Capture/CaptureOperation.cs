// One foreground capture, including the optional selection on its original source.
internal sealed class CaptureOperation(AttachedWindow target, IGameProcesses processes, Func<bool> scopeIsCurrent,
    int maxImageBytes = ImageSelection.MaxBytes, bool compress = true)
{
    public RegionSelection? Selector { get; private set; }
    public bool Canceled { get; private set; }
    bool Current => !Canceled && scopeIsCurrent() && target.Valid(processes);

    public void Cancel()
    {
        Canceled = true;
        Selector?.Cancel();
    }

    public void CheckSelection()
    {
        if (Selector is { } selector && (!Current || Native.IsIconic(target.Handle) ||
            !Native.IsWindowVisible(target.Handle) || Native.ClientBounds(target.Handle) != selector.CaptureBounds ||
            Native.GetForegroundWindow() != selector.Handle)) Cancel();
    }

    public async Task<ScreenshotDraft?> CaptureAsync(Func<AttachedWindow, IGameProcesses, ScreenshotSource> capture,
        string chat, bool region, bool correction, int dimming, CaptureDiagnostics diagnostic)
    {
        if (!Current) return null;
        var bounds = Native.ClientBounds(target.Handle) ?? throw UiMessage.Resource("GameUnavailable").AsException(text => new IOException(text));
        var source = await Task.Run(() => capture(target, processes));
        if (!Current) return null;
        var image = await Task.Run(() => source.Render(correction, selection: region, maxBytes: maxImageBytes, compress: compress));
        if (!Current || Native.GetForegroundWindow() != target.Handle || Native.ClientBounds(target.Handle) != bounds) return null;
        diagnostic.Record("capture-succeeded");

        if (region)
        {
            var selector = new RegionSelection(image, bounds, dimming);
            selector.Closed += (_, _) =>
            {
                if (selector.ReturnFocus && target.Valid(processes) && Native.IsWindowVisible(target.Handle) &&
                    !Native.IsIconic(target.Handle)) Native.SetForegroundWindow(target.Handle);
            };
            Rectangle? selected;
            Selector = selector;
            try
            {
                selector.Open();
                selected = await selector.Result;
            }
            finally
            {
                Selector = null;
            }
            if (selected is not { } crop || !Current || Native.ClientBounds(target.Handle) != bounds) return null;
            source = await Task.Run(() => source.Crop(crop));
            if (!Current) return null;
            image = await Task.Run(() => source.Render(correction, maxBytes: maxImageBytes, compress: compress));
            if (!Current || Native.ClientBounds(target.Handle) != bounds) return null;
        }
        return new ScreenshotDraft(image, chat, target, source, correction);
    }
}
