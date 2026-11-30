using System.Numerics;
using AI.DSP.Analyse;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using AI.BackEnds.DSP.NWaves.Utils;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Designs;

/// <summary>Частотная характеристика звена.</summary>
/// <param name="Rate">Частота дискретизации, на которой задана ось частот, Гц.</param>
/// <param name="MagnitudeDb">АЧХ, дБ.</param>
/// <param name="PhaseUnwrappedDeg">ФЧХ, развернутая (без скачков на 360°), градусы.</param>
/// <param name="MeasuredMagnitudeDb">АЧХ, измеренная прогоном синусоид через звено, дБ; null, если прогон не выполнялся.</param>
/// <param name="MeasuredFrequencies">Частоты измеренной АЧХ, Гц.</param>
/// <param name="Note">Что именно показано и как получено.</param>
public sealed record BlockResponse(double Rate, double[] Frequencies, double[] MagnitudeDb, double[] PhaseUnwrappedDeg,
    double[]? MeasuredMagnitudeDb, string Note, double[]? MeasuredFrequencies = null);

/// <summary>Полифазная структура: фазы фильтра и положения ключа.</summary>
/// <param name="P">Число фаз (коэффициент повышения частоты).</param>
/// <param name="Q">Шаг ключа по фазам на один выходной отсчет (коэффициент понижения частоты).</param>
/// <param name="TapsPerPhase">Число коэффициентов в одной фазе.</param>
/// <param name="Offset">Начальное положение ключа (номер первого выходного отсчета на частоте P·F).</param>
/// <param name="Phases">Коэффициенты фаз: Phases[r][j] = h[r + j·P].</param>
/// <param name="PhaseGain">Сумма коэффициентов каждой фазы (усиление фазы на нулевой частоте).</param>
/// <param name="Period">Период положения ключа, выходных отсчетов.</param>
/// <param name="InputsPerPeriod">Число входных отсчетов за период.</param>
/// <param name="KeyPhase">Положение ключа (номер фазы) для выходных отсчетов m = 0…Period − 1.</param>
/// <param name="KeyInput">Номер последнего входного отсчета, участвующего в выходном отсчете m.</param>
/// <param name="KeyAdvance">Сколько новых входных отсчетов принято перед выходным отсчетом m.</param>
public sealed record PolyphaseInfo(int P, int Q, int TapsPerPhase, int Offset, double[][] Phases, double[] PhaseGain, int Period, int InputsPerPeriod,
    int[] KeyPhase, long[] KeyInput, int[] KeyAdvance);

/// <summary>Структура фильтра Фэрроу.</summary>
/// <param name="Order">Степень полинома p.</param>
/// <param name="Nodes">Номера узлов относительно текущего входного отсчета.</param>
/// <param name="Matrix">Матрица Фэрроу: Matrix[k][j] — коэффициент при μ^k для узла j.</param>
/// <param name="Step">Шаг по входу на один выходной отсчет (F_вх / F_вых).</param>
/// <param name="StartPosition">Положение первого выходного отсчета в индексах входа.</param>
public sealed record FarrowInfo(int Order, int[] Nodes, double[][] Matrix, double Step, double StartPosition);

/// <summary>Данные одного звена тракта.</summary>
public sealed record BlockDetails(int Block, int Blocks, string Type, string Title, IReadOnlyDictionary<string, object> Parameters, double InputRate,
    double OutputRate, double DelayOutputSamples, BlockResponse Response, double[]? Coefficients, PolyphaseInfo? Polyphase, FarrowInfo? Farrow,
    double[][]? Sos);

/// <summary>
/// Данные звена тракта для показа: частотная характеристика, коэффициенты, фазы и положения ключа полифазной структуры,
/// матрица фильтра Фэрроу. Частотные характеристики берутся из AIF: проведение спектральной линии через звено
/// (<see cref="SpectralLineModel"/>), прогон синусоид (<see cref="FrequencyResponse"/>), развертка фазы (MathUtilsDSP.Unwrap).
/// </summary>
public static class BlockAnalysis
{
    private const double FloorDb = -200;

    /// <param name="d">Тракт.</param>
    /// <param name="block">Номер звена от входа, с единицы.</param>
    /// <param name="points">Число точек частотной характеристики.</param>
    public static BlockDetails Describe(FirmwareDesign d, int block, int points)
    {
        if (block < 1 || block > d.Blocks.Count)
        {
            throw new SpecificationException($"Звена {block} нет: в тракте {d.Blocks.Count} звеньев, номера с 1.");
        }

        if (points < 16 || points > 4096)
        {
            throw new SpecificationException($"Число точек {points}: нужно от 16 до 4096.");
        }

        FirmwareBlock fb = d.Blocks[block - 1];
        Dictionary<string, object> summary = DesignSource.Summary(d)[block - 1];
        double inRate = Convert.ToDouble(summary["inputRate"]), outRate = Convert.ToDouble(summary["outputRate"]);
        var parameters = summary.Where(p => p.Key is not ("type" or "title" or "inputRate" or "outputRate" or "inc" or "hist"))
            .ToDictionary(p => p.Key, p => p.Value);
        string title = (string)summary["title"];

        if (fb.Type == "sos")
        {
            SecondOrderSections s = DesignModel.Sections(fb);
            var freq = new Vector(Grid(inRate / 2, points));
            double[] phase = [.. MathUtilsDSP.Unwrap([.. s.Phase(freq, inRate)]).Select(v => v * 180 / Math.PI)];
            double[] mag = [.. s.MagnitudeDb(freq, inRate).Select(Clip)];
            return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, 0,
                new BlockResponse(inRate, [.. freq], mag, phase, null, "АЧХ и ФЧХ звеньев второго порядка с коэффициентами Q16"),
                null, null, null, [.. fb.Sos!.Select(r => r.Select(v => v / 65536.0).ToArray())]);
        }

        IMultirateBlock b = DesignModel.Chain(d, Arithmetic.Double).Blocks[block - 1];
        switch (b)
        {
            case PolyphaseResampler { Interpolation: 1, Decimation: 1 } fir:
                return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, fir.Delay,
                    Lines(fir, inRate, inRate / 2, points, 0, "АЧХ и ФЧХ КИХ-фильтра с коэффициентами Q16", fir.Length),
                    [.. fir.Coefficients], null, null, null);

            case PolyphaseResampler pp:
            {
                // Фильтр-прототип работает на частоте P·F; его характеристика — у того же набора коэффициентов без смены частоты
                // Показывается участок до двух наибольших частот звена: полоса пропускания, переходная полоса и начало полосы задерживания
                double wide = inRate * pp.Interpolation, to = Math.Min(wide / 2, 2 * Math.Max(inRate, outRate));
                var prototype = new PolyphaseResampler(1, 1, pp.Coefficients, 0);
                BlockResponse r = Lines(prototype, wide, to, points, 20 * Math.Log10(pp.Interpolation),
                    $"АЧХ и ФЧХ фильтра-прототипа, работающего на частоте P·F = {wide / 1000:0.###} кГц (показано до {to / 1000:0.###} кГц); " +
                    $"усиление нормировано на P = {pp.Interpolation}", pp.Length);
                return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, pp.Delay, r,
                    [.. pp.Coefficients], Polyphase(pp), null, null);
            }

            case CicDecimator cic:
                return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, cic.Delay,
                    Lines(cic, inRate, inRate / 2, points, 0, "АЧХ и ФЧХ скользящей суммы на частоте входа (до понижения частоты)", cic.Factor * cic.Stages), null, null, null, null);

            case CicInterpolator cic:
                return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, cic.Delay,
                    Lines(cic, inRate, outRate / 2, points, 0, "АЧХ и ФЧХ на частоте выхода (после повышения частоты)", cic.Factor * cic.Stages), null, null, null, null);

            case FarrowResampler farrow:
            {
                BlockResponse model = Lines(farrow, inRate, inRate / 2, points, 0, string.Empty);
                (double[] measuredF, double[] measured) = Measure(farrow, inRate);
                var kernel = (LagrangeKernel)farrow.Kernel;
                var c = kernel.Coefficients;
                double[][] matrix = [.. Enumerable.Range(0, kernel.Order + 1).Select(k => Enumerable.Range(0, kernel.Order + 1).Select(j => c[k, j]).ToArray())];
                return new BlockDetails(block, d.Blocks.Count, fb.Type, title, parameters, inRate, outRate, farrow.Delay,
                    model with
                    {
                        MeasuredFrequencies = measuredF, MeasuredMagnitudeDb = measured,
                        Note = "АЧХ измерена прогоном синусоид через звено (отношение СКО выхода и входа); для сравнения — АЧХ и ФЧХ ядра " +
                            "интерполяции по модели спектральных линий",
                    },
                    null, null, new FarrowInfo(kernel.Order, [.. Enumerable.Range(kernel.FirstNode, kernel.Order + 1)], matrix, farrow.Step, farrow.StartPosition), null);
            }

            default:
                throw new SpecificationException($"не реализовано: данные звена «{fb.Type}».");
        }
    }

    private static double[] Grid(double to, int points) => [.. Enumerable.Range(0, points).Select(i => to * i / points)];

    private static double Clip(double db) => double.IsFinite(db) ? Math.Max(db, FloorDb) : FloorDb;

    /// <summary>
    /// Комплексный коэффициент передачи звена на частоте f: через звено проводится одна спектральная линия, на выходе берется
    /// линия той же частоты (с учетом переноса при смене частоты дискретизации).
    /// </summary>
    private static BlockResponse Lines(IMultirateBlock block, double rate, double to, int points, double normDb, string note, int length = 1)
    {
        // Развертка фазы верна, пока фаза между соседними точками меняется меньше чем на 180°: у фильтра длины L нужно больше
        // 2L точек на полосу до половины частоты дискретизации. Считается на частой сетке, в ответ идет каждая dense-я точка.
        int dense = Math.Max(1, (int)Math.Ceiling(4.0 * length * (2 * to / rate) / points));
        int n = points * dense;
        double[] f = Grid(to, n);
        var mag = new double[n];
        var phase = new double[n];
        var one = new[] { Complex.One };
        for (int i = 0; i < n; i++)
        {
            SpectralLines y = SpectralLineModel.Propagate(block, rate, new[] { f[i] }, one);
            double folded = f[i] - (y.SampleRate * Math.Ceiling((f[i] / y.SampleRate) - 0.5));
            Complex h = Complex.Zero;
            double best = 1e-3;
            for (int k = 0; k < y.Frequencies.Length; k++)
            {
                double distance = Math.Abs(y.Frequencies[k] - folded);
                if (distance < best)
                {
                    (best, h) = (distance, y.Amplitudes[k]);
                }
            }

            mag[i] = Clip((20 * Math.Log10(h.Magnitude + 1e-300)) - normDb);
            // В нуле АЧХ фаза не определена: берется фаза предыдущей точки, чтобы развертка не давала выброса
            phase[i] = h.Magnitude < 1e-9 && i > 0 ? phase[i - 1] : h.Phase;
        }

        double[] unwrapped = MathUtilsDSP.Unwrap(phase);
        int[] pick = [.. Enumerable.Range(0, points).Select(i => i * dense)];
        return new BlockResponse(rate, [.. pick.Select(i => f[i])], [.. pick.Select(i => mag[i])], [.. pick.Select(i => unwrapped[i] * 180 / Math.PI)], null, note);
    }

    /// <summary>
    /// АЧХ прогоном (AIF FrequencyResponse.Test): на каждой частоте через новый экземпляр звена пропускаются косинус и синус,
    /// коэффициент передачи — отношение СКО выхода и входа.
    /// </summary>
    private static (double[] Frequencies, double[] MagnitudeDb) Measure(FarrowResampler farrow, double rate)
    {
        const int Samples = 2048, MeasuredPoints = 96;
        int fd = (int)Math.Round(rate), end = (fd / 2) - 1;
        var meter = new FrequencyResponse(fd) { FStart = 0, FEnd = end, Step = end / (double)MeasuredPoints, Time = Samples / (double)fd };
        Vector gain = meter.Test(x => new FarrowResampler(farrow.Step, farrow.Kernel, farrow.StartPosition).ProcessBlock(x));
        return ([.. meter.Freq], [.. gain.Select(v => Clip(20 * Math.Log10(Math.Abs(v) + 1e-300)))]);
    }

    /// <summary>
    /// Фазы и положения ключа: выходной отсчет m берется в момент t = m·Q + Offset на частоте P·F; положение ключа r = t mod P,
    /// последний участвующий входной отсчет n = ⌊t / P⌋, y[m] = Σ_j x[n − j]·h[r + j·P].
    /// </summary>
    private static PolyphaseInfo Polyphase(PolyphaseResampler b)
    {
        int p = b.Interpolation, q = b.Decimation, taps = b.Taps;
        double[] h = [.. b.Coefficients];
        double[][] phases = [.. Enumerable.Range(0, p).Select(r => Enumerable.Range(0, taps).Select(j => r + (j * p) < h.Length ? h[r + (j * p)] : 0).ToArray())];
        int g = (int)BigInteger.GreatestCommonDivisor(p, q), period = p / g;
        var key = new int[period];
        var input = new long[period];
        var advance = new int[period];
        for (int m = 0; m < period; m++)
        {
            long t = ((long)m * q) + b.Offset;
            key[m] = (int)(t % p);
            input[m] = t / p;
        }

        // Установившийся режим: перед отсчетом 0 следующего периода принято столько же, сколько между последним и первым
        for (int m = 0; m < period; m++)
        {
            advance[m] = (int)(m == 0 ? input[0] + (q / g) - input[period - 1] : input[m] - input[m - 1]);
        }

        return new PolyphaseInfo(p, q, taps, b.Offset, phases, [.. phases.Select(x => x.Sum())], period, q / g, key, input, advance);
    }
}
