using System.Numerics;
using AI.DataStructs.Algebraic;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using DSPIIR.Core.Iir;
using DSPIIR.Core.Resampling;
using DSPIIR.Core.Signals;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Analysis;

/// <summary>Результат анализа квантования БИХ-фильтра.</summary>
/// <param name="QuantizedSos">Коэффициенты в целых Q-формата (для Q16: c·2¹⁶ с округлением по правилам).</param>
/// <param name="MaxCoefficientError">Наибольшая ошибка коэффициента после квантования.</param>
/// <param name="MaxPoleRadiusQuantized">Наибольший радиус полюса фильтра с квантованными коэффициентами.</param>
/// <param name="MaxResponseDeviationDb">Наибольшее отклонение АЧХ (на сетке, где АЧХ выше −100 дБ).</param>
/// <param name="CheckQuantized">Выполнение ТЗ фильтром с квантованными коэффициентами.</param>
/// <param name="OutputSnrDb">ОСШ квантования выхода (целочисленный фильтр против double) на тестовом сигнале.</param>
/// <param name="OutputNoiseVariance">D_N выхода.</param>
/// <param name="NotImplemented">Проверки, которых пока нет (нужно в AIF).</param>
public sealed record QuantizationResult(string Arithmetic, string Rules, int FractionBits, long[][] QuantizedSos, double MaxCoefficientError,
    bool StableQuantized, double MaxPoleRadius, double MaxPoleRadiusQuantized, double MaxResponseDeviationDb, double[] Frequencies,
    double[] MagnitudeDb, double[] MagnitudeDbQuantized, IirSpecCheck? Check, IirSpecCheck? CheckQuantized, string Signal,
    double? OutputSnrDb, double OutputNoiseVariance, double MaxAbsOutput, Operations OperationsPerSample, string[] NotImplemented,
    double[][] Zeros, double[][] Poles, double[][] ZerosQuantized, double[][] PolesQuantized, double[] Magnitude, double[] MagnitudeQuantized);

/// <summary>
/// Влияние квантования коэффициентов и целочисленной арифметики на БИХ-фильтр (звенья SOS, прямая форма I в Q16 AIF).
/// </summary>
public static class QuantizationAnalysis
{
    private static readonly string[] Missing =
    [
        "предельные циклы при нулевом входе: нет в AIF (нужно в AIF, п. 8)",
        "контроль переполнения промежуточных сумм в звеньях: нет в AIF (п. 8)",
    ];

    public static QuantizationResult Analyze(ResolvedFilter f, string? arithmetic, string? rules, FrequencyGrid grid, ToneSignal? signal,
        double noiseRms, double duration)
    {
        string a = (arithmetic ?? "q16").Trim().ToLowerInvariant();
        if (a is "q15" or "q31" or "float32" or "float")
        {
            throw new SpecificationException($"не реализовано: арифметика {a}. В AIF модель целочисленной арифметики есть только для Q16 " +
                "(нужно в AIF, п. 7: Q15, Q31, float32 как Arithmetic).");
        }

        if (a != "q16")
        {
            throw new SpecificationException($"Арифметика «{arithmetic}»: допустимо q16 (q15, q31, float32 пока не реализованы).");
        }

        Q16Options opt = ResamplerBuilder.Q16Rules(rules ?? "recommended");
        SecondOrderSections s = f.Sections;
        double[][] rows = FilterSource.ToRows(s);
        var raw = new long[rows.Length][];
        var q = new double[rows.Length, 6];
        double maxErr = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            raw[i] = new long[6];
            for (int j = 0; j < 6; j++)
            {
                Q16 c = Q16.FromDouble(rows[i][j], opt.Convert, saturate: true);
                raw[i][j] = c.Raw;
                q[i, j] = c.ToDouble();
                maxErr = Math.Max(maxErr, Math.Abs(q[i, j] - rows[i][j]));
            }
        }

        var sq = new SecondOrderSections(new Matrix(q));
        Vector freq = grid.Build(f.SampleRate);
        Vector md = s.MagnitudeDb(freq, f.SampleRate);
        Vector mq = sq.MagnitudeDb(freq, f.SampleRate);
        double dev = 0;
        for (int i = 0; i < freq.Count; i++)
        {
            if (md[i] > -100 && double.IsFinite(mq[i]))
            {
                dev = Math.Max(dev, Math.Abs(md[i] - mq[i]));
            }
        }

        Complex[] p = [.. s.Poles];
        Complex[] pq = [.. sq.Poles];

        // Выход: целочисленный фильтр (коэффициенты квантует сам SosFilter AIF) против double на одном сигнале.
        ToneSignal sig = signal ?? new ToneSignal("тоны 0,01; 0,05; 0,2 F_s", [0.01 * f.SampleRate, 0.05 * f.SampleRate, 0.2 * f.SampleRate], [0, 1, 2], 0.1);
        var x = new Vector(SignalFactory.Generate(sig, f.SampleRate, duration, noiseRms, seed: 1));
        Vector yd = s.CreateFilter().ProcessBlock(x);
        Vector yq = s.CreateFilter(Arithmetic.Q16, opt).ProcessBlock(x);

        return new QuantizationResult("q16", (rules ?? "recommended").Trim().ToLowerInvariant(), 16, raw, maxErr,
            pq.All(z => z.Magnitude < 1), p.Length == 0 ? 0 : p.Max(z => z.Magnitude), pq.Length == 0 ? 0 : pq.Max(z => z.Magnitude), dev,
            [.. freq], Clip(md), Clip(mq),
            FilterAnalysis.Check(f.Specification == null ? null : s.Verify(f.Specification)),
            FilterAnalysis.Check(f.Specification == null ? null : sq.Verify(f.Specification)),
            sig.Name + (noiseRms > 0 ? $" + шум {noiseRms}" : string.Empty),
            ResamplerAnalysis.Finite(ResamplingMetrics.QuantizationSnr(yq, yd)), ResamplingMetrics.QuantizationNoiseVariance(yq, yd),
            yq.Max(Math.Abs), Operations.From(s.CreateFilter(Arithmetic.Q16, opt).OperationsPerOutput), Missing,
            FilterAnalysis.Pairs(s.Zeros), FilterAnalysis.Pairs(p), FilterAnalysis.Pairs(sq.Zeros), FilterAnalysis.Pairs(pq),
            FilterAnalysis.Linear(s, freq, f.SampleRate), FilterAnalysis.Linear(sq, freq, f.SampleRate));
    }

    /// <summary>АЧХ в дБ с нулями на единичной окружности: −∞ заменяется на −400 дБ (JSON не знает бесконечности).</summary>
    public static double[] Clip(IEnumerable<double> db) => [.. db.Select(v => double.IsFinite(v) ? v : -400)];
}
