using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// КИХ-фильтры через вызовы MCP против scipy.signal (tools/export_fir_golden.py): kaiserord + firwin, firwin с окнами, remez.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class FirGoldenTests(McpServer server, ITestOutputHelper output)
{
    private static readonly JsonElement Golden =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "fir", "cases.json"))).RootElement.Clone();

    public static TheoryData<string> Cases()
    {
        var d = new TheoryData<string>();
        foreach (JsonElement c in Golden.GetProperty("cases").EnumerateArray())
        {
            d.Add(c.GetProperty("name").GetString()!);
        }

        return d;
    }

    private static JsonElement Case(string name) => Golden.GetProperty("cases").EnumerateArray().First(c => c.GetProperty("name").GetString() == name);

    private static double[] D(JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetDouble())];

    private Task<JsonElement> Design(JsonElement c, int taps) => server.Ok("fir_design", new
    {
        bandType = c.GetProperty("bandType").GetString(), sampleRate = c.GetProperty("sampleRate").GetDouble(),
        passEdges = D(c.GetProperty("passEdges")), stopEdges = D(c.GetProperty("stopEdges")),
        rippleDb = c.TryGetProperty("rippleDb", out JsonElement r) ? r.GetDouble() : 1.0,
        attenuationDb = c.TryGetProperty("attenuationDb", out JsonElement a) ? a.GetDouble() : 20.0,
        method = c.GetProperty("method").GetString() == "window" ? c.GetProperty("window").GetString() : c.GetProperty("method").GetString(),
        taps,
    });

    /// <summary>
    /// При той же длине коэффициенты совпадают со scipy: Кайзер, Ханн, Блэкман — до 1e-12; Хэмминг — до 1e-7 (окно Хэмминга в AIF
    /// с классическими коэффициентами есть только во float); равноволновый — по уровням: неравномерность и затухание до 0,1 дБ.
    /// Измеренные неравномерность и затухание — до 0,05 дБ от freqz.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task SameLength_MatchesScipy(string name)
    {
        JsonElement c = Case(name);
        int n = c.GetProperty("taps").GetInt32();
        JsonElement r = await Design(c, n);
        double[] h = D(r.GetProperty("h")), g = D(c.GetProperty("h"));
        Assert.Equal(g.Length, h.Length);
        double maxErr = h.Zip(g, (x, y) => Math.Abs(x - y)).Max();
        JsonElement chk = r.GetProperty("check");
        double ripple = chk.GetProperty("passbandRippleDb").GetDouble(), att = chk.GetProperty("stopbandAttenuationDb").GetDouble();
        double gr = c.GetProperty("rippleMeasuredDb").GetDouble(), ga = c.GetProperty("attenuationMeasuredDb").GetDouble();
        output.WriteLine($"{name}: N = {n}, max|h − scipy| = {maxErr:E2}, неравномерность {ripple:F4} (scipy {gr:F4}), затухание {att:F3} (scipy {ga:F3})");

        string method = c.GetProperty("method").GetString()!;
        if (method == "equiripple")
        {
            Assert.InRange(Math.Abs(ripple - gr), 0, 0.1);
            Assert.InRange(Math.Abs(att - ga), 0, 0.1);
            return;
        }

        double tol = method == "window" && c.GetProperty("window").GetString() == "hamming" ? 1e-7 : 1e-12;
        Assert.InRange(maxErr, 0, tol);
        Assert.InRange(Math.Abs(ripple - gr), 0, 0.05);
        Assert.InRange(Math.Abs(att - ga), 0, 0.05);
        if (method == "kaiser")
        {
            Assert.Equal(c.GetProperty("beta").GetDouble(), r.GetProperty("beta").GetDouble(), 12);
        }
    }

    /// <summary>По ТЗ (длина не задана): длина Кайзера по формуле равна kaiserord; если ТЗ при ней не выполнено, длина наращивается до выполнения.</summary>
    [Theory]
    [InlineData("kaiser_lp")]
    [InlineData("kaiser_hp")]
    [InlineData("kaiser_bp")]
    [InlineData("kaiser_bs")]
    public async Task BySpec_KaiserLengthAndSpecMet(string name)
    {
        JsonElement c = Case(name);
        JsonElement r = await Design(c, 0);
        output.WriteLine($"{name}: по формуле {r.GetProperty("estimatedTaps")}, итог {r.GetProperty("taps")}, {r.GetProperty("note")}");
        Assert.Equal(c.GetProperty("taps").GetInt32(), r.GetProperty("estimatedTaps").GetInt32());
        Assert.True(r.GetProperty("check").GetProperty("satisfied").GetBoolean());
        Assert.True(r.GetProperty("taps").GetInt32() >= r.GetProperty("estimatedTaps").GetInt32());
    }

    /// <summary>Равноволновый по ТЗ выполняет ТЗ и короче окна Кайзера при том же ТЗ (известное свойство Паркса — Макклеллана).</summary>
    [Fact]
    public async Task BySpec_EquirippleShorterThanKaiser()
    {
        JsonElement rows = await server.Ok("fir_order", new
        {
            bandType = "lowpass", sampleRate = 48000.0, passEdges = new[] { 4000.0 }, stopEdges = new[] { 6000.0 }, rippleDb = 0.1, attenuationDb = 60.0,
        });
        output.WriteLine(rows.ToString());
        JsonElement k = rows.EnumerateArray().First(x => x.GetProperty("method").GetString() == "kaiser");
        JsonElement e = rows.EnumerateArray().First(x => x.GetProperty("method").GetString() == "equiripple");
        JsonElement hm = rows.EnumerateArray().First(x => x.GetProperty("method").GetString() == "hamming");
        Assert.True(e.GetProperty("taps").GetInt32() < k.GetProperty("taps").GetInt32());
        Assert.Equal(JsonValueKind.Null, hm.GetProperty("taps").ValueKind); // окно Хэмминга не дает 60 дБ
    }

    /// <summary>КИХ в код для платы: одно звено fir в Q16; код C побитно совпадает с моделью DSPIIR.</summary>
    [Fact]
    public async Task Firmware_FirTaps_BitExactOnHost()
    {
        JsonElement c = Case("remez_lp");
        JsonElement r = await Design(c, 55);
        JsonElement v = await server.Ok("firmware_verify_host", new
        {
            name = "fir55", sampleRate = 48000.0, firTaps = D(r.GetProperty("h")), tones = new[] { 1000.0, 3000.0, 9000.0 }, duration = 0.05,
        });
        output.WriteLine(v.ToString());
        Assert.Equal("КИХ-фильтр, 55 коэффициентов", v.GetProperty("design").GetString());
        Assert.True(v.GetProperty("result").GetProperty("bitExact").GetBoolean());
    }

    /// <summary>
    /// Нули КИХ (41 коэффициент): N − 1 корней, в каждом H(z) = Σ h[k]·z^−k обращается в ноль (до 1e-9 от Σ|h|). Поиск корней AIF
    /// (Дюран — Кернер) сходится примерно до 45 коэффициентов; при 55 нулей нет, а примечание это объясняет (нужно в AIF, п. 23).
    /// </summary>
    [Fact]
    public async Task Zeros_AreRootsOfTransferFunction()
    {
        JsonElement longer = await Design(Case("remez_lp"), 55);
        Assert.Equal(0, longer.GetProperty("zeros").GetArrayLength());
        Assert.Contains("нули не найдены", longer.GetProperty("note").GetString());

        JsonElement r = await Design(Case("remez_lp"), 41);
        double[] h = D(r.GetProperty("h"));
        JsonElement zeros = r.GetProperty("zeros");
        Assert.Equal(40, zeros.GetArrayLength());
        double scale = h.Sum(Math.Abs);
        foreach (JsonElement z in zeros.EnumerateArray())
        {
            var q = new System.Numerics.Complex(z[0].GetDouble(), z[1].GetDouble());
            System.Numerics.Complex sum = 0, pw = 1;
            foreach (double v in h)
            {
                sum += v * pw;
                pw /= q;
            }

            Assert.InRange((sum * System.Numerics.Complex.Pow(q, h.Length - 1)).Magnitude / Math.Max(1, System.Numerics.Complex.Pow(q, h.Length - 1).Magnitude), 0, 1e-9 * scale);
        }
    }

    /// <summary>Ошибка ТЗ — понятным текстом.</summary>
    [Fact]
    public async Task WrongSpec_ReadableError()
    {
        (bool isError, string text) = await server.Call("fir_design", new
        {
            bandType = "lowpass", sampleRate = 48000.0, passEdges = new[] { 6000.0 }, stopEdges = new[] { 4000.0 },
        });
        Assert.True(isError);
        Assert.Contains("ФНЧ", text);
    }
}
