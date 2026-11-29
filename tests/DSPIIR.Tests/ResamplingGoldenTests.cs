using System.Text.Json;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>
/// Числа главы 3 через вызовы MCP: compare.json (таблицы 3.2–3.4) и motion.json (п. 3.3).
/// Допуски задачи: ОСШ ±0,01 дБ, D_N ±0,5 %, операции точно.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class ResamplingGoldenTests(McpServer server)
{
    public static TheoryData<int, int> Scenarios()
    {
        var data = new TheoryData<int, int>();
        foreach (JsonElement r in Golden.Root.GetProperty("compare_main").EnumerateArray())
        {
            data.Add(r.GetProperty("Fs").GetInt32(), r.GetProperty("Ft").GetInt32());
        }

        return data;
    }

    private static JsonElement Row(int fs, int ft) => Golden.Root.GetProperty("compare_main").EnumerateArray()
        .First(r => r.GetProperty("Fs").GetInt32() == fs && r.GetProperty("Ft").GetInt32() == ft);

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task CicCorrectorFarrow_MatchesCompareJson(int fs, int ft)
    {
        JsonElement row = Row(fs, ft);
        JsonElement r = await server.Ok("resampler_simulate", new
        {
            scheme = "cic_corrector_farrow", sourceRate = fs, targetRate = ft, band = 20000, signal = "wide", duration = 1.0, q16Rules = "author",
            cicStages = row.GetProperty("K").GetInt32(), correctorTaps = row.GetProperty("O").GetInt32(),
        });

        double snr = r.Num("snrVsStandardDb");
        Assert.InRange(snr, row.Num("syn_SNR") - 0.01, row.Num("syn_SNR") + 0.01);

        double dn = r.Num("quantizationNoiseVariance");
        Assert.InRange(dn, row.Num("syn_DN") * 0.995, row.Num("syn_DN") * 1.005);

        JsonElement ops = r.GetProperty("system").GetProperty("operationsPerSecond");
        Assert.Equal(row.Num("syn_mults"), ops.Num("multiplications"), 0);
        Assert.Equal(row.Num("syn_ops"), ops.Num("total"), 0);
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Polyphase_MultiplicationsMatchCompareJson(int fs, int ft)
    {
        JsonElement row = Row(fs, ft);
        JsonElement r = await server.Ok("resampler_design", new { scheme = "polyphase", sourceRate = fs, targetRate = ft, band = 20000 });
        Assert.Equal(row.Num("pph_mults"), r.GetProperty("operationsPerSecond").Num("multiplications"), 0);
    }

    /// <summary>D_N стандартной схемы (таблица 3.4): допуск задачи 0,5 % (фактически совпадает до 10⁻¹⁴).</summary>
    [Theory]
    [InlineData(384000, 48000)]
    [InlineData(48000, 44100)]
    public async Task Polyphase_QuantizationNoiseMatchesTable34(int fs, int ft)
    {
        JsonElement row = Row(fs, ft);
        JsonElement r = await server.Ok("resampler_simulate", new { scheme = "polyphase", sourceRate = fs, targetRate = ft, band = 20000, duration = 1.0 });
        Assert.InRange(r.Num("quantizationNoiseVariance"), row.Num("pph_DN") * 0.995, row.Num("pph_DN") * 1.005);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("snrVsStandardDb").ValueKind);
    }

    /// <summary>Своя цепочка из тех же звеньев, что схема рис. 3.1 для 384 в 48 кГц, дает те же числа.</summary>
    [Fact]
    public async Task Chain_EqualsCicCorrectorFarrow()
    {
        JsonElement row = Row(384000, 48000);
        JsonElement r = await server.Ok("resampler_simulate", new
        {
            scheme = "chain", sourceRate = 384000, targetRate = 48000, band = 20000, duration = 1.0,
            stages = new object[]
            {
                new { type = "cic_decimator", factor = 8, cicStages = 4 },
                new { type = "corrector", factor = 8, cicStages = 4, taps = 31 },
            },
        });
        Assert.InRange(r.Num("snrVsStandardDb"), row.Num("syn_SNR") - 0.01, row.Num("syn_SNR") + 0.01);
        Assert.Equal(row.Num("syn_mults"), r.GetProperty("system").GetProperty("operationsPerSecond").Num("multiplications"), 0);
        Assert.Equal(2, r.GetProperty("system").GetProperty("blocks").GetArrayLength());
    }

    [Fact]
    public async Task MovingSource_MatchesMotionJson()
    {
        JsonElement m = Golden.Root.GetProperty("motion");
        JsonElement p = m.GetProperty("params");
        JsonElement r = await server.Ok("moving_source_simulate", new
        {
            sampleRate = p.Num("FS"), propagationSpeed = p.Num("C"), range0 = p.Num("R0"), velocity = p.Num("V"),
            acceleration = p.Num("ACC"), jerk = p.Num("JERK"), duration = p.Num("DUR"), fractionBits = 32, rebindPeriod = 256,
        });
        Assert.InRange(r.Num("snrDb"), m.Num("SNR") - 0.01, m.Num("SNR") + 0.01);
        Assert.Equal(p.Num("drift_samples"), r.Num("driftSamples"), 1);
    }
}
