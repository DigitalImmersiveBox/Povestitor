using System.Windows;
using System.Windows.Media;

namespace Povestitor;

/// <summary>The LCD's level meter: a row of segments lit up to the level, the top two in the hot colour.</summary>
public sealed class LevelMeter : FrameworkElement
{
    private const double Segment = 4, Gap = 2;
    private int _lit;

    public Brush Lit { get; set; } = Brushes.LightGreen;
    public Brush Hot { get; set; } = Brushes.Orange;
    public Brush Off { get; set; } = Brushes.DimGray;

    /// <summary>0 (silent) to 1 (loudest); redraws only when the number of lit segments changes.</summary>
    public double Level
    {
        get => (double)_lit / Math.Max(1, Segments);
        set
        {
            var lit = (int)Math.Round(Math.Clamp(value, 0, 1) * Segments);
            if (lit == _lit) return;
            _lit = lit;
            InvalidateVisual();
        }
    }

    private int Segments => Math.Max(0, (int)((ActualWidth + Gap) / (Segment + Gap)));

    // As wide as it is allowed (MaxWidth), or narrower when the counter needs the room.
    protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 0 : available.Width, 0);

    protected override void OnRender(DrawingContext dc)
    {
        var count = Segments;
        for (var i = 0; i < count; i++)
            dc.DrawRectangle(i >= _lit ? Off : i >= count - 2 ? Hot : Lit, null, new Rect(i * (Segment + Gap), 0, Segment, ActualHeight));
    }
}
