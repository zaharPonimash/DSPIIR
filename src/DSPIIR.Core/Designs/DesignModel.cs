using AI.DataStructs.Algebraic;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using DSPIIR.Core.Boards;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Designs;

/// <summary>Оценка затрат схемы на плате по модели стоимости (2.25).</summary>
/// <param name="OperationsPerSecond">Число операций за 1 с: mul_q16, add, shift, div (как design.cost Python-версии).</param>
/// <param name="CyclesPerSecond">Такты за 1 с по весам профиля; null, если веса не откалиброваны.</param>
/// <param name="Load">Доля производительности ядра; null без весов.</param>
/// <param name="CyclesPerOutput">Такты на выходной отсчет.</param>
/// <param name="MaxRealTimeOutputRate">Предельная частота выходных отсчетов в реальном времени при полной загрузке ядра, Гц.</param>
public sealed record DesignEstimate(string Board, double ClockHz, double InputRate, double OutputRate, IReadOnlyDictionary<string, double> OperationsPerSecond,
    double? CyclesPerSecond, double? Load, double? CyclesPerOutput, double? MaxRealTimeOutputRate, long RamBytes, long FlashBytes,
    bool FitsRam, bool FitsFlash, string? WeightsNote);

/// <summary>
/// Модель схемы в AIF (побитно совпадает со сгенерированным кодом Q16) и оценка затрат по профилю платы.
/// </summary>
public static class DesignModel
{
    /// <summary>
    /// Цепочка блоков AIF с правилами Q16 recommended (округление к ближайшему, 64-битный накопитель) — так же считают
    /// resampler.c и resampler_mpy.py. Для double — та же схема без квантования коэффициентов, кроме Q16-таблиц.
    /// </summary>
    public static MultirateChain Chain(FirmwareDesign d, Arithmetic arithmetic = Arithmetic.Q16)
    {
        Q16Options o = Q16Options.Recommended;
        var blocks = new List<IMultirateBlock>();
        foreach (FirmwareBlock b in d.Blocks)
        {
            blocks.Add(b.Type switch
            {
                "cic_dec" => new CicDecimator(b.R!.Value, b.K!.Value, offset: b.R!.Value - 1, arithmetic: arithmetic, options: o),
                "cic_int" => new CicInterpolator(b.R!.Value, b.K!.Value, skip: 0, arithmetic: arithmetic, options: o),
                "fir" => new PolyphaseResampler(b.P!.Value, b.Q!.Value, new Vector(b.H!.Select(v => v / 65536.0)), 0, arithmetic, o),
                "farrow" when b.D2 is null or 0 && b.D3 is null or 0 =>
                    new FarrowResampler(b.Inc!.Value / 4294967296.0, new LagrangeKernel(b.Order!.Value), arithmetic: arithmetic, options: o),
                "sos" => new SosFilter(Sections(b), arithmetic, o),
                _ => throw new SpecificationException($"не реализовано: модель звена «{b.Type}» с рекуррентным шагом (d2, d3)."),
            });
        }

        return new MultirateChain([.. blocks]);
    }

    /// <summary>Выход модели Q16 в целых (отсчеты Q16) на целочисленном входе.</summary>
    public static long[] RunQ16(FirmwareDesign d, IReadOnlyList<int> input)
    {
        Vector y = Chain(d).ProcessBlock(new Vector(input.Select(v => v / 65536.0)));
        return [.. y.Select(v => (long)Math.Round(v * 65536.0))];
    }

    public static SecondOrderSections Sections(FirmwareBlock b)
    {
        var m = new double[b.Sos!.Length, 6];
        for (int i = 0; i < b.Sos.Length; i++)
        {
            long[] r = b.Sos[i];
            m[i, 0] = r[0] / 65536.0;
            m[i, 1] = r[1] / 65536.0;
            m[i, 2] = r[2] / 65536.0;
            m[i, 3] = 1;
            m[i, 4] = r[3] / 65536.0;
            m[i, 5] = r[4] / 65536.0;
        }

        return new SecondOrderSections(new Matrix(m));
    }

    /// <summary>Отношение частоты на выходе каждого звена к частоте входа (codegen.stage_rates).</summary>
    public static Rational[] StageRates(FirmwareDesign d)
    {
        var r = new Rational(1, 1);
        var outRates = new List<Rational>();
        foreach (FirmwareBlock b in d.Blocks)
        {
            r = b.Type switch
            {
                "cic_dec" => r / new Rational(b.R!.Value, 1),
                "cic_int" => r * new Rational(b.R!.Value, 1),
                "fir" => r * new Rational(b.P!.Value, b.Q!.Value),
                "farrow" => r / new Rational(b.Inc!.Value, 1L << 32),
                _ => r,
            };
            outRates.Add(r);
        }

        return [.. outRates];
    }

    /// <summary>
    /// Операции за 1 с по звеньям — модель стоимости (2.25), по которой откалиброваны веса профилей (design.cost).
    /// Для БИХ: на звено 5 умножений Q16, 4 сложения и 2 сдвига на отсчет.
    /// </summary>
    public static Dictionary<string, double> Cost(FirmwareDesign d)
    {
        double f = d.SourceRate;
        var c = new Dictionary<string, double> { ["mul_q16"] = 0, ["add"] = 0, ["shift"] = 0, ["div"] = 0 };
        foreach (FirmwareBlock b in d.Blocks)
        {
            switch (b.Type)
            {
                case "cic_dec":
                {
                    c["add"] += 2 * b.K!.Value * f;
                    f /= b.R!.Value;
                    long g = (long)Math.Pow(b.R.Value, b.K.Value);
                    c[(g & (g - 1)) == 0 ? "shift" : "div"] += f;
                    break;
                }

                case "cic_int":
                {
                    c["add"] += b.K!.Value * f;
                    f *= b.R!.Value;
                    c["add"] += b.K.Value * f;
                    long g = (long)Math.Pow(b.R.Value, b.K.Value - 1);
                    c[(g & (g - 1)) == 0 ? "shift" : "div"] += f;
                    break;
                }

                case "fir":
                {
                    f = f * b.P!.Value / b.Q!.Value;
                    int j = (b.H!.Length + b.P.Value - 1) / b.P.Value;
                    c["mul_q16"] += j * f;
                    c["add"] += j * f;
                    c["shift"] += f;
                    break;
                }

                case "farrow":
                {
                    f /= b.Inc!.Value / 4294967296.0;
                    int nz = b.C!.Sum(r => r.Count(v => v != 0));
                    int p = b.Order!.Value;
                    c["mul_q16"] += (nz + p) * f;
                    c["add"] += (nz + p) * f;
                    c["shift"] += ((2 * p) + 2) * f;
                    break;
                }

                case "sos":
                    c["mul_q16"] += 5 * b.Sos!.Length * f;
                    c["add"] += 4 * b.Sos.Length * f;
                    c["shift"] += 2 * b.Sos.Length * f;
                    break;
            }
        }

        return c;
    }

    /// <summary>(ОЗУ, флеш), байт: коэффициенты во флеш-памяти, состояние и буферы в ОЗУ (design.memory_bytes).</summary>
    public static (long Ram, long Flash) Memory(FirmwareDesign d)
    {
        long ram = 0, flash = 0;
        foreach (FirmwareBlock b in d.Blocks)
        {
            switch (b.Type)
            {
                case "fir":
                    int j = (b.H!.Length + b.P!.Value - 1) / b.P.Value;
                    flash += 4L * j * b.P.Value;
                    ram += (4L * j) + 40;
                    break;
                case "farrow":
                    flash += (4L * b.C!.Length * b.C.Length) + b.C.Length;
                    ram += (4L * b.Hist!.Value) + 48;
                    break;
                case "sos":
                    flash += 20L * b.Sos!.Length;
                    ram += (32L * b.Sos.Length) + 16;
                    break;
                default:
                    ram += (16L * b.K!.Value) + 24;
                    break;
            }
        }

        return (ram, flash);
    }

    public static DesignEstimate Estimate(FirmwareDesign d, BoardProfile board)
    {
        Dictionary<string, double> c = Cost(d);
        double outRate = d.SourceRate * StageRates(d).LastOrDefault(new Rational(1, 1)).Value;
        double? cycles = board.Weights is { Count: > 0 } w ? c.Sum(kv => w.GetValueOrDefault(kv.Key) * kv.Value) : null;
        (long ram, long flash) = Memory(d);
        return new DesignEstimate(board.Id, board.ClockHz, d.SourceRate, outRate, c, cycles, cycles / board.ClockHz,
            cycles / outRate, cycles is > 0 ? board.ClockHz / (cycles.Value / outRate) : null, ram, flash,
            ram <= board.RamBytes, flash <= board.FlashBytes, board.WeightsNote);
    }
}
