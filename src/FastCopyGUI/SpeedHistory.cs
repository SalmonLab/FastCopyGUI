using System.Windows;
using System.Windows.Media;
using Transfer;

namespace FastCopyGUI;

/// <summary>A lightweight, per-job speed history sampled on the UI refresh timer.</summary>
public sealed class SpeedHistory : FrameworkElement
{
    private const double HistorySeconds = 30;
    private readonly Queue<(double Time, double Value)> samples = new();
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromRgb(220, 230, 247)), 1);
    private static readonly Pen LinePen = new(new SolidColorBrush(Color.FromRgb(42, 102, 217)), 1.6);
    private static readonly Brush Fill = new LinearGradientBrush(Color.FromArgb(94, 76, 143, 246),
        Color.FromArgb(10, 76, 143, 246), 90);
    private double previous;
    private long before;
    private bool bytes;

    internal void Reset()
    {
        samples.Clear();
        previous = 0;
        before = 0;
        bytes = false;
        InvalidateVisual();
    }

    internal string? Sample(Snapshot state)
    {
        if (state.Paused) return null;
        bool measureBytes = state.WeighBytes && state.FoundBytes > 0;
        long amount = measureBytes ? state.Transferred : state.Processed;
        double time = state.Elapsed.TotalSeconds;
        if (bytes != measureBytes)
        {
            Reset();
            bytes = measureBytes;
        }
        if (time - previous < 0.5) return null;
        double rate = Math.Max(0, amount - before) / (time - previous);
        samples.Enqueue((time, rate));
        while (samples.Peek().Time < time - HistorySeconds) samples.Dequeue();
        previous = time;
        before = amount;
        InvalidateVisual();
        return measureBytes ? $"{PathRow.Size(rate)}/秒" : $"{rate:N1} 件/秒";
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - 2;
        if (w <= 1 || h <= 1) return;
        for (int y = 0; y <= 2; y++)
            dc.DrawLine(GridPen, new Point(0, 1 + y * h / 2), new Point(w, 1 + y * h / 2));
        if (samples.Count == 0) return;
        double max = Math.Max(1, samples.Max(p => p.Value) * 1.1);
        double start = Math.Max(0, previous - HistorySeconds);
        double span = Math.Min(HistorySeconds, Math.Max(5, previous));
        Point At((double Time, double Value) point) =>
            new((point.Time - start) * w / span, 1 + h * (1 - point.Value / max));
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var trace = line.Open())
        using (var area = fill.Open())
        {
            Point first = At(samples.Peek());
            trace.BeginFigure(new Point(0, first.Y), false, false);
            area.BeginFigure(new Point(0, h + 1), true, true);
            area.LineTo(new Point(0, first.Y), false, false);
            Point last = first;
            foreach (var point in samples)
            {
                last = At(point);
                area.LineTo(last, false, false);
                trace.LineTo(last, true, true);
            }
            area.LineTo(new Point(last.X, h + 1), false, false);
        }
        dc.DrawGeometry(Fill, null, fill);
        dc.DrawGeometry(null, LinePen, line);
    }
}
