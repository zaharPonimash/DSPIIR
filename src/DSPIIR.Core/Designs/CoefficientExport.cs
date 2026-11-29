using System.Globalization;
using System.Text;
using System.Text.Json;
using AI.DSP.IIR;
using DSPIIR.Core.Analysis;

namespace DSPIIR.Core.Designs;

/// <summary>Коэффициенты в выбранном формате: текст и (если задан путь) файл.</summary>
public sealed record ExportResult(string Format, string Kind, string Text, string? WrittenFile);

/// <summary>
/// Выгрузка коэффициентов (инструмент 5а): БИХ — SOS, b/a, нули и полюсы, Q16; схема передискретизации — таблицы Q16 звеньев.
/// Форматы: json, csv, c (заголовок), python.
/// </summary>
public static class CoefficientExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static ExportResult Export(DesignRequest request, string format, string name, string? path)
    {
        string fmt = (format ?? "json").Trim().ToLowerInvariant();
        if (fmt is not ("json" or "csv" or "c" or "python"))
        {
            throw new SpecificationException($"Формат «{format}»: допустимо json, csv, c, python.");
        }

        string text;
        string kind;
        if (request.Filter != null)
        {
            ResolvedFilter f = FilterSource.Resolve(request.Filter);
            FirmwareDesign q = DesignBuilder.FromSos(f.Sections, f.SampleRate, f.Origin);
            text = Iir(f.Sections, q.Blocks[0].Sos!, f.SampleRate, fmt, name);
            kind = "БИХ: " + f.Origin;
        }
        else
        {
            FirmwareDesign d = DesignSource.Resolve(request);
            text = Resampler(d, fmt, name);
            kind = "передискретизация: " + d.Origin;
        }

        string? written = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            written = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(written)!);
            File.WriteAllText(written, text, new UTF8Encoding(false));
        }

        return new ExportResult(fmt, kind, text, written);
    }

    private static readonly JsonSerializerOptions Compact = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private static string D(double v) => v.ToString("R", Inv);

    private static string Iir(SecondOrderSections s, long[][] q16, double fs, string fmt, string name)
    {
        double[][] sos = FilterSource.ToRows(s);
        (var b, var a) = s.ToTransferFunction();
        double[][] z = FilterAnalysis.Pairs(s.Zeros);
        double[][] p = FilterAnalysis.Pairs(s.Poles);
        switch (fmt)
        {
            case "json":
                return JsonSerializer.Serialize(new { name, sampleRate = fs, sos, b = b.ToArray(), a = a.ToArray(), zeros = z, poles = p, q16Format = "Q16 (x·2^16), строка: b0 b1 b2 a1 a2", q16 },
                    new JsonSerializerOptions { WriteIndented = true });
            case "csv":
            {
                var sb = new StringBuilder("section,b0,b1,b2,a0,a1,a2,q16_b0,q16_b1,q16_b2,q16_a1,q16_a2\n");
                for (int i = 0; i < sos.Length; i++)
                {
                    sb.Append(i).Append(',').Append(string.Join(",", sos[i].Select(D))).Append(',').Append(string.Join(",", q16[i])).Append('\n');
                }

                return sb.ToString();
            }

            case "c":
            {
                string up = name.ToUpperInvariant();
                var sb = new StringBuilder();
                sb.Append($"/* БИХ-фильтр «{name}», Fs = {D(fs)} Гц, сформирован DSPIIR. */\n#ifndef {up}_COEF_H\n#define {up}_COEF_H\n#include <stdint.h>\n");
                sb.Append($"#define {up}_SECTIONS {sos.Length}\n/* b0, b1, b2, a0, a1, a2 по звеньям */\nstatic const double {name}_sos[{sos.Length}][6] = {{\n");
                sb.Append(string.Join(",\n", sos.Select(r => "    {" + string.Join(", ", r.Select(D)) + "}"))).Append("\n};\n");
                sb.Append($"/* Q16: b0, b1, b2, a1, a2 (a0 = 1) */\nstatic const int32_t {name}_sos_q16[{sos.Length}][5] = {{\n");
                sb.Append(string.Join(",\n", q16.Select(r => "    {" + string.Join(", ", r) + "}"))).Append("\n};\n#endif\n");
                return sb.ToString();
            }

            default:
                return $"# БИХ-фильтр «{name}», Fs = {D(fs)} Гц, сформирован DSPIIR\nSAMPLE_RATE = {D(fs)}\n" +
                    $"SOS = [{string.Join(", ", sos.Select(r => "[" + string.Join(", ", r.Select(D)) + "]"))}]\n" +
                    $"B = [{string.Join(", ", b.Select(D))}]\nA = [{string.Join(", ", a.Select(D))}]\n" +
                    $"SOS_Q16 = [{string.Join(", ", q16.Select(r => "[" + string.Join(", ", r) + "]"))}]  # b0, b1, b2, a1, a2\n";
        }
    }

    private static string Resampler(FirmwareDesign d, string fmt, string name)
    {
        switch (fmt)
        {
            case "json":
                return JsonSerializer.Serialize(d, Compact);
            case "csv":
            {
                var sb = new StringBuilder("block,type,index,value_q16\n");
                for (int i = 0; i < d.Blocks.Count; i++)
                {
                    FirmwareBlock b = d.Blocks[i];
                    long[] v = b.H ?? b.C?.SelectMany(r => r).ToArray() ?? [];
                    for (int j = 0; j < v.Length; j++)
                    {
                        sb.Append(i).Append(',').Append(b.Type).Append(',').Append(j).Append(',').Append(v[j]).Append('\n');
                    }
                }

                return sb.ToString();
            }

            case "c":
            {
                var sb = new StringBuilder($"/* Таблицы Q16 схемы «{name}» ({d.Origin}), сформированы DSPIIR. */\n#include <stdint.h>\n");
                for (int i = 0; i < d.Blocks.Count; i++)
                {
                    FirmwareBlock b = d.Blocks[i];
                    if (b.H != null)
                    {
                        sb.Append($"/* звено {i}: КИХ P = {b.P}, Q = {b.Q} */\nstatic const int32_t {name}_h{i}[{b.H.Length}] = {{{string.Join(", ", b.H)}}};\n");
                    }
                    else if (b.C != null)
                    {
                        sb.Append($"/* звено {i}: Фэрроу p = {b.Order}, шаг {b.Inc} (32 дробных бита) */\nstatic const int32_t {name}_C{i}[{b.C.Length * b.C.Length}] = {{{string.Join(", ", b.C.SelectMany(r => r))}}};\n");
                    }
                    else
                    {
                        sb.Append($"/* звено {i}: {b.Type} R = {b.R}, K = {b.K} (коэффициентов нет) */\n");
                    }
                }

                return sb.ToString();
            }

            default:
                return $"# Схема «{name}» ({d.Origin}), сформирована DSPIIR\nDESIGN = {JsonSerializer.Serialize(d, Compact)}\n";
        }
    }
}
