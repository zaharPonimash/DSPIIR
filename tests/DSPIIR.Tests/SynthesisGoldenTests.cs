using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Синтез тракта ПЧД через вызовы MCP против Python-версии srcsynth на восьми ТЗ диссертации
/// (tools/export_synth_golden.py: design.synthesize без предварительного отсева и report.json запусков experiments/srcsynth_runs).
/// </summary>
[Collection(McpCollection.Name)]
public sealed class SynthesisGoldenTests(McpServer server, ITestOutputHelper output)
{
    private static readonly JsonElement Golden =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "synth", "cases.json"))).RootElement.Clone();

    public static TheoryData<int> Runs() => [1, 2, 3, 4, 5, 6, 7, 8];

    private static JsonElement Case(int run) => Golden.GetProperty("cases").EnumerateArray().First(c => c.GetProperty("run").GetInt32() == run);

    private static string Key(string structure, JsonElement prm) =>
        structure + " " + string.Join(", ", prm.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.Value}"));

    private async Task<JsonElement> Synthesize(JsonElement spec) => await server.Ok("resampler_synthesize", new
    {
        sourceRate = spec.GetProperty("Fs").GetInt32(), targetRate = spec.GetProperty("Ft").GetInt32(), band = spec.GetProperty("band").GetInt32(),
        snrDb = spec.GetProperty("snr_db").GetDouble(), board = spec.GetProperty("platform").GetString(), language = spec.GetProperty("language").GetString(),
        prescreen = false, // сетка сверяется целиком; отсев по функционалу — в PrescreenGoldenTests
    });

    /// <summary>
    /// Правила 1 и 2 отсеивают те же варианты, что Python; такты и память смоделированных вариантов совпадают до 1e-9;
    /// ОСШ модели — не ниже Python больше чем на 2 дБ и не выше больше чем на 2 дБ; выше 65 дБ — до +12 дБ (умножение автора в модели
    /// экспериментов Python добавляет шум: ПФ+ПФ A = 80 при 384 → 48 кГц 71,0 дБ против 81,3 у кода C, ПФM+Ф 81 против 88); исключение — ИГФ+К+ПФ с K = 3 (модель экспериментов Python компенсирует задержку ИГФ
    /// K(R − 1)/2 = 10,5 отсчета целым числом и теряет полотсчета: 34,7 дБ вместо 74–77 дБ у кода C).
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public async Task Grid_MatchesPython(int run)
    {
        JsonElement c = Case(run);
        JsonElement r = await Synthesize(c.GetProperty("spec"));
        var mine = r.GetProperty("simulated").EnumerateArray().ToDictionary(x => Key(x.GetProperty("structure").GetString()!, x.GetProperty("parameters")));
        var gold = c.GetProperty("grid").EnumerateArray().Where(g => g.TryGetProperty("snr", out _))
            .ToDictionary(g => Key(g.GetProperty("struct").GetString()!, g.GetProperty("prm")));
        // ПФM+Ф с p = 1 при шаге Фэрроу больше 3 не моделируется: ошибка FarrowResampler AIF (нужно в AIF, п. 24)
        var aifBug = r.GetProperty("rejected").EnumerateArray()
            .Where(x => x.GetProperty("reason").GetString()!.Contains("FarrowResampler", StringComparison.Ordinal))
            .Select(x => Key(x.GetProperty("structure").GetString()!, x.GetProperty("parameters"))).ToHashSet();
        Assert.All(aifBug, k => Assert.Matches(@"^ПФM\+Ф L2=\d+, M=4, p=1$", k));
        Assert.Equal(gold.Keys.Where(k => !aifBug.Contains(k)).Order(), mine.Keys.Order());

        foreach ((string key, JsonElement g) in gold.Where(g => !aifBug.Contains(g.Key)))
        {
            JsonElement m = mine[key];
            double snr = m.GetProperty("snrDb").GetDouble(), py = g.GetProperty("snr").GetDouble();
            output.WriteLine($"{key}: {snr:F2} дБ (Python {py:F2})");
            Assert.InRange(snr, py - 2, double.MaxValue);
            bool halfSample = key.StartsWith("ИГФ+К+ПФ A=", StringComparison.Ordinal) && key.Contains("K=3", StringComparison.Ordinal);
            Assert.InRange(snr, double.MinValue, py + (halfSample ? 45 : py >= 65 ? 12 : 2));
            if (g.GetProperty("cycles").ValueKind == JsonValueKind.Number)
            {
                Assert.Equal(1, m.GetProperty("cyclesPerSecond").GetDouble() / g.GetProperty("cycles").GetDouble(), 9);
            }

            Assert.Equal(g.GetProperty("ram").GetInt64(), m.GetProperty("ramBytes").GetInt64());
            Assert.Equal(g.GetProperty("flash").GetInt64(), m.GetProperty("flashBytes").GetInt64());
        }
    }

    /// <summary>
    /// Итог синтеза совпадает с запусками srcsynth.run диссертации (выбранная структура и параметры или причина отказа). Исключение —
    /// ТЗ 1: DSPIIR выбирает ИГФ+К+ПФ K = 3 (76,8 дБ у кода C по проверке самой Python-версии, 115,8 млн тактов/с), Python — K = 4
    /// (123,1 млн тактов/с) из-за той же потери полотсчета в модели экспериментов.
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    public async Task Result_MatchesThesisRuns(int run)
    {
        JsonElement c = Case(run), rep = c.GetProperty("report");
        JsonElement r = await Synthesize(c.GetProperty("spec"));
        string result = r.GetProperty("result").GetString()!;
        output.WriteLine(string.Join(Environment.NewLine, r.GetProperty("protocol").EnumerateArray().Select(p => p.GetProperty("text").GetString())));
        Assert.Equal(rep.GetProperty("result").GetString(), result);
        if (result != "ok")
        {
            return;
        }

        JsonElement chosen = r.GetProperty("chosen");
        string mine = Key(chosen.GetProperty("structure").GetString()!, chosen.GetProperty("parameters"));
        string thesis = Key(rep.GetProperty("struct").GetString()!, rep.GetProperty("prm"));
        if (run == 1)
        {
            Assert.Equal("ИГФ+К+ПФ A=80, K=4, O=15", thesis);
            Assert.Equal("ИГФ+К+ПФ A=80, K=3, O=15", mine);
            Assert.InRange(chosen.GetProperty("load").GetDouble(), 0.57, 0.59);
            return;
        }

        Assert.Equal(thesis, mine);
        if (rep.GetProperty("est_load").ValueKind == JsonValueKind.Number)
        {
            Assert.Equal(rep.GetProperty("est_load").GetDouble(), chosen.GetProperty("load").GetDouble(), 6);
        }

        Assert.NotEmpty(r.GetProperty("blocks").EnumerateArray());
    }

    /// <summary>Ошибка ТЗ — понятным текстом.</summary>
    [Fact]
    public async Task WrongSpec_ReadableError()
    {
        (bool isError, string text) = await server.Call("resampler_synthesize", new { sourceRate = 48000, targetRate = 44100, band = 30000, snrDb = 60 });
        Assert.True(isError);
        Assert.Contains("полоса", text);
    }
}
