using System.Numerics;
using System.Text.Json;
using AI.Charts;
using AI.Charts.Avalonia;
using AI.DataStructs.WithComplexElements;
using SkiaSharp;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Desktop;

/// <summary>
/// Построение графиков AI.Charts по ответам сервера. Данные берутся из JSON как есть, без пересчета.
/// </summary>
internal static class Plots
{
    public static readonly SKColor Blue = new(0x1f, 0x5f, 0xbf);
    public static readonly SKColor Red = new(0xc0, 0x39, 0x2b);
    public static readonly SKColor Green = new(0x2e, 0x8b, 0x57);

    public static double[] D(JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetDouble())];

    public static ChartViewControl Control() => new() { MinHeight = 200, Margin = new Avalonia.Thickness(4) };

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

    /// <summary>Нули и полюсы на плоскости z с единичной окружностью (полюсы зеленым, нули синим).</summary>
    public static void ZeroPole(ChartViewControl target, JsonElement zeros, JsonElement poles)
    {
        var chart = new ChartView();
        chart.ScatterComplexPlaneWithRing1(Complex(poles), "Нули (синие) и полюсы (зеленые)", "Re z", "Im z");
        ComplexVector z = Complex(zeros);
        if (z.Count > 0)
        {
            chart.AddScatterMark6(z.RealVector, z.ImaginaryVector, "нули", Blue);
        }

        chart.AutoScale();
        target.Chart = chart;
        target.InvalidateVisual();
    }

    private static ComplexVector Complex(JsonElement pairs) =>
        new([.. pairs.EnumerateArray().Select(p => new Complex(p[0].GetDouble(), p[1].GetDouble()))]);
}
