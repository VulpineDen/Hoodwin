// One foreground capture, including the optional selection on its original source.
internal sealed class CaptureOperation(AttachedWindow target, IGameProcesses processes, Func<bool> scopeIsCurrent,
    int maxImageBytes = ImageSelection.MaxBytes, bool compress = true)
{
    ScreenshotGeometry? selectionGeometry;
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
            !Native.IsWindowVisible(target.Handle) || ScreenshotCapture.ReadGeometry(target.Handle) != selectionGeometry ||
            Native.GetForegroundWindow() != selector.Handle)) Cancel();
    }

    public async Task<ScreenshotDraft?> CaptureAsync(Func<AttachedWindow, IGameProcesses, ScreenshotSource>? capture,
        string chat, bool region, bool correction, int dimming, bool windowCapture, CaptureDiagnostics diagnostic)
    {
        if (!Current) return null;
        var geometry = ScreenshotCapture.ReadGeometry(target.Handle)
            ?? throw UiMessage.Resource("GameUnavailable").AsException(text => new IOException(text));
        var sourceBounds = windowCapture ? geometry.Client : geometry.Visible;
        var trace = new List<(string Phase, IntPtr Blocker, Rectangle? Bounds)>();
        ScreenshotSource source;
        try {
            source = await Task.Run(() =>
                capture?.Invoke(target, processes) ??
                ScreenshotCapture.CaptureSource(target, processes, geometry, windowCapture,
                    (phase, blocker, bounds) => trace.Add((phase, blocker, bounds))));
        } finally {
            foreach (var entry in trace) diagnostic.Record(entry.Phase, entry.Blocker, entry.Bounds);
        }
        if (!Current) return null;
        var image = await Task.Run(() => {
            if (region && geometry.Visible != sourceBounds)
                source = source.Crop(geometry.VisibleInSource(sourceBounds));
            return source.Render(correction, selection: region, maxBytes: maxImageBytes, compress: compress);
        });
        if (!Current || Native.GetForegroundWindow() != target.Handle || ScreenshotCapture.ReadGeometry(target.Handle) != geometry) return null;
        if (capture != null) diagnostic.Record("capture-succeeded", client: sourceBounds);

        if (region)
        {
            var selector = new RegionSelection(image, geometry.Visible, dimming);
            selector.Closed += (_, _) =>
            {
                if (selector.ReturnFocus && target.Valid(processes) && Native.IsWindowVisible(target.Handle) &&
                    !Native.IsIconic(target.Handle)) Native.SetForegroundWindow(target.Handle);
            };
            Rectangle? selected;
            selectionGeometry = geometry;
            Selector = selector;
            try
            {
                selector.Open();
                selected = await selector.Result;
            }
            finally
            {
                Selector = null;
                selectionGeometry = null;
            }
            if (selected is not { } crop || !Current || ScreenshotCapture.ReadGeometry(target.Handle) != geometry) return null;
            source = await Task.Run(() => source.Crop(crop));
            if (!Current) return null;
            image = await Task.Run(() => source.Render(correction, maxBytes: maxImageBytes, compress: compress));
            if (!Current || ScreenshotCapture.ReadGeometry(target.Handle) != geometry) return null;
        }
        return new ScreenshotDraft(image, chat, target, source, correction);
    }
}
