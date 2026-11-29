using System.Numerics;
using AI.DSP.IIR;
using AI.DSP.Multirate;
using DSPIIR.Core.Resampling;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Iir;

/// <summary>ТЗ на БИХ-фильтр в терминах инструмента.</summary>
/// <param name="BandType">lowpass, highpass, bandpass, bandstop (ФНЧ, ФВЧ, ПФ, РФ).</param>
/// <param name="SampleRate">Частота дискретизации, Гц.</param>
/// <param name="PassEdges">Границы полосы пропускания, Гц (одна или две).</param>
/// <param name="StopEdges">Границы полосы задерживания, Гц (одна или две).</param>
/// <param name="RippleDb">Неравномерность в полосе пропускания, дБ.</param>
/// <param name="AttenuationDb">Затухание в полосе задерживания, дБ.</param>
public sealed record IirSpec(string BandType, double SampleRate, double[] PassEdges, double[] StopEdges, double RippleDb, double AttenuationDb);

/// <summary>Отчет о выполнении ТЗ.</summary>
public sealed record IirSpecCheck(double PassbandRippleDb, double StopbandAttenuationDb, bool PassbandMet, bool StopbandMet, bool Satisfied);

/// <summary>Порядок по ТЗ для одного типа фильтра (или причина, почему не подбирается).</summary>
public sealed record IirOrderRow(string Family, int? Order, int? FilterOrder, int? Sections, double[]? Cutoff, string? Error);

/// <summary>Рассчитанный БИХ-фильтр.</summary>
/// <param name="Order">Порядок прототипа.</param>
/// <param name="FilterOrder">Порядок цифрового фильтра (у ПФ и РФ вдвое больше).</param>
/// <param name="Sos">Звенья второго порядка: [b0, b1, b2, a0, a1, a2], как scipy.signal (output='sos').</param>
/// <param name="Zeros">Нули [Re, Im].</param>
/// <param name="Poles">Полюсы [Re, Im].</param>
public sealed record IirResult(string Family, string BandType, int Order, int FilterOrder, double SampleRate, double[] Cutoff, int SectionCount,
    double[][] Sos, double[] B, double[] A, double[][] Zeros, double[][] Poles, double Gain, bool Stable, double MaxPoleRadius,
    IirSpecCheck? Check, Operations OperationsPerSample, Operations OperationsPerSampleQ16);

/// <summary>
/// БИХ-фильтры по ТЗ и по порядку. Весь расчет — AI.DSP.IIR (совпадает со scipy.signal), здесь разбор параметров.
/// </summary>
public static class IirService
{
    /// <summary>Допустимые типы.</summary>
    public const string FamilyNames = "butterworth, chebyshev1, chebyshev2, elliptic, bessel";

    /// <summary>Допустимые виды полосы.</summary>
    public const string BandNames = "lowpass (ФНЧ), highpass (ФВЧ), bandpass (ПФ), bandstop (РФ)";

    /// <summary>Порядок по ТЗ для указанных типов (пусто — все пять).</summary>
    public static IReadOnlyList<IirOrderRow> Orders(IirSpec spec, IReadOnlyList<string>? families)
    {
        IirSpecification s = ToSpecification(spec);
        IEnumerable<IirFamily> list = families is { Count: > 0 } ? families.Select(ParseFamily) : Enum.GetValues<IirFamily>();
        var rows = new List<IirOrderRow>();
        foreach (IirFamily f in list)
        {
            try
            {
                IirOrderEstimate e = IirOrder.Estimate(f, s);
                int filterOrder = IsBand(s.BandType) ? 2 * e.Order : e.Order;
                rows.Add(new IirOrderRow(Name(f), e.Order, filterOrder, (filterOrder + 1) / 2, [.. e.Cutoff], null));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                rows.Add(new IirOrderRow(Name(f), null, null, null, null, ex.Message));
            }
        }

        return rows;
    }

    /// <summary>Фильтр минимального порядка по ТЗ.</summary>
    public static IirResult DesignBySpec(string family, IirSpec spec)
    {
        IirSpecification s = ToSpecification(spec);
        IirFilterDesign d = IirDesign.Design(ParseFamily(family), s);
        return ToResult(d, d.Verify(s));
    }

    /// <summary>Фильтр заданного порядка и частоты (частот) среза; ТЗ, если задано, проверяется.</summary>
    public static IirResult DesignByOrder(string family, string bandType, int order, double sampleRate, double[] cutoff, double rippleDb,
        double attenuationDb, string? besselNormalization, IirSpec? check)
    {
        if (order < 1 || order > 60)
        {
            throw new SpecificationException($"Порядок {order} недопустим: от 1 до 60.");
        }

        BesselNormalization norm = (besselNormalization ?? "phase").Trim().ToLowerInvariant() switch
        {
            "phase" => BesselNormalization.Phase,
            "delay" => BesselNormalization.Delay,
            "mag" or "magnitude" => BesselNormalization.Magnitude,
            _ => throw new SpecificationException($"Нормировка Бесселя «{besselNormalization}»: допустимо phase, delay, magnitude."),
        };
        IirFilterDesign d = IirDesign.Design(ParseFamily(family), ParseBand(bandType), order, sampleRate, new Vector(cutoff), rippleDb, attenuationDb, norm);
        return ToResult(d, check == null ? null : d.Verify(ToSpecification(check)));
    }

    /// <summary>Биквад по формулам RBJ (AI.DSP.IIR.Biquad).</summary>
    public static IirResult DesignBiquad(string kind, double sampleRate, double frequency, double q, double gainDb)
    {
        SecondOrderSections sos = (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "lowpass" => Biquad.LowPass(sampleRate, frequency, q),
            "highpass" => Biquad.HighPass(sampleRate, frequency, q),
            "bandpass" => Biquad.BandPass(sampleRate, frequency, q),
            "notch" => Biquad.Notch(sampleRate, frequency, q),
            "allpass" => Biquad.AllPass(sampleRate, frequency, q),
            "peaking" => Biquad.Peaking(sampleRate, frequency, q, gainDb),
            "lowshelf" => Biquad.LowShelf(sampleRate, frequency, gainDb, q),
            "highshelf" => Biquad.HighShelf(sampleRate, frequency, gainDb, q),
            _ => throw new SpecificationException($"Неизвестный биквад «{kind}». Допустимо: lowpass, highpass, bandpass, notch, allpass, peaking, lowshelf, highshelf."),
        };
        return ToResult("biquad_" + kind!.Trim().ToLowerInvariant(), "—", 2, sampleRate, [frequency], sos, null, null);
    }

    /// <summary>Разбор ТЗ с понятными сообщениями (тексты ошибок порядка полос дает AI.DSP.IIR).</summary>
    public static IirSpecification ToSpecification(IirSpec spec)
    {
        if (spec.PassEdges is not { Length: > 0 } || spec.StopEdges is not { Length: > 0 })
        {
            throw new SpecificationException("Нужны границы полос пропускания (passEdges) и задерживания (stopEdges), Гц.");
        }

        return new IirSpecification(ParseBand(spec.BandType), spec.SampleRate, new Vector(spec.PassEdges), new Vector(spec.StopEdges),
            spec.RippleDb, spec.AttenuationDb);
    }

    /// <summary>Тип фильтра по имени.</summary>
    public static IirFamily ParseFamily(string name) => (name ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("-", string.Empty) switch
    {
        "butterworth" or "butter" or "баттерворт" or "баттерворта" => IirFamily.Butterworth,
        "chebyshev1" or "chebyshevi" or "cheby1" or "чебышев1" or "чебышеваi" or "чебышевi" => IirFamily.ChebyshevI,
        "chebyshev2" or "chebyshevii" or "cheby2" or "чебышев2" or "чебышеваii" or "чебышевii" => IirFamily.ChebyshevII,
        "elliptic" or "ellip" or "cauer" or "эллиптический" or "кауэр" => IirFamily.Elliptic,
        "bessel" or "бессель" or "бесселя" => IirFamily.Bessel,
        _ => throw new SpecificationException($"Неизвестный тип фильтра «{name}». Допустимо: {FamilyNames}."),
    };

    /// <summary>Вид полосы по имени.</summary>
    public static IirBandType ParseBand(string name) => (name ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "lowpass" or "lp" or "фнч" => IirBandType.LowPass,
        "highpass" or "hp" or "фвч" => IirBandType.HighPass,
        "bandpass" or "bp" or "пф" or "полосовой" => IirBandType.BandPass,
        "bandstop" or "bs" or "рф" or "режекторный" => IirBandType.BandStop,
        _ => throw new SpecificationException($"Неизвестный вид полосы «{name}». Допустимо: {BandNames}."),
    };

    private static bool IsBand(IirBandType t) => t is IirBandType.BandPass or IirBandType.BandStop;

    private static string Name(IirFamily f) => f switch
    {
        IirFamily.Butterworth => "butterworth",
        IirFamily.ChebyshevI => "chebyshev1",
        IirFamily.ChebyshevII => "chebyshev2",
        IirFamily.Elliptic => "elliptic",
        _ => "bessel",
    };

    private static string Name(IirBandType t) => t switch
    {
        IirBandType.LowPass => "lowpass",
        IirBandType.HighPass => "highpass",
        IirBandType.BandPass => "bandpass",
        _ => "bandstop",
    };

    private static IirResult ToResult(IirFilterDesign d, IirSpecificationReport? report) =>
        ToResult(Name(d.Family), Name(d.BandType), d.Order, d.SampleRate, [.. d.Cutoff], d.Sections, d.ZeroPoleGain.Gain, report,
            IsBand(d.BandType) ? 2 * d.Order : d.Order);

    private static IirResult ToResult(string family, string band, int order, double fs, double[] cutoff, SecondOrderSections sections,
        double? gain, IirSpecificationReport? report, int? filterOrder = null)
    {
        var m = sections.Coefficients;
        var sos = new double[m.Height][];
        for (int i = 0; i < m.Height; i++)
        {
            sos[i] = [.. Enumerable.Range(0, 6).Select(j => m[i, j])];
        }

        (Vector b, Vector a) = sections.ToTransferFunction();
        Complex[] poles = [.. sections.Poles];
        Complex[] zeros = [.. sections.Zeros];
        IirSpecCheck? check = report == null ? null
            : new IirSpecCheck(report.PassbandRippleDb, report.StopbandAttenuationDb, report.PassbandMet, report.StopbandMet, report.Satisfied);
        return new IirResult(family, band, order, filterOrder ?? order, fs, cutoff, m.Height, sos, [.. b], [.. a],
            [.. zeros.Select(z => new[] { z.Real, z.Imaginary })], [.. poles.Select(p => new[] { p.Real, p.Imaginary })],
            gain ?? sos.Aggregate(1.0, (g, r) => g * r[0]), sections.IsStable, poles.Length == 0 ? 0 : poles.Max(p => p.Magnitude), check,
            Operations.From(sections.CreateFilter().OperationsPerOutput),
            Operations.From(sections.CreateFilter(Arithmetic.Q16, Q16Options.Recommended).OperationsPerOutput));
    }
}
