using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace Taletape;

/// <summary>The book's waveform drawn along the tape: what has played in tape orange, what is to come in grey, and a ribbon at each bookmark.</summary>
public sealed class TapeWave : FrameworkElement
{
    private byte[]? _peaks;
    private double _perSecond = 2, _start, _end = 1, _position;

    public Brush Played { get; set; } = Brushes.Orange;
    public Brush Ahead { get; set; } = Brushes.Gray;
    public Brush Mark { get; set; } = Brushes.LightGreen;
    public Brush MarkEdge { get; set; } = Brushes.Black;

    // A bookmark's ribbon: 10 wide, 15 tall, notched at the bottom; drawn with its top on the tape's top edge.
    private static readonly Geometry Ribbon = Geometry.Parse("M-5,0 L5,0 L5,15 L0,11 L-5,15 Z");

    private IReadOnlyList<Bookmark>? _marks;

    /// <summary>The book's bookmarks; the tape redraws when one is added or deleted.</summary>
    public IReadOnlyList<Bookmark>? Marks
    {
        get => _marks;
        set
        {
            if (_marks is INotifyCollectionChanged old) old.CollectionChanged -= MarksChanged;
            _marks = value;
            if (_marks is INotifyCollectionChanged now) now.CollectionChanged += MarksChanged;
            InvalidateVisual();
        }
    }

    private void MarksChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    public void SetPeaks(byte[]? peaks, double perSecond)
    {
        _peaks = peaks;
        _perSecond = perSecond;
        InvalidateVisual();
    }

    public bool HasPeaks => _peaks != null;

    /// <summary>The part of the book the tape shows (a chapter or the whole book) and where the head is, in seconds.</summary>
    public void Show(double start, double end, double position)
    {
        if (Math.Abs(start - _start) < 0.01 && Math.Abs(end - _end) < 0.01 && Math.Abs(position - _position) < (end - start) / Math.Max(1, ActualWidth) / 2) return;
        _start = start;
        _end = Math.Max(start + 0.1, end);
        _position = position;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_peaks == null || ActualWidth < 4) return;
        const double bar = 3, gap = 1;
        var count = (int)(ActualWidth / (bar + gap));
        var middle = ActualHeight / 2;
        var span = (_end - _start) / count;

        // Each bar is the average level of its stretch of time; the contrast is stretched to what is on screen,
        // so a chapter shows its quiet passages and pauses rather than a wall of peaks.
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            var from = Math.Max(0, (int)((_start + i * span) * _perSecond));
            var to = Math.Min(_peaks.Length, Math.Max(from + 1, (int)((_start + (i + 1) * span) * _perSecond)));
            double sum = 0;
            for (var k = from; k < to; k++) sum += _peaks[k];
            values[i] = to > from ? sum / (to - from) : 0;
        }
        var sorted = values.OrderBy(v => v).ToArray();
        var low = sorted[count / 10];
        var high = Math.Max(low + 1, sorted[^1]);
        for (var i = 0; i < count; i++)
        {
            var level = values[i] <= 0 ? 0 : 0.12 + 0.88 * Math.Clamp((values[i] - low) / (high - low), 0, 1);
            var height = Math.Max(1.5, level * (ActualHeight - 2));
            var x = i * (bar + gap);
            var played = _start + (i + 0.5) * span <= _position;
            dc.DrawRoundedRectangle(played ? Played : Ahead, null, new Rect(x, middle - height / 2, bar, height), 1, 1);
        }

        if (_marks == null) return;
        var edge = new Pen(MarkEdge, 1.5);
        foreach (var mark in _marks)
        {
            if (mark.Position < _start || mark.Position > _end) continue;
            var at = Math.Round((mark.Position - _start) / (_end - _start) * ActualWidth);
            dc.PushTransform(new TranslateTransform(at, 0.5));
            dc.DrawGeometry(Mark, edge, Ribbon);
            dc.Pop();
        }
    }
}
