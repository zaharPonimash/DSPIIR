using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Предварительный отсев по функционалу (2.15) в спектральной форме (п. 4.9, таблица 4.10) против Python-версии srcsynth
/// (tools/export_prescreen_golden.py из experiments/results/prescreen_eval.json): 12 ТЗ. Математика — AIF SpectralLineModel.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class PrescreenGoldenTests(McpServer server, ITestOutputHelper output)
{
    private static readonly JsonElement Golden =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "synth", "prescreen.json"))).RootElement.Clone();

    public static TheoryData<int> Cases() => [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];

    private static string Key(string structure, JsonElement prm) =>
        structure + " " + string.Join(", ", prm.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.Value}"));

    private async Task<JsonElement> Synthesize(JsonElement c, bool prescreen) => await server.Ok("resampler_synthesize", new
    {
        sourceRate = c.GetProperty("Fs").GetInt32(), targetRate = c.GetProperty("Ft").GetInt32(), band = c.GetProperty("band").GetInt32(),
        snrDb = c.GetProperty("snr_db").GetDouble(), board = "rp2040", language = "c_generic", prescreen, plots = false,
    });

    private static string Choice(JsonElement r) => r.GetProperty("chosen").ValueKind == JsonValueKind.Object
        ? Key(r.GetProperty("chosen").GetProperty("structure").GetString()!, r.GetProperty("chosen").GetProperty("parameters"))
        : r.GetProperty("result").GetString()!;

    /// <summary>
    /// Число отсеянных по функционалу совпадает с Python; выбор с отсевом и без одинаков (таблица 4.10); оценка ОСШ каждого варианта —
    /// в пределах 0,3 дБ (у вариантов с ИГФ до 0,26 дБ: AIF учитывает номер первого выходного отсчета ИГФ в фазе линий и в задержке, окно
    /// уточнения задержки стоит иначе; у остальных расхождение меньше 0,001 дБ). Пометки «не выполняется» в ответе нет.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Prescreen_MatchesPython(int index)
    {
        JsonElement c = Golden.GetProperty("cases")[index];
        JsonElement on = await Synthesize(c, true), off = await Synthesize(c, false);

        Assert.Equal(c.GetProperty("n_prescreened").GetInt32(), on.GetProperty("prescreened").GetInt32());
        Assert.Equal(0, off.GetProperty("prescreened").GetInt32());
        Assert.Equal(on.GetProperty("prescreened").GetInt32(), on.GetProperty("rejected").EnumerateArray().Count(x => x.GetProperty("stage").GetString() == "функционал"));
        Assert.Equal(Choice(off), Choice(on));
        Assert.Empty(on.GetProperty("notImplemented").EnumerateArray());
        Assert.Contains(on.GetProperty("protocol").EnumerateArray(),
            s => s.GetProperty("text").GetString()!.Contains($"по функционалу (2.15) до моделирования: {c.GetProperty("n_prescreened").GetInt32()};", StringComparison.Ordinal));
        Assert.Contains(on.GetProperty("protocol").EnumerateArray(), s => s.GetProperty("text").GetString()!.StartsWith("По функционалу (2.15) до проверки отсеяно", StringComparison.Ordinal));

        // Варианты ПФM+Ф с p = 1 и шагом больше 3 AIF не моделирует (FarrowResampler.Compact, «Нужно в AIF», п. 24) — их в ответе нет
        var mine = off.GetProperty("simulated").EnumerateArray().ToDictionary(x => Key(x.GetProperty("structure").GetString()!, x.GetProperty("parameters")));
        int aifBug = off.GetProperty("rejected").EnumerateArray().Count(x => x.GetProperty("reason").GetString()!.Contains("FarrowResampler", StringComparison.Ordinal));
        Assert.Equal(c.GetProperty("n_sim_off").GetInt32(), mine.Count + aifBug);
        Assert.InRange(on.GetProperty("simulated").GetArrayLength(), c.GetProperty("n_sim_on").GetInt32() - aifBug, c.GetProperty("n_sim_on").GetInt32());

        double worst = 0;
        int compared = 0;
        foreach (JsonElement p in c.GetProperty("pairs").EnumerateArray())
        {
            string key = Key(p.GetProperty("struct").GetString()!, p.GetProperty("prm"));
            if (!mine.TryGetValue(key, out JsonElement m))
            {
                continue;
            }

            double d = Math.Abs(m.GetProperty("predictedSnrDb").GetDouble() - p.GetProperty("pred").GetDouble());
            worst = Math.Max(worst, d);
            compared++;
            Assert.True(d < 0.3, $"{key}: оценка {m.GetProperty("predictedSnrDb").GetDouble():F3} дБ, Python {p.GetProperty("pred").GetDouble():F3} дБ");
        }

        Assert.Equal(mine.Count, compared);

        // Оценка результатов проверки (независимый сигнал и сигнал с внеполосной составляющей) для проверенных вариантов
        var verify = c.GetProperty("verify").EnumerateArray().ToDictionary(v => Key(v.GetProperty("struct").GetString()!, v.GetProperty("prm")));
        int checkedCount = 0;
        foreach (JsonElement t in on.GetProperty("tried").EnumerateArray())
        {
            if (!verify.TryGetValue(Key(t.GetProperty("structure").GetString()!, t.GetProperty("parameters")), out JsonElement v))
            {
                continue;
            }

            checkedCount++;
            Assert.InRange(t.GetProperty("predictedIndependentDb").GetDouble(), v.GetProperty("pred").GetDouble() - 0.3, v.GetProperty("pred").GetDouble() + 0.3);
            if (v.GetProperty("pred_oob").ValueKind == JsonValueKind.Number)
            {
                Assert.InRange(t.GetProperty("predictedOutOfBandDb").GetDouble(), v.GetProperty("pred_oob").GetDouble() - 0.3, v.GetProperty("pred_oob").GetDouble() + 0.3);
            }
        }

        output.WriteLine($"{c.GetProperty("Fs")} → {c.GetProperty("Ft")}, B = {c.GetProperty("band")}, ОСШ {c.GetProperty("snr_db")}: отсеяно {on.GetProperty("prescreened")}, " +
            $"смоделировано {on.GetProperty("simulated").GetArrayLength()} (без отсева {mine.Count}), выбор «{Choice(on)}», оценок сверено {compared}, " +
            $"наибольшее расхождение {worst:F3} дБ, оценок проверки сверено {checkedCount}");
    }

    /// <summary>Оценка по функционалу близка к ОСШ модели Q16 там, где качество определяет фильтр (ПФ и ПФ+ПФ): расхождение не больше 12 дБ.</summary>
    [Fact]
    public async Task Prediction_CloseToSimulation()
    {
        JsonElement r = await Synthesize(Golden.GetProperty("cases")[5], false);
        foreach (JsonElement s in r.GetProperty("simulated").EnumerateArray())
        {
            double pred = s.GetProperty("predictedSnrDb").GetDouble(), sim = s.GetProperty("snrDb").GetDouble();
            output.WriteLine($"{s.GetProperty("structure")}: оценка {pred:F1} дБ, модель {sim:F1} дБ");
            Assert.InRange(pred - sim, -12, 12);
        }
    }
}
