using System.Numerics;
using System.Text.Json;
using AI.Charts;
using AI.Charts.Avalonia;
using AI.DataStructs.WithComplexElements;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SkiaSharp;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Desktop;

/// <summary>
/// График AIF с прокруткой: колесо — масштаб вокруг курсора (с Shift — только по X, с Ctrl — только по Y), перетаскивание —
/// сдвиг, двойной щелчок — исходный вид. Меняется только видимый диапазон осей, данные не пересчитываются.
/// </summary>
public sealed class InteractiveChart : ChartViewControl
{
    private Point? _drag;

    public InteractiveChart()
    {
        DoubleTapped += (_, _) => Reset();
        ToolTip.SetTip(this, "Колесо — масштаб (Shift — по оси X, Ctrl — по оси Y), перетаскивание — сдвиг, двойной щелчок — исходный вид");
    }

    public void Reset()
    {
        Chart?.AutoScale();
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (Chart is not ChartView c || Bounds.Width <= 0)
        {
            return;
        }

        Point p = e.GetPosition(this);
        double k = e.Delta.Y > 0 ? 0.8 : 1.25;
        double fx = Math.Clamp(p.X / Bounds.Width, 0, 1), fy = 1 - Math.Clamp(p.Y / Bounds.Height, 0, 1);
        bool onlyX = e.KeyModifiers.HasFlag(KeyModifiers.Shift), onlyY = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        (double x0, double x1) = onlyY ? (c.AxisXMin, c.AxisXMax) : Zoom(c.AxisXMin, c.AxisXMax, fx, k);
        (double y0, double y1) = onlyX ? (c.AxisYMin, c.AxisYMax) : Zoom(c.AxisYMin, c.AxisYMax, fy, k);
        c.SetAxisRange(x0, x1, y0, y1);
        InvalidateVisual();
        e.Handled = true;
    }

    private static (double, double) Zoom(double a, double b, double at, double k)
    {
        double center = a + (b - a) * at;
        return (center - (center - a) * k, center + (b - center) * k);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _drag = e.GetPosition(this);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_drag is not Point start || Chart is not ChartView c || Bounds.Width <= 0)
        {
            return;
        }

        Point p = e.GetPosition(this);
        double dx = (p.X - start.X) / Bounds.Width * (c.AxisXMax - c.AxisXMin);
        double dy = (p.Y - start.Y) / Bounds.Height * (c.AxisYMax - c.AxisYMin);
        c.SetAxisRange(c.AxisXMin - dx, c.AxisXMax - dx, c.AxisYMin + dy, c.AxisYMax + dy);
        _drag = p;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _drag = null;
        e.Pointer.Capture(null);
    }
}

/// <summary>
/// Построение графиков AI.Charts по ответам сервера. Данные берутся из JSON как есть, без пересчета.
/// </summary>
internal static class Plots
{
    public static readonly SKColor Blue = new(0x1f, 0x5f, 0xbf);
    public static readonly SKColor Red = new(0xc0, 0x39, 0x2b);
    public static readonly SKColor Green = new(0x2e, 0x8b, 0x57);
    public static readonly SKColor Orange = new(0xe6, 0x7e, 0x22);

    public static double[] D(JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetDouble())];

    public static ChartViewControl Control() => new InteractiveChart { MinHeight = 200, Margin = new Thickness(4) };

    public static void Lines(ChartViewControl target, string title, string x, string y, params (string Name, double[] X, double[] Y, SKColor Color)[] series)
    {
        var chart = new ChartView { ChartName = title, LabelX = x, LabelY = y };
        foreach ((string name, double[] xs, double[] ys, SKColor color) in series)
        {
            if (xs.Length > 0)
            {
                chart.AddPlot(new Vector(xs), new Vector(ys), name, color, 2);
            }
        }

        chart.AutoScale();
        target.Chart = chart;
        target.InvalidateVisual();
    }

    /// <summary>Точки (серии из одной точки и меньше рисуются маркерами), последняя серия из двух точек — линия.</summary>
    public static void Scatter(ChartViewControl target, string title, string x, string y, params (string Name, double[] X, double[] Y, SKColor Color)[] series)
    {
        var chart = new ChartView { ChartName = title, LabelX = x, LabelY = y };
        foreach ((string name, double[] xs, double[] ys, SKColor color) in series)
        {
            if (xs.Length == 0)
            {
                continue;
            }

            if (name.StartsWith("требование", StringComparison.Ordinal))
            {
                chart.AddPlot(new Vector(xs), new Vector(ys), name, color, 1);
            }
            else
            {
                chart.AddScatterMark6(new Vector(xs), new Vector(ys), name, color);
            }
        }

        chart.AutoScale();
        target.Chart = chart;
        target.InvalidateVisual();
    }

    /// <summary>Нули и полюсы на плоскости z с единичной окружностью (полюсы зеленым, нули синим).</summary>
    public static void ZeroPole(ChartViewControl target, JsonElement zeros, JsonElement poles) => ZeroPole(target, zeros, poles, null, null);

    /// <summary>Нули и полюсы double и (если заданы) после квантования Q16: нули Q16 оранжевым, полюсы Q16 красным.</summary>
    public static void ZeroPole(ChartViewControl target, JsonElement zeros, JsonElement poles, JsonElement? zerosQ, JsonElement? polesQ)
    {
        var chart = new ChartView();
        chart.ScatterComplexPlaneWithRing1(Complex(poles), zerosQ == null ? "Нули (синие) и полюсы (зеленые)" : "Нули и полюсы: double и Q16", "Re z", "Im z");
        Add(chart, Complex(zeros), "нули", Blue);
        if (zerosQ is JsonElement zq && polesQ is JsonElement pq)
        {
            Add(chart, Complex(zq), "нули Q16", Orange);
            Add(chart, Complex(pq), "полюсы Q16", Red);
        }

        chart.AutoScale();
        target.Chart = chart;
        target.InvalidateVisual();
    }

    private static void Add(ChartView chart, ComplexVector z, string name, SKColor color)
    {
        if (z.Count > 0)
        {
            chart.AddScatterMark6(z.RealVector, z.ImaginaryVector, name, color);
        }
    }

    private static ComplexVector Complex(JsonElement pairs) =>
        new([.. pairs.EnumerateArray().Select(p => new Complex(p[0].GetDouble(), p[1].GetDouble()))]);
}
