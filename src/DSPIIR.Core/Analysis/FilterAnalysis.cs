using AI.BackEnds.DSP.NWaves.Utils;
using System.Numerics;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using DSPIIR.Core.Iir;
using DSPIIR.Core.Resampling;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Analysis;

/// <summary>Сетка частот для характеристик.</summary>
/// <param name="Points">Число точек (от 8 до 4096).</param>
/// <param name="FromHz">Нижняя частота, Гц.</param>
/// <param name="ToHz">Верхняя частота, Гц; по умолчанию половина частоты дискретизации.</param>
/// <param name="Logarithmic">Логарифмическая сетка (нужна FromHz &gt; 0).</param>
public sealed record FrequencyGrid(int Points = 512, double FromHz = 0, double? ToHz = null, bool Logarithmic = false)
{
    public Vector Build(double sampleRate)
    {
        double to = ToHz ?? (sampleRate / 2);
        if (Points < 8 || Points > 4096)
        {
            throw new SpecificationException($"Число точек {Points}: нужно от 8 до 4096.");
        }

        if (!(FromHz >= 0 && to > FromHz && to <= sampleRate / 2))
        {
            throw new SpecificationException($"Диапазон частот {FromHz}–{to} Гц: нужно 0 ≤ от < до ≤ {sampleRate / 2} Гц.");
        }

        if (Logarithmic && !(FromHz > 0))
        {
            throw new SpecificationException("Для логарифмической сетки нижняя частота должна быть больше нуля.");
        }

        double step = Points == 1 ? 0 : 1.0 / (Points - 1);
        return new Vector(Enumerable.Range(0, Points).Select(i => Logarithmic
            ? FromHz * Math.Pow(to / FromHz, i * step)
            : FromHz + ((to - FromHz) * i * step)));
    }
}

/// <summary>Результат анализа БИХ-фильтра.</summary>
public sealed record FilterAnalysisResult(string Origin, double SampleRate, int SectionCount, double[][] Sos,
    double[] Frequencies, double[] MagnitudeDb, double[] PhaseRad, double[] GroupDelaySamples,
    double[][] Zeros, double[][] Poles, bool Stable, double MaxPoleRadius,
    double[] Impulse, double[] Step, IirSpecCheck? Check, Operations OperationsPerSample, Operations OperationsPerSampleQ16,
    double MaxMagnitudeDb, double DcGainDb, double[] Magnitude, double[] PhaseUnwrappedDeg);

/// <summary>
/// Анализ БИХ-фильтра по звеньям: все величины считает <see cref="SecondOrderSections"/> AIF.
/// </summary>
public static class FilterAnalysis
{
    public static FilterAnalysisResult Analyze(ResolvedFilter f, FrequencyGrid grid, int responseLength)
    {
        if (responseLength < 1 || responseLength > 65536)
        {
            throw new SpecificationException($"Длина импульсной и переходной характеристик {responseLength}: нужно от 1 до 65536.");
        }

        SecondOrderSections s = f.Sections;
        Vector freq = grid.Build(f.SampleRate);
        Vector mag = s.MagnitudeDb(freq, f.SampleRate);
        Complex[] poles = [.. s.Poles];
        Complex[] zeros = [.. s.Zeros];

        var impulse = new Vector(responseLength);
        impulse[0] = 1;
        var step = new Vector(Enumerable.Repeat(1.0, responseLength));
        IirSpecificationReport? report = f.Specification == null ? null : s.Verify(f.Specification);

        return new FilterAnalysisResult(f.Origin, f.SampleRate, s.SectionCount, FilterSource.ToRows(s),
            [.. freq], QuantizationAnalysis.Clip(mag), [.. s.Phase(freq, f.SampleRate)], [.. s.GroupDelay(freq, f.SampleRate)],
            Pairs(zeros), Pairs(poles), s.IsStable, poles.Length == 0 ? 0 : poles.Max(p => p.Magnitude),
            [.. s.Filter(impulse)], [.. s.Filter(step)], Check(report),
            Operations.From(s.CreateFilter().OperationsPerOutput), Operations.From(s.CreateFilter(Arithmetic.Q16, Q16Options.Recommended).OperationsPerOutput),
            mag.Where(double.IsFinite).DefaultIfEmpty(double.NegativeInfinity).Max(), Math.Max(-400, 20 * Math.Log10(s.Response(0, f.SampleRate).Magnitude)),
            Linear(s, freq, f.SampleRate), [.. MathUtilsDSP.Unwrap([.. s.Phase(freq, f.SampleRate)]).Select(v => v * 180 / Math.PI)]);
    }

    /// <summary>Линейная АЧХ |H(f)| (коэффициент передачи в разах).</summary>
    internal static double[] Linear(SecondOrderSections s, Vector freq, double sampleRate) => [.. freq.Select(fr => s.Response(fr, sampleRate).Magnitude)];

    internal static double[][] Pairs(IEnumerable<Complex> c) => [.. c.Select(z => new[] { z.Real, z.Imaginary })];

    internal static IirSpecCheck? Check(IirSpecificationReport? r) =>
        r == null ? null : new IirSpecCheck(r.PassbandRippleDb, r.StopbandAttenuationDb, r.PassbandMet, r.StopbandMet, r.Satisfied);
}
