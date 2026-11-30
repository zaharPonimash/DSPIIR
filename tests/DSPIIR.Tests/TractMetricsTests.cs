using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Показатели трактов передискретизации: ОСШ относительно идеального сигнала с дробной задержкой, оценка по функционалу (2.15),
/// побочные составляющие, неравномерность усиления, шум квантования Q16, число операций и загрузка. Проверяются связи между
/// показателями и их поведение при изменении параметров тракта.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class TractMetricsTests(McpServer server, ITestOutputHelper output)
{
    public static TheoryData<string, int, int, int, string, double> Tracts() => new()
    {
        // схема, F_S, F_T, B, сигнал, допуск оценки против моделирования (дБ)
        { "polyphase", 48000, 44100, 20000, "wide", 0.2 },
        { "polyphase", 44100, 48000, 20000, "wide", 0.2 },
        { "polyphase", 384000, 48000, 20000, "wide", 0.2 },
        { "cic_corrector_farrow", 384000, 48000, 20000, "wide", 0.2 },
        { "cic_corrector_farrow", 384000, 44100, 4000, "band", 2.0 },
    };

    private Task<JsonElement> Simulate(object args) => server.Ok("resampler_simulate", args);

    /// <summary>
    /// Оценка ОСШ по функционалу (2.15) сходится с ОСШ моделирования; выход Q16 не лучше double; измеренная задержка близка к
    /// задержке по сумме звеньев (до 0,01 отсчета); неравномерность усиления в полосе меньше 0,1 дБ.
    /// </summary>
    [Theory]
    [MemberData(nameof(Tracts))]
    public async Task Prediction_MatchesSimulation(string scheme, int fs, int ft, int band, string signal, double tolerance)
    {
        JsonElement r = await Simulate(new { scheme, sourceRate = fs, targetRate = ft, band, signal, duration = 0.5 });
        JsonElement lines = r.GetProperty("lines");
        double ideal = r.Num("snrVsIdealDb"), q16 = r.Num("snrVsIdealQ16Db"), predicted = lines.Num("predictedSnrDb");
        output.WriteLine($"{scheme} {fs} → {ft}: ОСШ {ideal:F2} дБ, Q16 {q16:F2} дБ, оценка {predicted:F2} дБ, задержка {r.Num("measuredDelayOutputSamples"):F4}, " +
            $"неравномерность {lines.Num("passbandRippleDb"):F4} дБ");
        Assert.InRange(ideal - predicted, -tolerance, tolerance);
        Assert.True(q16 <= ideal + 0.5);
        Assert.InRange(r.Num("measuredDelayOutputSamples") - lines.Num("delayOutputSamples"), -0.01, 0.01);
        Assert.Equal(lines.Num("delayOutputSamples"), r.GetProperty("system").Num("delayOutputSamples"), 9);
        Assert.InRange(lines.Num("passbandRippleDb"), 0, 0.1);
        Assert.Equal(5, lines.GetProperty("toneGainDb").GetArrayLength());
        Assert.All(lines.GetProperty("toneGainDb").EnumerateArray(), g => Assert.InRange(g.GetDouble(), -0.2, 0.2));
    }

    /// <summary>
    /// Задержка фильтра Фэрроу: выход опережает вход на (p − 1)/2 входных отсчетов, в отсчетах выхода — −(p − 1)/2 · F_T/F_S.
    /// Расчетная задержка (AIF FarrowResampler.Delay) совпадает с измеренной по идеальному сигналу до 0,01 отсчета.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Farrow_DelayIsHalfOrderAdvance(int order)
    {
        JsonElement r = await Simulate(new
        {
            scheme = "chain", sourceRate = 48000, targetRate = 40960, band = 18000, tones = new[] { 1000.0, 2000, 3100 }, duration = 0.5,
            stages = new object[] { new { type = "farrow", outputRate = 40960, farrowOrder = order } },
        });
        double expected = -((order - 1) / 2) * 40960.0 / 48000;
        output.WriteLine($"p = {order}: задержка расчетная {r.GetProperty("system").Num("delayOutputSamples"):F4}, измеренная {r.Num("measuredDelayOutputSamples"):F4}");
        Assert.Equal(expected, r.GetProperty("system").Num("delayOutputSamples"), 9);
        Assert.InRange(r.Num("measuredDelayOutputSamples") - expected, -0.01, 0.01);
    }

    /// <summary>ОСШ не зависит от длительности сигнала (0,25–2 с): разброс меньше 0,05 дБ.</summary>
    [Fact]
    public async Task Snr_DoesNotDependOnDuration()
    {
        var snr = new List<double>();
        foreach (double duration in new[] { 0.25, 0.5, 1, 2 })
        {
            JsonElement r = await Simulate(new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000, duration });
            snr.Add(r.Num("snrVsIdealDb"));
            Assert.Equal(0, r.Num("measuredDelayOutputSamples"), 3);
        }

        output.WriteLine(string.Join("; ", snr.Select(x => x.ToString("F3"))));
        Assert.True(snr.Max() - snr.Min() < 0.05);
    }

    /// <summary>
    /// Полифазный фильтр: с ростом затухания по Кайзеру растут ОСШ и диапазон без побочных составляющих, падает неравномерность,
    /// растет число умножений. ОСШ отличается от заданного затухания не больше чем на 20 дБ.
    /// </summary>
    [Fact]
    public async Task Polyphase_AttenuationDrivesMetrics()
    {
        var rows = new List<(double A, double Snr, double Sfdr, double Ripple, double Mul)>();
        foreach (double a in new[] { 40.0, 60, 80, 100 })
        {
            JsonElement r = await Simulate(new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000, attenuationDb = a, duration = 0.5 });
            JsonElement lines = r.GetProperty("lines");
            rows.Add((a, r.Num("snrVsIdealDb"), lines.Num("sfdrDb"), lines.Num("passbandRippleDb"),
                r.GetProperty("system").GetProperty("operationsPerSecond").Num("multiplications")));
            output.WriteLine($"A = {a}: ОСШ {rows[^1].Snr:F2} дБ, SFDR {rows[^1].Sfdr:F2} дБ, неравномерность {rows[^1].Ripple:F4} дБ, умножений/с {rows[^1].Mul:0}");
            Assert.InRange(rows[^1].Snr - a, 0, 20);
            Assert.True(rows[^1].Sfdr > rows[^1].Snr);   // наибольшая побочная составляющая слабее суммарной ошибки
        }

        for (int i = 1; i < rows.Count; i++)
        {
            Assert.True(rows[i].Snr > rows[i - 1].Snr + 10);
            Assert.True(rows[i].Sfdr > rows[i - 1].Sfdr + 10);
            Assert.True(rows[i].Ripple < rows[i - 1].Ripple);
            Assert.True(rows[i].Mul > rows[i - 1].Mul);
        }
    }

    /// <summary>
    /// Правила Q16: умножение с отбрасыванием (author) дает наибольший шум квантования, округление — меньше, округление с
    /// 64-битным накопителем — еще меньше. На ОСШ выхода double правила не влияют.
    /// </summary>
    [Fact]
    public async Task Q16Rules_OrderQuantizationNoise()
    {
        var rows = new List<(double Ideal, double Q16, double Qsnr, double Dn)>();
        foreach (string q16Rules in new[] { "author", "rounded", "recommended" })
        {
            JsonElement r = await Simulate(new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000, duration = 0.5, q16Rules });
            rows.Add((r.Num("snrVsIdealDb"), r.Num("snrVsIdealQ16Db"), r.Num("quantizationSnrDb"), r.Num("quantizationNoiseVariance")));
            output.WriteLine($"{q16Rules}: ОСШ Q16 {rows[^1].Q16:F2} дБ, ОСШ квантования {rows[^1].Qsnr:F2} дБ, D_N {rows[^1].Dn:E2}");
        }

        Assert.True(rows.Max(x => x.Ideal) - rows.Min(x => x.Ideal) < 1e-9);
        Assert.True(rows[0].Dn > rows[1].Dn && rows[1].Dn > rows[2].Dn);
        Assert.True(rows[0].Qsnr < rows[1].Qsnr && rows[1].Qsnr < rows[2].Qsnr);
        Assert.True(rows[0].Q16 <= rows[1].Q16 + 0.1 && rows[1].Q16 < rows[2].Q16);
    }

    /// <summary>
    /// ИГФ + корректор + Фэрроу, 384 → 44,1 кГц: степень Фэрроу определяет побочные составляющие и ОСШ; при p = 5 ОСШ ограничивает
    /// уже корректор, а не интерполяция (SFDR растет дальше, ОСШ почти нет).
    /// </summary>
    [Fact]
    public async Task CicCorrectorFarrow_OrderDrivesSpurs()
    {
        var rows = new List<(double Snr, double Sfdr)>();
        foreach (int farrowOrder in new[] { 1, 3, 5 })
        {
            JsonElement r = await Simulate(new { scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 44100, band = 4000, signal = "band", duration = 0.5, farrowOrder });
            rows.Add((r.Num("snrVsIdealDb"), r.GetProperty("lines").Num("sfdrDb")));
            output.WriteLine($"p = {farrowOrder}: ОСШ {rows[^1].Snr:F2} дБ, SFDR {rows[^1].Sfdr:F2} дБ, задержка {r.Num("measuredDelayOutputSamples"):F3}");
        }

        Assert.True(rows[1].Snr > rows[0].Snr + 20 && rows[1].Sfdr > rows[0].Sfdr + 20);
        Assert.True(rows[2].Sfdr > rows[1].Sfdr + 20);
        Assert.InRange(rows[2].Snr - rows[1].Snr, -1, 5);
    }

    /// <summary>
    /// Число операций: за секунду — сумма по звеньям (операции на выходной отсчет звена × частота на его выходе), на выходной
    /// отсчет тракта — то же, деленное на F_T.
    /// </summary>
    [Theory]
    [InlineData("polyphase", 48000, 44100, 20000)]
    [InlineData("cic_corrector_farrow", 384000, 44100, 4000)]
    [InlineData("cic_corrector_farrow", 384000, 48000, 20000)]
    public async Task Operations_AreSumOverBlocks(string scheme, int fs, int ft, int band)
    {
        JsonElement d = await server.Ok("resampler_design", new { scheme, sourceRate = fs, targetRate = ft, band });
        foreach (string kind in new[] { "multiplications", "additions", "divisions", "total" })
        {
            double sum = d.GetProperty("blocks").EnumerateArray().Sum(b => b.GetProperty("operationsPerOutput").Num(kind) * b.Num("outputRate"));
            Assert.Equal(sum, d.GetProperty("operationsPerSecond").Num(kind), 3);
            Assert.Equal(sum / ft, d.GetProperty("operationsPerOutput").Num(kind), 6);
        }

        JsonElement blocks = d.GetProperty("blocks");
        Assert.Equal(fs, blocks[0].Num("inputRate"), 6);
        Assert.Equal(ft, blocks[blocks.GetArrayLength() - 1].Num("outputRate"), 6);
        for (int i = 1; i < blocks.GetArrayLength(); i++)
        {
            Assert.Equal(blocks[i - 1].Num("outputRate"), blocks[i].Num("inputRate"), 6);
        }
    }

    /// <summary>
    /// Синтез: загрузка пропорциональна числу тактов за секунду с одним множителем для всех вариантов; признак meetsSnr равен
    /// сравнению ОСШ с требованием; выбранный вариант требование выполняет, загрузка у него меньше 1 и не больше, чем у любого
    /// проверенного варианта, прошедшего проверку.
    /// </summary>
    [Theory]
    [InlineData(384000, 44100, 4000, 60)]
    [InlineData(48000, 16000, 4000, 60)]
    [InlineData(44100, 48000, 4000, 60)]
    public async Task Synthesis_LoadAndSnrAreConsistent(int fs, int ft, int band, double snrDb)
    {
        JsonElement r = await server.Ok("resampler_synthesize", new { sourceRate = fs, targetRate = ft, band, snrDb, board = "rp2040", language = "c_generic", plots = false });
        JsonElement[] simulated = [.. r.GetProperty("simulated").EnumerateArray()];
        Assert.NotEmpty(simulated);
        double clock = simulated[0].Num("cyclesPerSecond") / simulated[0].Num("load");
        foreach (JsonElement s in simulated)
        {
            Assert.Equal(clock, s.Num("cyclesPerSecond") / s.Num("load"), 0);
            Assert.Equal(s.Num("snrDb") >= snrDb, s.GetProperty("meetsSnr").GetBoolean());
            Assert.True(s.Num("ramBytes") > 0 && s.Num("flashBytes") > 0);
        }

        JsonElement chosen = r.GetProperty("chosen");
        output.WriteLine($"{fs} → {ft}: частота ядра {clock / 1e6:F0} МГц, выбран {chosen.GetProperty("structure")} с загрузкой {chosen.Num("load"):P1}, ОСШ {chosen.Num("snrDb"):F1} дБ");
        Assert.True(chosen.GetProperty("meetsSnr").GetBoolean());
        Assert.InRange(chosen.Num("load"), 0, 1);
        Assert.InRange(chosen.Num("snrDb") - chosen.Num("predictedSnrDb"), -3, 3);
    }
}
