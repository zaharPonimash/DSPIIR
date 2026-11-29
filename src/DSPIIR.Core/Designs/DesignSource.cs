using System.Text.Json;
using DSPIIR.Core.Analysis;
using DSPIIR.Core.Resampling;

namespace DSPIIR.Core.Designs;

/// <summary>
/// Что генерировать: одно из — design.json Python-версии; структура методологии (structure); схема этапа 1 (scheme);
/// БИХ-фильтр (filter). Частоты в герцах.
/// </summary>
public sealed record DesignRequest(
    string? DesignPath = null,
    string? Structure = null,
    string? Scheme = null,
    int SourceRate = 0,
    int TargetRate = 0,
    double Band = 0,
    double AttenuationDb = 80,
    int CicStages = 4,
    int CorrectorTaps = 31,
    int FarrowOrder = 3,
    int M = 2,
    int L2 = 31,
    IReadOnlyList<ChainStage>? Stages = null,
    FilterInput? Filter = null);

public static class DesignSource
{
    public static FirmwareDesign Resolve(DesignRequest r)
    {
        int given = new[] { r.DesignPath != null, r.Structure != null, r.Scheme != null, r.Filter != null }.Count(x => x);
        if (given != 1)
        {
            throw new SpecificationException("Задайте ровно одно: designPath (design.json Python-версии), structure (ПФ, Ф, ПФM+Ф, ИГФ+К+Ф, ИГФ+К+ПФ, ПФ+ПФ), " +
                "scheme (polyphase, cic_corrector_farrow, chain) или БИХ-фильтр (sampleRate и sos либо параметры расчета).");
        }

        if (r.DesignPath != null)
        {
            if (!File.Exists(r.DesignPath))
            {
                throw new SpecificationException($"Файл описания схемы не найден: {r.DesignPath}.");
            }

            if (r.SourceRate <= 0)
            {
                throw new SpecificationException("Для design.json нужна частота входа sourceRate, Гц (в файле ее нет).");
            }

            FirmwareDesign d = JsonSerializer.Deserialize<FirmwareDesign>(File.ReadAllText(r.DesignPath))
                ?? throw new SpecificationException("Файл описания схемы пуст.");
            return new FirmwareDesign { Blocks = d.Blocks, SourceRate = r.SourceRate, Origin = "design.json: " + Path.GetFileName(Path.GetDirectoryName(r.DesignPath)) };
        }

        if (r.Filter is { B.Length: > 0 } fir && (fir.A is null || fir.A.Length == 0 || fir.A is [1.0]))
        {
            // КИХ: одно звено fir (P = Q = 1) с коэффициентами в Q16 — без перевода в звенья через корни длинного полинома
            if (!(fir.SampleRate > 0))
            {
                throw new SpecificationException("Для КИХ-фильтра нужна частота дискретизации sampleRate, Гц.");
            }

            return DesignBuilder.FromFir(fir.B, fir.SampleRate);
        }

        if (r.Filter != null)
        {
            ResolvedFilter f = FilterSource.Resolve(r.Filter);
            return DesignBuilder.FromSos(f.Sections, f.SampleRate, f.Origin);
        }

        if (r.Structure != null)
        {
            return DesignBuilder.Build(r.Structure, r.SourceRate, r.TargetRate, r.Band, r.AttenuationDb, r.CicStages, r.CorrectorTaps, r.FarrowOrder, r.M, r.L2);
        }

        return ResamplerBuilder.NormalizeScheme(r.Scheme) switch
        {
            "polyphase" => DesignBuilder.Build("ПФ", r.SourceRate, r.TargetRate, r.Band, a: r.AttenuationDb),
            "cic_corrector_farrow" => DesignBuilder.Build("ИГФ+К+Ф", r.SourceRate, r.TargetRate, r.Band, k: r.CicStages, o: r.CorrectorTaps, p: r.FarrowOrder),
            _ => DesignBuilder.FromChain(new ResamplerSpec("chain", r.SourceRate, r.TargetRate, r.Band, Stages: r.Stages)),
        };
    }

    /// <summary>Краткое описание звеньев (без таблиц коэффициентов).</summary>
    public static IReadOnlyList<Dictionary<string, object>> Summary(FirmwareDesign d)
    {
        Rational[] rates = DesignModel.StageRates(d);
        return [.. d.Blocks.Select((b, i) =>
        {
            var x = new Dictionary<string, object>
            {
                ["type"] = b.Type,
                ["title"] = b.Type switch
                {
                    "cic_dec" => "ИГФ, понижение",
                    "cic_int" => "ИГФ, повышение",
                    "fir" => b.P == 1 && b.Q == 1 ? "КИХ-фильтр (корректор)" : "Полифазный КИХ P/Q",
                    "farrow" => "Фильтр Фэрроу",
                    "sos" => "БИХ, звенья SOS",
                    _ => b.Type,
                },
                ["inputRate"] = d.SourceRate * (i == 0 ? 1.0 : rates[i - 1].Value),
                ["outputRate"] = d.SourceRate * rates[i].Value,
            };
            if (b.R != null) { x["R"] = b.R; x["K"] = b.K!; }
            if (b.P != null) { x["P"] = b.P; x["Q"] = b.Q!; x["taps"] = b.H!.Length; }
            if (b.Order != null) { x["p"] = b.Order; x["inc"] = b.Inc!; x["hist"] = b.Hist!; }
            if (b.Sos != null) { x["sections"] = b.Sos.Length; }
            return x;
        })];
    }
}
