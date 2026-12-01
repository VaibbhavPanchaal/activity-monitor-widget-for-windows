using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LiquidActivityMonitor.App.Controls;

/// <summary>
/// Lightweight 32-point sparkline matching the macOS SparklineView.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush),
        typeof(Brush),
        typeof(SparklineControl),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush StrokeBrush
    {
        get => (Brush)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        IReadOnlyList<double>? vals = Values;
        if (vals is null || vals.Count < 2 || ActualWidth <= 2 || ActualHeight <= 2)
        {
            return;
        }

        double w = ActualWidth;
        double h = ActualHeight;
        double step = w / (vals.Count - 1);

        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            for (int i = 0; i < vals.Count; i++)
            {
                double v = double.IsFinite(vals[i]) ? Math.Clamp(vals[i], 0.0, 100.0) : 0.0;
                double x = i * step;
                double y = h - Math.Max(2.0, Math.Min(h - 2.0, (v / 100.0) * (h - 4.0) + 2.0));
                var pt = new Point(x, y);
                if (i == 0)
                {
                    ctx.BeginFigure(pt, isFilled: false, isClosed: false);
                }
                else
                {
                    ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                }
            }
        }

        geo.Freeze();
        var pen = new Pen(StrokeBrush, 2.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
