using AI.DataStructs.Algebraic;
using AI.DSP.IIR;
using DSPIIR.Core.Iir;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Analysis;

/// <summary>
/// Фильтр для анализа: готовые звенья SOS или параметры расчета (как у iir_design / biquad_design).
/// </summary>
/// <param name="SampleRate">Частота дискретизации, Гц.</param>
/// <param name="Sos">Звенья [b0, b1, b2, a0, a1, a2]; если заданы, остальные поля, кроме ТЗ для проверки, не нужны.</param>
/// <param name="Family">Тип БИХ (для расчета по ТЗ или по порядку).</param>
/// <param name="BandType">Вид полосы.</param>
/// <param name="PassEdges">Границы пропускания, Гц.</param>
/// <param name="StopEdges">Границы задерживания, Гц.</param>
/// <param name="RippleDb">Неравномерность, дБ.</param>
/// <param name="AttenuationDb">Затухание, дБ.</param>
/// <param name="Order">Порядок (0 — по ТЗ).</param>
/// <param name="Cutoff">Частоты среза при заданном порядке, Гц.</param>
/// <param name="B">Числитель передаточной функции (не поддерживается до появления tf2sos в AIF).</param>
/// <param name="A">Знаменатель передаточной функции.</param>
public sealed record FilterInput(double SampleRate, double[][]? Sos = null, string? Family = null, string? BandType = null,
    double[]? PassEdges = null, double[]? StopEdges = null, double RippleDb = 1, double AttenuationDb = 40, int Order = 0,
    double[]? Cutoff = null, double[]? B = null, double[]? A = null);

/// <summary>Разрешенный фильтр: звенья и (если было задано) ТЗ для проверки.</summary>
public sealed record ResolvedFilter(SecondOrderSections Sections, double SampleRate, IirSpecification? Specification, string Origin);

/// <summary>Приведение входа инструмента к звеньям SOS AIF.</summary>
public static class FilterSource
{
    public static ResolvedFilter Resolve(FilterInput f)
    {
        if (!(f.SampleRate > 0))
        {
            throw new SpecificationException($"Частота дискретизации должна быть положительной, дано {f.SampleRate} Гц.");
        }

        bool hasSpec = f.BandType != null && f.PassEdges is { Length: > 0 } && f.StopEdges is { Length: > 0 };
        IirSpecification? spec = hasSpec
            ? IirService.ToSpecification(new IirSpec(f.BandType!, f.SampleRate, f.PassEdges!, f.StopEdges!, f.RippleDb, f.AttenuationDb))
            : null;

        if (f.Sos is { Length: > 0 })
        {
            return new ResolvedFilter(FromRows(f.Sos), f.SampleRate, spec, $"заданные звенья SOS ({f.Sos.Length})");
        }

        if (f.B is { Length: > 0 })
        {
            throw new SpecificationException("не реализовано: анализ фильтра, заданного полиномами b/a (в том числе КИХ). " +
                "В AIF нет перевода b/a в звенья SOS (tf2sos); задайте фильтр звеньями sos или параметрами расчета.");
        }

        if (string.IsNullOrWhiteSpace(f.Family) || string.IsNullOrWhiteSpace(f.BandType))
        {
            throw new SpecificationException("Задайте фильтр: звенья sos или тип family и вид полосы bandType с ТЗ (passEdges, stopEdges) либо порядком (order, cutoff).");
        }

        IirFilterDesign d;
        if (f.Order > 0)
        {
            if (f.Cutoff is not { Length: > 0 })
            {
                throw new SpecificationException("При заданном порядке нужна частота среза cutoff, Гц.");
            }

            d = IirDesign.Design(IirService.ParseFamily(f.Family), IirService.ParseBand(f.BandType), f.Order, f.SampleRate, new Vector(f.Cutoff),
                f.RippleDb, f.AttenuationDb);
        }
        else
        {
            d = spec == null
                ? throw new SpecificationException("Задайте ТЗ (passEdges и stopEdges) или порядок order с частотой среза cutoff.")
                : IirDesign.Design(IirService.ParseFamily(f.Family), spec);
        }

        return new ResolvedFilter(d.Sections, f.SampleRate, spec, $"{f.Family}, {f.BandType}, порядок {d.Order}");
    }

    /// <summary>Звенья из строк [b0, b1, b2, a0, a1, a2].</summary>
    public static SecondOrderSections FromRows(double[][] rows)
    {
        var m = new double[rows.Length, 6];
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Length != 6)
            {
                throw new SpecificationException($"Звено {i + 1}: нужно 6 чисел [b0, b1, b2, a0, a1, a2], дано {rows[i].Length}.");
            }

            if (rows[i][3] == 0)
            {
                throw new SpecificationException($"Звено {i + 1}: a0 не может быть нулем.");
            }

            for (int j = 0; j < 6; j++)
            {
                m[i, j] = rows[i][j];
            }
        }

        return new SecondOrderSections(new Matrix(m));
    }

    /// <summary>Строки звеньев из SOS AIF.</summary>
    public static double[][] ToRows(SecondOrderSections s)
    {
        Matrix m = s.Coefficients;
        return [.. Enumerable.Range(0, m.Height).Select(i => Enumerable.Range(0, 6).Select(j => m[i, j]).ToArray())];
    }
}
