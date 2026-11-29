using System.Text.Json;
using System.Text.Json.Serialization;
using AI.DSP.IIR;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Analysis;

/// <summary>Фильтр из файла: имя и полиномы передаточной функции (b — числитель, a — знаменатель).</summary>
public sealed record FilterFile(string Path, string Format, string Name, double[] B, double[] A);

/// <summary>
/// Файлы фильтров DSPIIR 1.0: двоичный формат AI Framework (*.ai_fr_filter, <see cref="IIRFilter.Save"/>) и JSON
/// ({Name, A, B}, где A — знаменатель, B — числитель). Версия 1.0 записывала в JSON внутренние массивы IIRFilter,
/// то есть каждый полином дважды подряд; при чтении такие массивы делятся пополам, при записи пишутся так же.
/// </summary>
public static class FilterFiles
{
    public static readonly string[] Formats = ["ai_fr_filter", "json"];

    public static FilterFile Save(string path, string? format, string name, double[] b, double[] a)
    {
        string fmt = FormatOf(path, format);
        Check(b, a);
        string? dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (dir != null)
        {
            Directory.CreateDirectory(dir);
        }

        if (fmt == "ai_fr_filter")
        {
            new IIRFilter(new Vector(a), new Vector(b)) { Name = name }.Save(path);
        }
        else
        {
            var doc = new LegacyJson { Name = name, A = [.. a, .. a], B = [.. b, .. b] };
            File.WriteAllText(path, JsonSerializer.Serialize(doc));
        }

        return new FilterFile(System.IO.Path.GetFullPath(path), fmt, name, b, a);
    }

    public static FilterFile Load(string path, string? format)
    {
        if (!File.Exists(path))
        {
            throw new SpecificationException($"Файл фильтра не найден: {path}.");
        }

        string fmt = FormatOf(path, format);
        if (fmt == "ai_fr_filter")
        {
            IIRFilter f = IIRFilter.Load(path);
            return new FilterFile(System.IO.Path.GetFullPath(path), fmt, f.Name ?? string.Empty, Half(f.B.ToArray()), Half(f.A.ToArray()));
        }

        LegacyJson? j = JsonSerializer.Deserialize<LegacyJson>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (j?.A is not { Length: > 0 } || j.B is not { Length: > 0 })
        {
            throw new SpecificationException($"В файле {path} нет полиномов A и B фильтра.");
        }

        double[] b = Half(j.B), a = Half(j.A);
        Check(b, a);
        return new FilterFile(System.IO.Path.GetFullPath(path), fmt, j.Name ?? string.Empty, b, a);
    }

    /// <summary>Массив из двух одинаковых половин (так хранит IIRFilter) — одна половина; иначе как есть.</summary>
    public static double[] Half(double[] v)
    {
        if (v.Length % 2 == 0 && v.Length > 0)
        {
            int n = v.Length / 2;
            bool twice = true;
            for (int i = 0; i < n && twice; i++)
            {
                twice = v[i] == v[i + n];
            }

            if (twice)
            {
                return v[..n];
            }
        }

        return v;
    }

    private static string FormatOf(string path, string? format)
    {
        string fmt = (format ?? System.IO.Path.GetExtension(path).TrimStart('.')).Trim().ToLowerInvariant();
        return Formats.Contains(fmt)
            ? fmt
            : throw new SpecificationException($"Формат файла фильтра «{fmt}»: допустимо ai_fr_filter (AI Framework) или json.");
    }

    private static void Check(double[] b, double[] a)
    {
        if (b.Length == 0 || a.Length == 0 || a[0] == 0)
        {
            throw new SpecificationException("У фильтра должны быть числитель b и знаменатель a с ненулевым a[0].");
        }
    }

    private sealed class LegacyJson
    {
        [JsonPropertyName("Name")] public string? Name { get; set; }
        [JsonPropertyName("A")] public double[]? A { get; set; }
        [JsonPropertyName("B")] public double[]? B { get; set; }
        [JsonPropertyName("Threshold")] public double Threshold { get; set; } = 1e300;
    }
}
