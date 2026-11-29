using System.Text.Json;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>
/// Файлы фильтров DSPIIR 1.0 (*.ai_fr_filter и JSON) и анализ фильтра по полиномам b/a — через вызовы MCP.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class FilterFileTests(McpServer server)
{
    private static readonly object Spec = new
    {
        family = "elliptic", bandType = "lowpass", sampleRate = 600.0, passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 },
        rippleDb = 1.0, attenuationDb = 40.0,
    };

    /// <summary>Сохранение и загрузка в обоих форматах возвращают те же полиномы b/a, что дал iir_design (до 1e-15).</summary>
    [Theory]
    [InlineData("ai_fr_filter")]
    [InlineData("json")]
    public async Task SaveLoad_RoundTrip(string format)
    {
        JsonElement d = await server.Ok("iir_design", Spec);
        double[] b = D(d.GetProperty("b")), a = D(d.GetProperty("a"));
        string path = Path.Combine(Path.GetTempPath(), "dspiir-test", $"lp600.{format}");
        JsonElement s = await server.Ok("filter_save", new { path, b, a, name = "filter elliptic, freq cut 45, project test" });
        Assert.Equal(format, s.GetProperty("format").GetString());

        JsonElement l = await server.Ok("filter_load", new { path });
        Assert.Equal("filter elliptic, freq cut 45, project test", l.GetProperty("name").GetString());
        Assert.Equal(b, D(l.GetProperty("b")), (x, y) => Math.Abs(x - y) <= 1e-15);
        Assert.Equal(a, D(l.GetProperty("a")), (x, y) => Math.Abs(x - y) <= 1e-15);
    }

    /// <summary>JSON версии 1.0 хранил полиномы дважды подряд (внутренние массивы IIRFilter): загрузка берет одну копию.</summary>
    [Fact]
    public async Task Load_Version1Json_HalvesDoubledArrays()
    {
        string path = Path.Combine(Path.GetTempPath(), "dspiir-test", "v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"Name\":\"filter LowPass Butterworth, freq cut 100, project p\",\"A\":[1,-0.5,1,-0.5],\"B\":[0.25,0.25,0.25,0.25],\"Threshold\":1e300}");
        JsonElement l = await server.Ok("filter_load", new { path });
        Assert.Equal([0.25, 0.25], D(l.GetProperty("b")));
        Assert.Equal([1.0, -0.5], D(l.GetProperty("a")));
    }

    /// <summary>Анализ по b/a (перевод в звенья DesignFilter.TfToSos AIF) совпадает с анализом по звеньям: АЧХ в полосе пропускания до 1e-6 дБ.</summary>
    [Fact]
    public async Task Analyze_TransferFunction_MatchesSections()
    {
        JsonElement d = await server.Ok("iir_design", Spec);
        JsonElement bySos = await server.Ok("filter_analyze", new { sampleRate = 600.0, sos = d.GetProperty("sos"), points = 256 });
        JsonElement byBa = await server.Ok("filter_analyze", new { sampleRate = 600.0, b = d.GetProperty("b"), a = d.GetProperty("a"), points = 256 });
        double[] m1 = D(bySos.GetProperty("magnitudeDb")), m2 = D(byBa.GetProperty("magnitudeDb"));
        for (int i = 0; i < m1.Length; i++)
        {
            if (m1[i] > -60)
            {
                Assert.InRange(Math.Abs(m1[i] - m2[i]), 0, 1e-6);
            }
        }

        Assert.Equal(D(bySos.GetProperty("magnitude"))[0], D(byBa.GetProperty("magnitude"))[0], 9);
        Assert.Equal(bySos.GetProperty("poles").GetArrayLength(), byBa.GetProperty("poles").GetArrayLength());
    }

    /// <summary>Квантование возвращает нули и полюсы до и после Q16; линейная АЧХ согласована с дБ.</summary>
    [Fact]
    public async Task Quantize_ReturnsZerosPolesBothArithmetics()
    {
        JsonElement q = await server.Ok("filter_quantize", Spec);
        Assert.Equal(q.GetProperty("zeros").GetArrayLength(), q.GetProperty("zerosQuantized").GetArrayLength());
        Assert.Equal(q.GetProperty("poles").GetArrayLength(), q.GetProperty("polesQuantized").GetArrayLength());
        double db = D(q.GetProperty("magnitudeDb"))[0], lin = D(q.GetProperty("magnitude"))[0];
        Assert.Equal(db, 20 * Math.Log10(lin), 9);
    }

    private static double[] D(JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetDouble())];
}
