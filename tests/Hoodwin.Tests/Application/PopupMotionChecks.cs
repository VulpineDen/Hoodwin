using System.Windows.Media;
using System.Windows.Media.Imaging;
using W = System.Windows;

internal static class PopupMotionChecks
{
    record Frame(int Top, int Bottom, int[] Ink, double HeadingCenter);

    internal static async Task RunAsync(string directory, Action<string, bool> check)
    {
        using var buffer = new HistoryBuffer(Path.Combine(directory, "motion-buffer"));
        var popup = new ResponseToast { Animate = false };
        var turn = new ChatTurn("motion", "synthetic", "Question") {
            Response = string.Join(" ", Enumerable.Repeat("WARM RIVER", 10)), ResponseMarkdown = true
        };
        buffer.Add(turn);
        try {
            var available = popup.FitIn(new Rectangle(100, 100, 760, 600), ResponsePopupPosition.BottomCenter);
            void Present() => popup.Present(turn, !turn.Complete, "F9", available.Width, available.Height, AgentIdentity.Fallback, buffer);
            Present(); popup.ShowPlaced(popup.ApplyPlacement);
            var text = MemorySelfTest.Visuals(popup).OfType<RichResponseText>().Single();
            await MarkdownSelfTest.Ready(text);
            await Task.Delay(100);
            popup.UpdateLayout();
            var origin = text.TranslatePoint(new W.Point(), popup);
            Frame Capture()
            {
                popup.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)popup.ActualWidth, (int)popup.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(popup);
                int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                var ink = new int[height];
                int headingPixels = 0, headingY = 0;
                for (int y = 0; y < (int)origin.Y; y++)
                    for (int x = (int)origin.X; x < width - origin.X; x++)
                        if (pixels[(y * width + x) * 4 + 2] > 170) { headingPixels++; headingY += y; }
                for (int y = (int)origin.Y; y < Math.Min(height, origin.Y + text.ActualHeight); y++)
                    for (int x = (int)origin.X; x < Math.Min(width, origin.X + text.ActualWidth); x++)
                        if (pixels[(y * width + x) * 4 + 2] > 170) ink[y]++;
                var edge = Enumerable.Range(0, height).Where(y => pixels[(y * width + width / 2) * 4 + 3] > 120);
                return new Frame(edge.First(), edge.Last(), ink, (double)headingY / headingPixels);
            }
            var rest = Capture();
            static List<(int Start, int End)> FindBands(Frame frame)
            {
                var result = new List<(int Start, int End)>();
                for (int y = 0; y < frame.Ink.Length; y++) {
                    if (frame.Ink[y] == 0) continue;
                    int start = y;
                    while (y + 1 < frame.Ink.Length && frame.Ink[y + 1] > 0) y++;
                    result.Add((start, y));
                }
                return result;
            }
            var bands = FindBands(rest);
            check("rendered motion fixture contains several wrapped lines in one paragraph", bands.Count >= 3);
            if (bands.Count < 3) return;
            double Center(Frame frame, (int Start, int End) band)
            {
                var rows = Enumerable.Range(band.Start - 3, band.End - band.Start + 7);
                double count = rows.Sum(y => frame.Ink[y]);
                return count == 0 ? double.NaN : rows.Sum(y => y * frame.Ink[y]) / count;
            }
            async Task<List<Frame>> Sample(int milliseconds)
            {
                var frames = new List<Frame>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                do { frames.Add(Capture()); await Task.Delay(15); } while (clock.ElapsedMilliseconds < milliseconds);
                return frames;
            }
            double Travel(List<Frame> frames, (int Start, int End) band) =>
                frames.Max(f => Center(f, band)) - frames.Min(f => Center(f, band));
            static bool HeadingFollowsEdge(List<Frame> frames) =>
                frames.Max(f => f.HeadingCenter) - frames.Min(f => f.HeadingCenter) > 0.6 &&
                frames.Max(f => f.HeadingCenter - f.Top) - frames.Min(f => f.HeadingCenter - f.Top) <= 1.2;
            var initialBottom = Native.WindowBounds(popup.Handle)!.Value.Bottom;
            popup.Animate = true;
            var streaming = await Sample(1100);
            check("receiving response heading hops in sync with the top edge", HeadingFollowsEdge(streaming));
            check("the upper edge and every finished wrapped line hop while the active line holds its baseline",
                streaming.Max(f => f.Top) > streaming.Min(f => f.Top) && bands.SkipLast(1).All(b => Travel(streaming, b) > 0.6) &&
                streaming.All(f => Math.Abs(Center(f, bands[^1]) - Center(rest, bands[^1])) < 0.4));
            check("streaming hops keep both bottom edges at rest", streaming.All(f => f.Bottom == rest.Bottom) &&
                Native.WindowBounds(popup.Handle)?.Bottom == initialBottom);
            var formerTail = bands[^1];
            turn.Response += "\n\nFRESH WORDS";
            Present();
            await MarkdownSelfTest.Ready(text);
            await Task.Delay(80);
            var grown = await Sample(1100);
            popup.Animate = false;
            rest = Capture();
            bands = FindBands(rest);
            check("a newly streamed line stays still as the previous active line joins the hops",
                bands[^1].Start > formerTail.End && Travel(grown, formerTail) > 0.6 &&
                grown.All(f => Math.Abs(Center(f, bands[^1]) - Center(rest, bands[^1])) < 0.4));
            popup.Animate = true;
            var native = Native.WindowBounds(popup.Handle);
            turn.Complete = true; Present();
            var completed = await Sample(1000);
            var later = await Sample(1000);
            check("response complete heading keeps hopping with the top edge", HeadingFollowsEdge(completed) && HeadingFollowsEdge(later));
            string TravelByLine(List<Frame> frames) => string.Join(", ", bands.Select(b => Travel(frames, b).ToString("F2")));
            check($"every response line keeps hopping after completion (travel in two samples: {TravelByLine(completed)} / {TravelByLine(later)})",
                bands.All(b => Travel(completed, b) > 0.6 && Travel(later, b) > 0.6));
            check("painted bottom edge and native frame stay fixed throughout the hops",
                grown.Concat(completed).Concat(later).All(f => f.Bottom == rest.Bottom) && Native.WindowBounds(popup.Handle) == native &&
                native?.Bottom == initialBottom);
            popup.Animate = false;
            var disabled = await Sample(800);
            check("disabling motion restores the static outline and all original text",
                disabled.All(f => f.Top == rest.Top && f.Ink.SequenceEqual(rest.Ink) && f.HeadingCenter == disabled[0].HeadingCenter));
            popup.Animate = true;
            popup.Hide();
            var background = MemorySelfTest.Visuals(popup).OfType<System.Windows.Controls.Border>()
                .First(b => b.RenderTransform is ScaleTransform);
            check("hiding releases the repeating edge animation", !background.RenderTransform.HasAnimatedProperties);
        } finally { popup.Close(); }
    }
}
