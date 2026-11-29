using System.Numerics;
using AI.DataStructs.Algebraic;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using DSPIIR.Core.Resampling;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Designs;

/// <summary>
/// Описание схемы для генератора кода по структуре методологии (п. 2.5) — те же формулы, что design.to_design
/// Python-версии. Коэффициенты рассчитывает AIF (KaiserFir, CicDesign, LagrangeKernel), в Q16 переводит Q16 AIF.
/// Временная мера до появления в AIF открытых коэффициентов блоков (отчет, «Нужно в AIF», п. 1).
/// </summary>
public static class DesignBuilder
{
    /// <summary>Структуры: ПФ, Ф, ПФM+Ф, ИГФ+К+Ф, ИГФ+К+ПФ, ПФ+ПФ (или латиницей).</summary>
    public const string StructureNames = "ПФ (pph), Ф (farrow), ПФM+Ф (pph_m_farrow), ИГФ+К+Ф (cic_k_farrow), ИГФ+К+ПФ (cic_k_pph), ПФ+ПФ (pph_pph)";

    public static string NormalizeStructure(string s) => (s ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty) switch
    {
        "пф" or "pph" or "polyphase" or "standard" => "ПФ",
        "ф" or "farrow" => "Ф",
        "пфm+ф" or "пфм+ф" or "pph_m_farrow" => "ПФM+Ф",
        "игф+к+ф" or "cic_k_farrow" or "cic_corrector_farrow" => "ИГФ+К+Ф",
        "игф+к+пф" or "cic_k_pph" => "ИГФ+К+ПФ",
        "пф+пф" or "pph_pph" => "ПФ+ПФ",
        _ => throw new SpecificationException($"Неизвестная структура «{s}». Допустимо: {StructureNames}."),
    };

    /// <summary>Схема по структуре и параметрам (A — затухание, K, O, p, M, L2 — как в сетке methodology_experiments.grid).</summary>
    public static FirmwareDesign Build(string structure, int fs, int ft, double band, double a = 80, int k = 4, int o = 31, int p = 3, int m = 2, int l2 = 31)
    {
        if (fs <= 0 || ft <= 0 || !(band > 0 && band < Math.Min(fs, ft) / 2.0))
        {
            throw new SpecificationException($"Нужно: частоты больше нуля, полоса {band} Гц меньше половины меньшей частоты.");
        }

        string st = NormalizeStructure(structure);
        var blocks = new List<FirmwareBlock>();
        switch (st)
        {
            case "ПФ":
                blocks.AddRange(Pph(fs, ft, band, a));
                break;
            case "Ф":
                blocks.Add(Farrow(new Rational(fs, ft), p));
                break;
            case "ПФM+Ф":
            {
                Vector h = KaiserFir.LowPass(l2, (band + (fs / 2.0)) / 2 / (m * fs / 2.0), 8.0, m);
                blocks.Add(Fir(m, 1, h));
                blocks.Add(Farrow(new Rational((long)m * fs, ft), p));
                break;
            }

            case "ИГФ+К+Ф":
            {
                Rational fmid;
                if (fs >= ft)
                {
                    int kd = fs / ft;
                    fmid = new Rational(fs, kd);
                    if (kd > 1)
                    {
                        blocks.Add(new FirmwareBlock { Type = "cic_dec", R = kd, K = k });
                        blocks.Add(Fir(1, 1, CicDesign.CorrectionFilter(kd, k, kd, o, (band + (ft / 2.0)) / 2 / fmid.Value)));
                    }
                }
                else
                {
                    int ku = (ft + fs - 1) / fs;
                    fmid = new Rational((long)fs * ku, 1);
                    blocks.Add(Fir(1, 1, CicDesign.CorrectionFilter(ku, k, ku, o, (band + (fs / 2.0)) / 2 / fs)));
                    blocks.Add(new FirmwareBlock { Type = "cic_int", R = ku, K = k });
                }

                if (fmid != new Rational(ft, 1))
                {
                    blocks.Add(Farrow(fmid / new Rational(ft, 1), p));
                }

                break;
            }

            case "ИГФ+К+ПФ":
                if (fs >= ft)
                {
                    int kd = LargestDivisor(fs, fs / ft);
                    int fmid = fs / kd;
                    blocks.Add(new FirmwareBlock { Type = "cic_dec", R = kd, K = k });
                    blocks.Add(Fir(1, 1, CicDesign.CorrectionFilter(kd, k, kd, o, (band + (ft / 2.0)) / 2 / fmid)));
                    blocks.AddRange(Pph(fmid, ft, band, a));
                }
                else
                {
                    int ku = LargestDivisor(ft, ft / fs);
                    int fmid = ft / ku;
                    blocks.AddRange(Pph(fs, fmid, band, a));
                    blocks.Add(Fir(1, 1, CicDesign.CorrectionFilter(ku, k, ku, o, (band + (fmid / 2.0)) / 2 / fmid)));
                    blocks.Add(new FirmwareBlock { Type = "cic_int", R = ku, K = k });
                }

                break;
            default: // ПФ+ПФ
            {
                double beta = KaiserFir.Beta(a);
                if (fs >= ft)
                {
                    int kd = LargestDivisor(fs, fs / ft);
                    int fmid = fs / kd;
                    int l1 = KaiserFir.Length(a, (fmid - (2 * band)) / fs);
                    blocks.Add(Fir(1, kd, KaiserFir.LowPass(l1, fmid / 2.0 / (fs / 2.0), beta)));
                    blocks.AddRange(Pph(fmid, ft, band, a));
                }
                else
                {
                    int ku = LargestDivisor(ft, ft / fs);
                    int fmid = ft / ku;
                    blocks.AddRange(Pph(fs, fmid, band, a));
                    int l1 = KaiserFir.Length(a, (fmid - (2 * band)) / ft);
                    blocks.Add(Fir(ku, 1, KaiserFir.LowPass(l1, fmid / 2.0 / (ft / 2.0), beta, ku)));
                }

                break;
            }
        }

        return new FirmwareDesign { Blocks = blocks, SourceRate = fs, Origin = $"{st}: {fs} в {ft} Гц, полоса {band} Гц" };
    }

    /// <summary>Схема из своей цепочки звеньев (как <see cref="ResamplerBuilder"/>, схема chain).</summary>
    public static FirmwareDesign FromChain(ResamplerSpec spec)
    {
        // Сначала AIF проверяет цепочку целиком (частоты, параметры), затем звенья переводятся в описание.
        ResamplerBuilder.Build(spec, Arithmetic.Double);
        var blocks = new List<FirmwareBlock>();
        var rate = new Rational(spec.SourceRate, 1);
        foreach (ChainStage s in spec.Stages!)
        {
            double r = rate.Value;
            switch (s.Type.Trim().ToLowerInvariant())
            {
                case "cic_decimator":
                    blocks.Add(new FirmwareBlock { Type = "cic_dec", R = s.Factor, K = s.CicStages });
                    rate /= new Rational(s.Factor, 1);
                    break;
                case "cic_interpolator":
                    blocks.Add(new FirmwareBlock { Type = "cic_int", R = s.Factor, K = s.CicStages });
                    rate *= new Rational(s.Factor, 1);
                    break;
                case "corrector":
                    double cutoff = s.CutoffHz ?? ((spec.Band + (r / 2)) / 2);
                    blocks.Add(Fir(1, 1, CicDesign.CorrectionFilter(s.Factor, s.CicStages, s.Factor, s.Taps, cutoff / r, s.Beta)));
                    break;
                case "polyphase":
                    double up = r * s.Interpolation;
                    double edge = Math.Min(r, up / s.Decimation) / 2;
                    blocks.Add(Fir(s.Interpolation, s.Decimation, KaiserFir.LowPass(up, spec.Band, edge, s.AttenuationDb, s.Interpolation)));
                    rate *= new Rational(s.Interpolation, s.Decimation);
                    break;
                default: // farrow
                    blocks.Add(Farrow(rate / new Rational(s.OutputRate, 1), s.FarrowOrder));
                    rate = new Rational(s.OutputRate, 1);
                    break;
            }
        }

        return new FirmwareDesign { Blocks = blocks, SourceRate = spec.SourceRate, Origin = $"цепочка: {spec.SourceRate} в {spec.TargetRate} Гц" };
    }

    /// <summary>Схема из БИХ-фильтра: одно звено sos с коэффициентами Q16 (a0 должно быть равно 1).</summary>
    public static FirmwareDesign FromSos(SecondOrderSections sections, double sampleRate, string origin)
    {
        Matrix c = sections.Coefficients;
        var rows = new long[c.Height][];
        for (int i = 0; i < c.Height; i++)
        {
            if (Math.Abs(c[i, 3] - 1) > 1e-12)
            {
                throw new SpecificationException($"Звено {i + 1}: a0 = {c[i, 3]}; для кода звенья нормируются так, чтобы a0 = 1.");
            }

            rows[i] = [Q(c[i, 0]), Q(c[i, 1]), Q(c[i, 2]), Q(c[i, 4]), Q(c[i, 5])];
        }

        return new FirmwareDesign { Blocks = [new FirmwareBlock { Type = "sos", Sos = rows }], SourceRate = sampleRate, Origin = origin };
    }

    /// <summary>КИХ-фильтр (из fir_design) как одно звено fir без изменения частоты (P = Q = 1), коэффициенты в Q16.</summary>
    public static FirmwareDesign FromFir(double[] h, double sampleRate) => new()
    {
        Blocks = [Fir(1, 1, new Vector(h))], SourceRate = sampleRate, Origin = $"КИХ-фильтр, {h.Length} коэффициентов",
    };

    private static IEnumerable<FirmwareBlock> Pph(int fs, int ft, double band, double a)
    {
        var fr = new Rational(ft, fs);
        int p = (int)fr.Num, q = (int)fr.Den;
        double edge = Math.Min(fs, ft) / 2.0;
        int length = KaiserFir.Length(a, (edge - band) / ((double)p * fs));
        Vector h = KaiserFir.LowPass(length, (band + edge) / 2 / ((double)p * fs / 2), KaiserFir.Beta(a), p);
        yield return Fir(p, q, h);
    }

    private static FirmwareBlock Fir(int p, int q, Vector h) => new() { Type = "fir", P = p, Q = q, H = [.. h.Select(Q)] };

    /// <summary>Фильтр Фэрроу: узлы и матрица полинома Лагранжа (LagrangeKernel AIF), шаг с 32 дробными битами.</summary>
    private static FirmwareBlock Farrow(Rational ratio, int p)
    {
        var kernel = new LagrangeKernel(p);
        Matrix coef = kernel.Coefficients;
        int n = kernel.LastNode - kernel.FirstNode + 1;
        var c = new long[n][];
        for (int i = 0; i < n; i++)
        {
            c[i] = [.. Enumerable.Range(0, n).Select(j => Q(coef[i, j]))];
        }

        int span = n + (int)Math.Ceiling(ratio.Value) + 2;
        int hist = Math.Max(16, 1 << BitLength(span - 1));
        return new FirmwareBlock
        {
            Type = "farrow", Order = p, Nodes = [.. Enumerable.Range(kernel.FirstNode, n)], C = c,
            Inc = (long)Math.Round(ratio.Value * 4294967296.0, MidpointRounding.ToEven), Hist = hist,
        };
    }

    /// <summary>Коэффициент в Q16 (Q16 AIF, округление к ближайшему).</summary>
    public static long Q(double v) => Q16.FromDouble(v, Q16Rounding.Nearest, saturate: false).Raw;

    private static int BitLength(int v) => v <= 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)v);

    private static int LargestDivisor(int n, int max) => Enumerable.Range(1, max).Where(d => n % d == 0).Max();
}

/// <summary>Точная дробь для частот и отношений частот.</summary>
public readonly record struct Rational
{
    public Rational(long num, long den)
    {
        long g = (long)BigInteger.GreatestCommonDivisor(num, den);
        (Num, Den) = den < 0 ? (-num / g, -den / g) : (num / g, den / g);
    }

    public long Num { get; }

    public long Den { get; }

    public double Value => Num / (double)Den;

    public static Rational operator *(Rational a, Rational b) => new(a.Num * b.Num, a.Den * b.Den);

    public static Rational operator /(Rational a, Rational b) => new(a.Num * b.Den, a.Den * b.Num);
}
