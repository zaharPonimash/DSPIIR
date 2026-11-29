using System.Numerics;
using AI.DSP.Multirate;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Resampling;

/// <summary>
/// Сборка системы передискретизации из блоков AI.DSP.Multirate. Расчетов фильтров здесь нет:
/// схемы главы 3 строит <see cref="ResamplerDesign"/>, своя цепочка собирается из блоков AIF.
/// </summary>
public static class ResamplerBuilder
{
    /// <summary>Допустимые значения Scheme.</summary>
    public const string SchemeNames = "polyphase (стандартная схема, полифазная реализация), cic_corrector_farrow (ИГФ + корректор + Фэрроу), chain (своя цепочка)";

    /// <summary>Строит систему в заданной арифметике.</summary>
    public static IMultirateBlock Build(ResamplerSpec spec, Arithmetic arithmetic, Q16Options? options = null)
    {
        Validate(spec);
        return NormalizeScheme(spec.Scheme) switch
        {
            "polyphase" => ResamplerDesign.Standard(spec.SourceRate, spec.TargetRate, spec.Band, spec.AttenuationDb, arithmetic, options),
            "cic_corrector_farrow" => ResamplerDesign.CicCorrectorFarrow(spec.SourceRate, spec.TargetRate, spec.Band, spec.CicStages,
                spec.CorrectorTaps, spec.CorrectorBeta, Kernel(spec.FarrowOrder), arithmetic, options),
            _ => BuildChain(spec, arithmetic, options),
        };
    }

    /// <summary>Приводит имя схемы к одному из допустимых.</summary>
    public static string NormalizeScheme(string? scheme) => (scheme ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "polyphase" or "standard" or "стандартная" or "полифазная" => "polyphase",
        "cic_corrector_farrow" or "cic" or "игф" or "игф+к+ф" => "cic_corrector_farrow",
        "chain" or "цепочка" => "chain",
        _ => throw new SpecificationException($"Неизвестная схема «{scheme}». Допустимо: {SchemeNames}."),
    };

    /// <summary>Правила Q16 по имени: author (умножение автора, отбрасывание), rounded (с округлением), recommended.</summary>
    public static Q16Options Q16Rules(string? name) => (name ?? "author").Trim().ToLowerInvariant() switch
    {
        "author" or "автор" => Q16Options.Author,
        "rounded" or "round" => new Q16Options(Q16Rounding.TowardZero, Q16Rounding.Nearest, WideAccumulator: false, Saturate: false),
        "recommended" => Q16Options.Recommended,
        _ => throw new SpecificationException($"Неизвестные правила Q16 «{name}». Допустимо: author, rounded, recommended."),
    };

    private static void Validate(ResamplerSpec spec)
    {
        if (spec.SourceRate <= 0 || spec.TargetRate <= 0)
        {
            throw new SpecificationException($"Частоты дискретизации должны быть положительными: F_S = {spec.SourceRate} Гц, F_T = {spec.TargetRate} Гц.");
        }

        double half = Math.Min(spec.SourceRate, spec.TargetRate) / 2.0;
        if (!(spec.Band > 0 && spec.Band < half))
        {
            throw new SpecificationException($"Полоса сигнала {spec.Band} Гц должна быть больше нуля и меньше половины меньшей частоты ({half} Гц).");
        }

        if (spec.CorrectorTaps % 2 == 0)
        {
            throw new SpecificationException($"Число коэффициентов корректора O = {spec.CorrectorTaps} должно быть нечетным.");
        }
    }

    private static LagrangeKernel Kernel(int order) => order is 1 or 3 or 5
        ? new LagrangeKernel(order)
        : throw new SpecificationException($"Степень полинома Фэрроу {order} недопустима: 1, 3 или 5.");

    private static MultirateChain BuildChain(ResamplerSpec spec, Arithmetic arithmetic, Q16Options? options)
    {
        if (spec.Stages is not { Count: > 0 })
        {
            throw new SpecificationException("Для схемы chain нужен список звеньев stages.");
        }

        // Частота на входе звена — точная дробь num/den, Гц.
        BigInteger num = spec.SourceRate, den = 1;
        var blocks = new List<IMultirateBlock>();
        for (int i = 0; i < spec.Stages.Count; i++)
        {
            ChainStage s = spec.Stages[i];
            double rate = (double)num / (double)den;
            string where = $"Звено {i + 1} ({s.Type})";
            switch ((s.Type ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "cic_decimator":
                    RequireFactor(s, where);
                    blocks.Add(new CicDecimator(s.Factor, s.CicStages, null, true, arithmetic, options));
                    den *= s.Factor;
                    break;
                case "cic_interpolator":
                    RequireFactor(s, where);
                    blocks.Add(new CicInterpolator(s.Factor, s.CicStages, null, true, arithmetic, options));
                    num *= s.Factor;
                    break;
                case "corrector":
                    RequireFactor(s, where);
                    double cutoff = s.CutoffHz ?? ((spec.Band + (rate / 2)) / 2);
                    Vector h = CicDesign.CorrectionFilter(s.Factor, s.CicStages, s.Factor, s.Taps, cutoff / rate, s.Beta);
                    blocks.Add(new PolyphaseResampler(1, 1, h, null, arithmetic, options));
                    break;
                case "polyphase":
                    if (s.Interpolation < 1 || s.Decimation < 1)
                    {
                        throw new SpecificationException($"{where}: P и Q должны быть не меньше 1.");
                    }

                    double up = rate * s.Interpolation;
                    double edge = Math.Min(rate, up / s.Decimation) / 2;
                    if (!(spec.Band < edge))
                    {
                        throw new SpecificationException($"{where}: полоса {spec.Band} Гц не помещается ниже {edge} Гц (половина меньшей частоты звена).");
                    }

                    Vector hp = KaiserFir.LowPass(up, spec.Band, edge, s.AttenuationDb, s.Interpolation);
                    blocks.Add(new PolyphaseResampler(s.Interpolation, s.Decimation, hp, null, arithmetic, options));
                    num *= s.Interpolation;
                    den *= s.Decimation;
                    break;
                case "farrow":
                    if (s.OutputRate <= 0)
                    {
                        throw new SpecificationException($"{where}: нужна частота на выходе output_rate, Гц.");
                    }

                    // Шаг = F_вх / F_вых = num / (den · F_вых)
                    BigInteger sn = num, sd = den * s.OutputRate, g = BigInteger.GreatestCommonDivisor(sn, sd);
                    blocks.Add(new FarrowResampler((long)(sn / g), (long)(sd / g), Kernel(s.FarrowOrder), null, arithmetic, options));
                    num = s.OutputRate;
                    den = 1;
                    break;
                default:
                    throw new SpecificationException($"{where}: неизвестный тип звена. Допустимо: cic_decimator, cic_interpolator, corrector, polyphase, farrow.");
            }

            BigInteger gg = BigInteger.GreatestCommonDivisor(num, den);
            num /= gg;
            den /= gg;
        }

        if (den != 1 || num != spec.TargetRate)
        {
            throw new SpecificationException($"Цепочка дает на выходе {(double)num / (double)den:0.###} Гц, а нужно {spec.TargetRate} Гц.");
        }

        return new MultirateChain(blocks.ToArray());
    }

    private static void RequireFactor(ChainStage s, string where)
    {
        if (s.Factor < 1)
        {
            throw new SpecificationException($"{where}: нужен коэффициент factor не меньше 1.");
        }
    }
}
