using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Спектры тракта: о тракте судят по тонам в полосе B. Тоны вне полосы (сигнал Ш при B = 4 кГц) дают на выходе зеркальные
/// составляющие — это свойство сигнала, а не тракта; у оптимального тракта на тонах в полосе вне полосы чисто.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class SpectraTests(McpServer server, ITestOutputHelper output)
{
    private static (double F, double Db)[] Peaks(JsonElement spectrum) =>
        [.. spectrum.GetProperty("peaks").EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble()))];

    /// <summary>ТЗ 1 диссертации: спектр выхода оптимального тракта — пять тонов в полосе, вне полосы ничего выше −60 дБ.</summary>
    [Fact]
    public async Task Synthesis_SpectraOfChosen_CleanOutsideBand()
    {
        JsonElement r = await server.Ok("resampler_synthesize", new { sourceRate = 384000, targetRate = 44100, band = 4000, snrDb = 60, board = "rp2040", language = "c_pico_sdk", plots = false });
        JsonElement sp = r.GetProperty("spectra");
        Assert.Equal([300, 700, 1500, 2600, 3900], sp.GetProperty("tones").EnumerateArray().Select(t => t.GetDouble()));
        (double F, double Db)[] peaks = Peaks(sp.GetProperty("outputQ16"));
        output.WriteLine(string.Join("; ", peaks.Select(p => $"{p.F:0} Гц {p.Db:0.0} дБ")));
        Assert.Equal(5, peaks.Count(p => p.F <= 4000 && p.Db > -3));
        Assert.DoesNotContain(peaks, p => p.F > 4100 && p.Db > -60);
        Assert.Equal(64, sp.GetProperty("outputHeadQ16").GetArrayLength());
    }

    /// <summary>Тот же ручной тракт (ИГФ+К+Ф, B = 4 кГц): сигнал Ш дает зеркальные составляющие, тоны в полосе — нет.</summary>
    [Fact]
    public async Task BandSignal_NoImages_WideSignal_Images()
    {
        object Args(string signal) => new { scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 44100, band = 4000, signal, duration = 1, cicStages = 4, correctorTaps = 31, farrowOrder = 3, plots = false };
        (double F, double Db)[] wide = Peaks((await server.Ok("signal_simulate", Args("wide"))).GetProperty("outputSpectrumQ16"));
        (double F, double Db)[] band = Peaks((await server.Ok("signal_simulate", Args("band"))).GetProperty("outputSpectrumQ16"));
        output.WriteLine("Ш: " + string.Join("; ", wide.Select(p => $"{p.F:0} Гц {p.Db:0.0} дБ")));
        output.WriteLine("в полосе: " + string.Join("; ", band.Select(p => $"{p.F:0} Гц {p.Db:0.0} дБ")));
        Assert.Contains(wide, p => p.F is > 6000 and < 8000 && p.Db > -40);   // зеркальная составляющая тона вне полосы
        Assert.Equal(5, band.Count(p => p.F <= 4000 && p.Db > -3));
        Assert.DoesNotContain(band, p => p.F > 4100 && p.Db > -60);
    }

    /// <summary>Параметры ручной схемы доходят до моделирования спектров: степень Фэрроу меняет уровень зеркальных составляющих.</summary>
    [Fact]
    public async Task ManualParameters_AffectSpectrum()
    {
        async Task<double> Worst(int p)
        {
            JsonElement r = await server.Ok("signal_simulate", new { scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 44100, band = 4000, signal = "band", duration = 1, farrowOrder = p, plots = false });
            (double F, double Db)[] peaks = Peaks(r.GetProperty("outputSpectrum"));
            return peaks.Where(x => x.F > 4100).Select(x => x.Db).DefaultIfEmpty(-80).Max();
        }

        double p1 = await Worst(1), p5 = await Worst(5);
        output.WriteLine($"вне полосы: p = 1 — {p1:0.0} дБ, p = 5 — {p5:0.0} дБ");
        Assert.True(p1 > p5 + 10, $"p = 1: {p1}, p = 5: {p5}");
    }

    [Fact]
    public async Task BandSignal_ResamplerSimulate_Accepted()
    {
        JsonElement r = await server.Ok("resampler_simulate", new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 4000, signal = "band", duration = 0.2, plots = false });
        Assert.True(r.ToString().Length > 100);
    }
}
