using AI.DataStructs.Algebraic;
using AI.BackEnds.DSP.NWaves.Filters.Base;
using AI.BackEnds.DSP.NWaves.Filters.Fda;
using AI.BackEnds.DSP.NWaves.Signals;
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
/// <param name="B">Числитель передаточной функции (переводится в звенья SOS).</param>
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
            double[] a = f.A is { Length: > 0 } ? f.A : [1.0];
            if (a[0] == 0)
            {
                throw new SpecificationException("Первый коэффициент знаменателя a[0] не может быть нулем.");
            }

            return new ResolvedFilter(FromTransferFunction(f.B, a), f.SampleRate, spec,
                $"передаточная функция b/a (порядок числителя {f.B.Length - 1}, знаменателя {a.Length - 1})");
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

    /// <summary>Звенья SOS из полиномов b/a: нули и полюсы передаточной функции группируются в звенья (DesignFilter.TfToSos AIF, как zpk2sos).</summary>
    public static SecondOrderSections FromTransferFunction(double[] b, double[] a)
    {
        // Полиномы по степеням z^-1 одинаковой длины: недостающие старшие степени — нули (для КИХ a = [1] дает полюсы в нуле).
        // TfToSos AIF ждет корни у обоих полиномов; при a = [1] без дополнения он падает (NullReferenceException).
        int n = Math.Max(Math.Max(b.Length, a.Length), 2);
        b = [.. b, .. new double[n - b.Length]];
        a = [.. a, .. new double[n - a.Length]];
        var tf = new TransferFunction(b, a);
        if (b[0] != 0)
        {
            // Корни ищутся численно: кратный корень (например двойной нуль в −1 у КИХ [0,25; 0,5; 0,25]) приходит парой
            // −1 ± 8·10⁻⁹i, не строго сопряженной, и TfToSos ее отвергает. Почти вещественные корни делаются вещественными,
            // пары — строго сопряженными; усиление b[0]/a[0] сохраняется.
            // TfToZp AIF сходится только для приведенного полинома: делим на старший коэффициент
            tf = new TransferFunction(Conjugate(Roots(b)), Conjugate(Roots(a)), b[0] / a[0]);
        }

        TransferFunction[] sections = DesignFilter.TfToSos(tf);
        double[][] rows = [.. sections.Select(s => Pad3(s.Numerator).Concat(Pad3(s.Denominator)).ToArray())];
        return FromRows(rows);
    }

    /// <summary>Корни полинома по степеням z^-1 (TfToZp AIF после деления на старший коэффициент).</summary>
    private static ComplexDiscreteSignal Roots(double[] p) => TransferFunction.TfToZp([.. p.Select(v => v / p[0])], 20000);

    /// <summary>Корни с мнимой частью меньше 1e-6·max(1, |z|) — вещественные; остальные с im &gt; 0 в паре с ближайшим im &lt; 0, пара строго сопряжена.</summary>
    private static ComplexDiscreteSignal Conjugate(ComplexDiscreteSignal roots)
    {
        var z = roots.Real.Zip(roots.Imag, (re, im) => new System.Numerics.Complex(re, im)).ToList();
        var result = new List<System.Numerics.Complex>();
        var upper = new List<System.Numerics.Complex>();
        var lower = new List<System.Numerics.Complex>();
        foreach (System.Numerics.Complex c in z)
        {
            if (Math.Abs(c.Imaginary) < 1e-6 * Math.Max(1, c.Magnitude))
            {
                result.Add(new System.Numerics.Complex(c.Real, 0));
            }
            else
            {
                (c.Imaginary > 0 ? upper : lower).Add(c);
            }
        }

        foreach (System.Numerics.Complex u in upper)
        {
            if (lower.Count == 0)
            {
                result.Add(new System.Numerics.Complex(u.Real, 0));
                continue;
            }

            System.Numerics.Complex l = lower.MinBy(x => (x - System.Numerics.Complex.Conjugate(u)).Magnitude);
            lower.Remove(l);
            var c = new System.Numerics.Complex((u.Real + l.Real) / 2, (u.Imaginary - l.Imaginary) / 2);
            result.Add(c);
            result.Add(System.Numerics.Complex.Conjugate(c));
        }

        result.AddRange(lower.Select(l => new System.Numerics.Complex(l.Real, 0)));
        return new ComplexDiscreteSignal(1, result.Select(c => c.Real), result.Select(c => c.Imaginary));
    }

    private static double[] Pad3(double[] p) => [.. p.Concat(Enumerable.Repeat(0.0, Math.Max(0, 3 - p.Length))).Take(3)];

    /// <summary>Строки звеньев из SOS AIF.</summary>
    public static double[][] ToRows(SecondOrderSections s)
    {
        Matrix m = s.Coefficients;
        return [.. Enumerable.Range(0, m.Height).Select(i => Enumerable.Range(0, 6).Select(j => m[i, j]).ToArray())];
    }
}
