using System.Text.Json;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>
/// Анализ и моделирование через вызовы MCP против scipy.signal (sosfreqz, group_delay, sos2zpk, sosfilt) и numpy.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class AnalysisGoldenTests(McpServer server)
{
    public static TheoryData<int> Cases()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Golden.Root.GetProperty("analysis").GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    private static JsonElement Case(int i) => Golden.Root.GetProperty("analysis")[i];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Analyze_MatchesScipy(int index)
    {
        JsonElement g = Case(index);
        JsonElement r = await server.Ok("filter_analyze", new { sampleRate = g.Num("fs"), sos = g.GetProperty("sos").Matrix(), points = 64, responseLength = 64 });

        double[] magE = g.GetProperty("mag_db").Doubles(), magA = r.GetProperty("magnitudeDb").Doubles();
        double[] phE = g.GetProperty("phase").Doubles(), phA = r.GetProperty("phaseRad").Doubles();
        double[] gdE = g.GetProperty("group_delay").Doubles(), gdA = r.GetProperty("groupDelaySamples").Doubles();
        Assert.Equal(g.GetProperty("freqs").Doubles(), r.GetProperty("frequencies").Doubles(), (x, y) => Math.Abs(x - y) < 1e-9);
        for (int i = 0; i < magE.Length; i++)
        {
            if (magE[i] < -150)
            {
                continue;   // нули на единичной окружности: обе стороны дают «минус бесконечность»
            }

            Assert.True(Math.Abs(magE[i] - magA[i]) < 1e-9, $"АЧХ, точка {i}: {magA[i]} против {magE[i]}");

            // ФЧХ сравнивается по модулю 2π: развертка на скачках через нули может разойтись на целый оборот
            double dp = Math.IEEERemainder(phE[i] - phA[i], 2 * Math.PI);
            Assert.True(Math.Abs(dp) < 1e-8, $"ФЧХ, точка {i}: {phA[i]} против {phE[i]}");
            // scipy.group_delay считает по перемноженным полиномам и теряет точность там, где АЧХ мала (ФВЧ у нуля частоты);
            // AIF считает по звеньям. Сравнение — где АЧХ выше −60 дБ.
            if (magE[i] > -60)
            {
                Assert.True(Math.Abs(gdE[i] - gdA[i]) <= 1e-6 * Math.Max(1, Math.Abs(gdE[i])), $"ГВЗ, точка {i}: {gdA[i]} против {gdE[i]}");
            }
        }

        AssertClose(g.GetProperty("impulse").Doubles(), r.GetProperty("impulse").Doubles(), 1e-12, "импульсная");
        AssertClose(g.GetProperty("step").Doubles(), r.GetProperty("step").Doubles(), 1e-10, "переходная");
        AssertSameRoots(g.GetProperty("poles").Matrix(), r.GetProperty("poles").Matrix(), "полюсы");
        AssertSameRoots(g.GetProperty("zeros").Matrix(), r.GetProperty("zeros").Matrix(), "нули");
        Assert.True(r.GetProperty("stable").GetBoolean());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Quantize_MatchesNumpy(int index)
    {
        JsonElement g = Case(index);
        JsonElement r = await server.Ok("filter_quantize", new { sampleRate = g.Num("fs"), sos = g.GetProperty("sos").Matrix() });
        long[][] expected = [.. g.GetProperty("q16").EnumerateArray().Select(row => row.EnumerateArray().Select(v => v.GetInt64()).ToArray())];
        long[][] actual = [.. r.GetProperty("quantizedSos").EnumerateArray().Select(row => row.EnumerateArray().Select(v => v.GetInt64()).ToArray())];

        // numpy.round — к четному на точной половине, AIF — к ближайшему от нуля: допускается разница в младший разряд
        int ties = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            for (int j = 0; j < 6; j++)
            {
                long d = Math.Abs(expected[i][j] - actual[i][j]);
                Assert.True(d <= 1, $"звено {i}, коэффициент {j}: {actual[i][j]} против {expected[i][j]}");
                ties += (int)d;
            }
        }

        Assert.True(ties <= 1);
        Assert.True(Math.Abs(r.Num("maxPoleRadiusQuantized") - g.Num("q16_max_pole_radius")) < 1e-6 + (ties * 1e-4));
        Assert.True(r.Num("maxCoefficientError") <= 0.5 / 65536 + 1e-15);
        Assert.True(r.Num("outputSnrDb") > 40, $"ОСШ квантования выхода {r.Num("outputSnrDb")} дБ");
        Assert.True(r.GetProperty("notImplemented").GetArrayLength() > 0);
    }

    [Theory]
    [InlineData("q15")]
    [InlineData("q31")]
    [InlineData("float32")]
    public async Task Quantize_OtherFormats_ReportNotImplemented(string arithmetic)
    {
        (bool isError, string text) = await server.Call("filter_quantize", new
        {
            sampleRate = 600.0, family = "elliptic", bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 }, arithmetic,
        });
        Assert.True(isError);
        Assert.Contains("не реализовано", text);
    }

    /// <summary>КИХ, заданный числителем b (a = 1): усиление 0 дБ на нулевой частоте, двойной нуль на частоте Найквиста.</summary>
    [Fact]
    public async Task Analyze_FirByNumerator()
    {
        JsonElement r = await server.Ok("filter_analyze", new { sampleRate = 8000.0, b = new[] { 0.25, 0.5, 0.25 }, a = new[] { 1.0 }, points = 65 });
        Assert.InRange(r.GetProperty("dcGainDb").GetDouble(), -1e-9, 1e-9);
        double[] lin = [.. r.GetProperty("magnitude").EnumerateArray().Select(v => v.GetDouble())];
        Assert.InRange(lin[^1], 0, 1e-9);
        Assert.True(r.GetProperty("stable").GetBoolean());
    }

    [Fact]
    public async Task Analyze_DesignBySpec_ChecksSpec()
    {
        JsonElement r = await server.Ok("filter_analyze", new
        {
            sampleRate = 600.0, family = "elliptic", bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 }, rippleDb = 1.0, attenuationDb = 40.0,
        });
        Assert.True(r.GetProperty("check").GetProperty("satisfied").GetBoolean());
        Assert.Equal(3, r.GetProperty("sectionCount").GetInt32());
    }

    /// <summary>signal_simulate для системы передискретизации дает тот же D_N, что resampler_simulate (таблица 3.4).</summary>
    [Fact]
    public async Task Simulate_Resampler_SameAsResamplerSimulate()
    {
        JsonElement row = Golden.Root.GetProperty("compare_main")[0];
        JsonElement r = await server.Ok("signal_simulate", new
        {
            signal = "wide", duration = 1.0, scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 48000, band = 20000.0,
        });
        Assert.InRange(r.Num("quantizationNoiseVariance"), row.Num("syn_DN") * 0.995, row.Num("syn_DN") * 1.005);
        Assert.Equal(48000, r.Num("outputRate"), 6);
        double[] peaks = [.. r.GetProperty("outputSpectrum").GetProperty("peaks").EnumerateArray().Select(p => p[0].GetDouble())];
        foreach (double tone in new[] { 1000.0, 5000, 11000, 17000, 19500 })
        {
            Assert.Contains(peaks, f => Math.Abs(f - tone) <= 48000.0 / 8192);
        }
    }

    [Fact]
    public async Task Simulate_Wav_ThroughFilter()
    {
        JsonElement w = Golden.Root.GetProperty("wav");
        string path = Path.Combine(AppContext.BaseDirectory, "Golden", w.GetProperty("file").GetString()!);
        string outPath = Path.Combine(Path.GetTempPath(), $"dspiir-{Guid.NewGuid():N}.wav");
        try
        {
            JsonElement r = await server.Ok("signal_simulate", new
            {
                wavPath = path, sampleRate = 8000.0, family = "butterworth", bandType = "lowpass", order = 4, cutoff = new[] { 2000.0 }, outputWav = outPath,
            });
            Assert.Equal(w.GetProperty("n").GetInt32(), r.GetProperty("inputSamples").GetInt32());
            double[][] peaks = r.GetProperty("inputSpectrum").GetProperty("peaks").Matrix();
            double top = peaks.OrderByDescending(p => p[1]).First()[0];
            Assert.True(Math.Abs(top - 1000) <= 8000.0 / 2048, $"пик {top} Гц");
            Assert.True(r.Num("quantizationSnrDb") > 60);
            Assert.True(File.Exists(outPath) && new FileInfo(outPath).Length > 4000 * 2);
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    [Fact]
    public async Task Simulate_WavRateMismatch_ReadableError()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Golden", "tone_1k_8k.wav");
        (bool isError, string text) = await server.Call("signal_simulate", new
        {
            wavPath = path, sampleRate = 48000.0, family = "butterworth", bandType = "lowpass", order = 4, cutoff = new[] { 2000.0 },
        });
        Assert.True(isError);
        Assert.Contains("Частота файла 8000 Гц не совпадает", text);
    }

    private static void AssertClose(double[] e, double[] a, double tol, string what)
    {
        Assert.Equal(e.Length, a.Length);
        for (int i = 0; i < e.Length; i++)
        {
            Assert.True(Math.Abs(e[i] - a[i]) <= tol * Math.Max(1, Math.Abs(e[i])), $"{what}, отсчет {i}: {a[i]} против {e[i]}");
        }
    }

    /// <summary>Наборы корней совпадают: каждому эталонному корню находится свой ближайший.</summary>
    private static void AssertSameRoots(double[][] e, double[][] a, string what)
    {
        // Звено первого порядка scipy.sos2zpk дает с парой «нуль и полюс в начале координат» (они сокращаются), AIF — без нее.
        e = [.. e.Where(z => Math.Abs(z[0]) + Math.Abs(z[1]) > 1e-12)];
        a = [.. a.Where(z => Math.Abs(z[0]) + Math.Abs(z[1]) > 1e-12)];
        Assert.Equal(e.Length, a.Length);
        var left = a.ToList();
        foreach (double[] z in e)
        {
            double[] best = left.OrderBy(c => Math.Abs(c[0] - z[0]) + Math.Abs(c[1] - z[1])).First();
            Assert.True(Math.Abs(best[0] - z[0]) + Math.Abs(best[1] - z[1]) < 1e-7, $"{what}: нет пары для {z[0]} {z[1]}");
            left.Remove(best);
        }
    }
}
