using System.Diagnostics;
using AI.DSP.Multirate;
using DSPIIR.Core.Signals;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Resampling;

/// <summary>Число операций на один выходной отсчет или за секунду.</summary>
public sealed record Operations(double Multiplications, double Additions, double Shifts, double Divisions, double Total)
{
    /// <summary>Из счетчика AIF с множителем (частота выхода для пересчета в секунду).</summary>
    public static Operations From(OperationCount c, double scale = 1) =>
        new(c.Multiplications * scale, c.Additions * scale, c.Shifts * scale, c.Divisions * scale, c.Total * scale);
}

/// <summary>Звено системы: тип, параметры, частоты на входе и выходе, затраты на выходной отсчет звена.</summary>
public sealed record BlockInfo(string Type, string Title, IReadOnlyDictionary<string, object> Parameters, double InputRate, double OutputRate,
    Operations OperationsPerOutput);

/// <summary>Описание построенной системы.</summary>
public sealed record ResamplerDescription(string Scheme, int SourceRate, int TargetRate, double Band, IReadOnlyList<BlockInfo> Blocks,
    double DelayOutputSamples, Operations OperationsPerOutput, Operations OperationsPerSecond, Operations OperationsPerSecondQ16);

/// <summary>Результат моделирования на тестовом сигнале.</summary>
/// <param name="SnrVsStandardDb">ОСШ относительно стандартной схемы (Кайзер, 80 дБ), как в таблице 3.3; null для самой стандартной.</param>
/// <param name="SnrVsIdealDb">ОСШ относительно идеального сигнала на частоте F_T.</param>
/// <param name="QuantizationNoiseVariance">D_N: дисперсия разности выходов Q16 и double (таблица 3.4).</param>
/// <param name="QuantizationSnrDb">ОСШ квантования Q16 относительно double.</param>
/// <param name="SnrVsIdealQ16Db">ОСШ выхода Q16 относительно идеального сигнала при той же задержке.</param>
/// <param name="MeasuredDelayOutputSamples">Задержка тракта, найденная по наибольшему подобию с идеальным сигналом, в отсчетах выхода.</param>
/// <param name="Lines">Показатели по модели спектральных линий; null, если звено моделью не поддержано.</param>
public sealed record ResamplerEvaluation(ResamplerDescription System, string Signal, double[] Tones, double DurationSeconds, int InputSamples,
    int OutputSamples, double? SnrVsStandardDb, double? SnrVsIdealDb, double QuantizationNoiseVariance, double? QuantizationSnrDb,
    string Q16Rules, double ElapsedMilliseconds, double? SnrVsIdealQ16Db = null, double? MeasuredDelayOutputSamples = null, TractLines? Lines = null);

/// <summary>
/// Показатели тракта по модели спектральных линий (AIF SpectralLineModel): тракт линеен, поэтому гармоник и интермодуляции он не дает,
/// а побочные составляющие — копии спектра и наложение.
/// </summary>
/// <param name="ToneGainDb">Усиление тракта на каждом тоне, дБ.</param>
/// <param name="PassbandRippleDb">Размах усиления по тонам, дБ.</param>
/// <param name="Spurs">Наибольшие побочные составляющие: частота, Гц, и уровень относительно тона на входе, дБ.</param>
/// <param name="SfdrDb">Динамический диапазон, свободный от побочных составляющих: наименьший тон выхода к наибольшей побочной, дБ.</param>
/// <param name="PredictedSnrDb">Оценка ОСШ по функционалу (2.15) без моделирования, дБ.</param>
/// <param name="DelayOutputSamples">Задержка тракта по сумме задержек звеньев, отсчеты выхода.</param>
public sealed record TractLines(double[] ToneGainDb, double PassbandRippleDb, double[][] Spurs, double? SfdrDb, double? PredictedSnrDb, double DelayOutputSamples);

/// <summary>
/// Описание и моделирование систем передискретизации. Показатели берутся из <see cref="ResamplingMetrics"/>.
/// </summary>
public static class ResamplerAnalysis
{
    /// <summary>Описание системы: звенья, задержка, операции на отсчет и за секунду (double и Q16).</summary>
    public static ResamplerDescription Describe(ResamplerSpec spec)
    {
        IMultirateBlock d = ResamplerBuilder.Build(spec, Arithmetic.Double);
        IMultirateBlock q = ResamplerBuilder.Build(spec, Arithmetic.Q16, Q16Options.Author);
        var blocks = new List<BlockInfo>();
        double rate = spec.SourceRate;
        foreach (IMultirateBlock b in d is MultirateChain c ? c.Blocks : [d])
        {
            double outRate = rate * b.RateFactor;
            blocks.Add(Info(b, rate, outRate));
            rate = outRate;
        }

        return new ResamplerDescription(ResamplerBuilder.NormalizeScheme(spec.Scheme), spec.SourceRate, spec.TargetRate, spec.Band, blocks,
            d.Delay, Operations.From(d.OperationsPerOutput), Operations.From(d.OperationsPerOutput, spec.TargetRate),
            Operations.From(q.OperationsPerOutput, spec.TargetRate));
    }

    /// <summary>
    /// Моделирование: стандартная схема (double), система в double и в Q16 на одном сигнале.
    /// </summary>
    public static ResamplerEvaluation Evaluate(ResamplerSpec spec, ToneSignal signal, double duration, string? q16Rules)
    {
        if (!(duration > 0 && duration <= 10))
        {
            throw new SpecificationException($"Длительность сигнала {duration} с: нужно больше 0 и не более 10 с.");
        }

        var watch = Stopwatch.StartNew();
        ResamplerDescription description = Describe(spec);
        Q16Options rules = ResamplerBuilder.Q16Rules(q16Rules);
        var x = new Vector(signal.Sample(spec.SourceRate, duration));

        Vector y = ResamplerBuilder.Build(spec, Arithmetic.Double).ProcessBlock(x);
        Vector yq = ResamplerBuilder.Build(spec, Arithmetic.Q16, rules).ProcessBlock(x);

        double? snrStd = null;
        if (description.Scheme != "polyphase" || spec.AttenuationDb != 80)
        {
            Vector reference = ResamplerDesign.Standard(spec.SourceRate, spec.TargetRate, spec.Band).ProcessBlock(x);
            snrStd = Snr(reference, y);
        }

        TractLines? lines = Lines(spec, signal);
        (double? snrIdeal, double? snrIdealQ, double? delay) = VersusIdeal(y, yq, signal, spec.TargetRate, lines?.DelayOutputSamples ?? description.DelayOutputSamples);
        double dn = ResamplingMetrics.QuantizationNoiseVariance(yq, y);
        double? qsnr = Finite(ResamplingMetrics.QuantizationSnr(yq, y));
        watch.Stop();

        return new ResamplerEvaluation(description, signal.Name, signal.Tones, duration, x.Count, y.Count, snrStd, snrIdeal, dn, qsnr,
            (q16Rules ?? "author").Trim().ToLowerInvariant(), watch.Elapsed.TotalMilliseconds, snrIdealQ, delay, lines);
    }

    private const int IdealWindow = 32768;
    private const int SpurCount = 8;

    /// <summary>
    /// ОСШ относительно идеального сигнала с поиском дробной задержки (AIF ResamplingMetrics) на среднем участке выхода;
    /// для Q16 задержка берется найденная для double.
    /// </summary>
    private static (double? Snr, double? SnrQ16, double? Delay) VersusIdeal(Vector y, Vector yq, ToneSignal signal, double rate, double delayHint)
    {
        if (signal.Tones.Length == 0 || y.Count < 64)
        {
            return (null, null, null);
        }

        int n = Math.Min(y.Count, IdealWindow), start = (y.Count - n) / 2;
        double Ideal(double t) => signal.Value(t + (start / rate));
        double q = ResamplingMetrics.MaxCorrelationWithIdeal(new Vector(y.Skip(start).Take(n)), Ideal, rate, delayHint, out double delay);
        double snrQ = ResamplingMetrics.SnrVersusIdeal(new Vector(yq.Skip(start).Take(n)), Ideal, rate, delay, 0);
        return (Finite(ResamplingMetrics.SnrFromCorrelation(q)), Finite(snrQ), delay);
    }

    /// <summary>Показатели по модели линий: усиление на тонах, побочные составляющие, оценка ОСШ.</summary>
    public static TractLines? Lines(ResamplerSpec spec, ToneSignal signal)
    {
        if (signal.Tones.Length == 0 || !(signal.Amplitude > 0))
        {
            return null;
        }

        try
        {
            IMultirateBlock block = ResamplerBuilder.Build(spec, Arithmetic.Double);
            double half = signal.Amplitude / 2;
            double[] f = [.. signal.Tones, .. signal.Tones.Select(t => -t)];
            System.Numerics.Complex[] a = [.. signal.Phases.Select(p => System.Numerics.Complex.FromPolarCoordinates(half, p)),
                .. signal.Phases.Select(p => System.Numerics.Complex.FromPolarCoordinates(half, -p))];
            SpectralLines o = SpectralLineModel.Propagate(block, spec.SourceRate, f, a);

            double tolerance = 1e-5;
            double Level(int i) => 20 * Math.Log10((o.Amplitudes[i].Magnitude * (Math.Abs(o.Frequencies[i]) < tolerance ? 0.5 : 1) / half) + 1e-300);
            double[] gains = [.. signal.Tones.Select(t =>
            {
                int i = Array.FindIndex(o.Frequencies, x => Math.Abs(x - t) < tolerance);
                return i < 0 ? double.NegativeInfinity : Level(i);
            })];
            double[][] spurs = [.. Enumerable.Range(0, o.Frequencies.Length)
                .Where(i => o.Frequencies[i] > -tolerance && !signal.Tones.Any(t => Math.Abs(t - o.Frequencies[i]) < tolerance))
                .OrderByDescending(Level).Take(SpurCount).Select(i => new[] { Math.Abs(o.Frequencies[i]), Level(i) })];
            double[] finite = [.. gains.Where(double.IsFinite)];
            double ripple = finite.Length == 0 ? 0 : finite.Max() - finite.Min();
            double? sfdr = spurs.Length == 0 || finite.Length == 0 ? null : finite.Min() - spurs[0][1];
            double predicted = SpectralLineModel.PredictSnr(block, spec.SourceRate, signal.Tones, signal.Amplitude, signal.Phases);
            return new TractLines([.. gains.Select(g => double.IsFinite(g) ? g : -300)], ripple, spurs, sfdr, Finite(predicted), o.Delay * o.SampleRate);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static double? Snr(Vector reference, Vector test)
    {
        int n = Math.Min(reference.Count, test.Count);
        var r = new Vector(reference.Take(n));
        var t = new Vector(test.Take(n));
        return Finite(ResamplingMetrics.SnrFromCorrelation(ResamplingMetrics.MaxNormalizedCrossCorrelation(r, t)));
    }

    /// <summary>JSON не знает бесконечностей: бесконечное ОСШ (точное совпадение) отдается как null.</summary>
    public static double? Finite(double v) => double.IsFinite(v) ? v : null;

    private static BlockInfo Info(IMultirateBlock b, double inRate, double outRate)
    {
        Operations ops = Operations.From(b.OperationsPerOutput);
        return b switch
        {
            CicDecimator c => new("cic_decimator", "ИГФ, понижение", new Dictionary<string, object> { ["R"] = c.Factor, ["K"] = c.Stages }, inRate, outRate, ops),
            CicInterpolator c => new("cic_interpolator", "ИГФ, повышение", new Dictionary<string, object> { ["R"] = c.Factor, ["K"] = c.Stages }, inRate, outRate, ops),
            PolyphaseResampler p when p.Interpolation == 1 && p.Decimation == 1 =>
                new("fir", "КИХ-фильтр (корректор)", new Dictionary<string, object> { ["taps"] = p.Length }, inRate, outRate, ops),
            PolyphaseResampler p => new("polyphase", "Полифазный КИХ P/Q", new Dictionary<string, object>
            {
                ["P"] = p.Interpolation, ["Q"] = p.Decimation, ["taps"] = p.Length, ["taps_per_phase"] = p.Taps,
            }, inRate, outRate, ops),
            FarrowResampler f => new("farrow", "Фильтр Фэрроу", new Dictionary<string, object>
            {
                ["step"] = f.Step, ["order"] = f.Kernel is LagrangeKernel l ? l.Order : -1, ["kernel"] = f.Kernel.GetType().Name,
            }, inRate, outRate, ops),
            _ => new(b.GetType().Name, b.GetType().Name, new Dictionary<string, object>(), inRate, outRate, ops),
        };
    }
}
