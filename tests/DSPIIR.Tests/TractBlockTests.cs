using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Данные звена тракта (tract_block): АЧХ и развернутая ФЧХ, коэффициенты, фазы и положения ключа полифазной структуры,
/// структура фильтра Фэрроу и его АЧХ, измеренная прогоном сигналов.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class TractBlockTests(McpServer server, ITestOutputHelper output)
{
    private static readonly object Manual = new { scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 44100, band = 4000 };

    private Task<JsonElement> Block(object tract, int block, int points = 512)
    {
        Dictionary<string, object?> args = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(tract))!;
        args["block"] = block;
        args["points"] = points;
        return server.Ok("tract_block", args);
    }

    private static double At(JsonElement response, string name, double f)
    {
        double[] fr = response.GetProperty("frequencies").Doubles();
        return response.GetProperty(name)[Array.FindLastIndex(fr, x => x <= f + 1e-6)].GetDouble();
    }

    /// <summary>Развернутая ФЧХ не имеет скачков: соседние точки отличаются меньше чем на 180°.</summary>
    private static void AssertUnwrapped(JsonElement response)
    {
        double[] phase = response.GetProperty("phaseUnwrappedDeg").Doubles();
        Assert.Equal(0, phase[0], 6);
        for (int i = 1; i < phase.Length; i++)
        {
            Assert.True(Math.Abs(phase[i] - phase[i - 1]) <= 180.0001, $"скачок фазы {phase[i] - phase[i - 1]:F1}° в точке {i}");
        }
    }

    /// <summary>
    /// Корректор (КИХ, 31 коэффициент): ФЧХ линейна с наклоном −360°·(L − 1)/2 на частоту дискретизации, коэффициенты симметричны,
    /// АЧХ на нулевой частоте равна сумме коэффициентов.
    /// </summary>
    [Fact]
    public async Task Fir_LinearPhase_AndCoefficients()
    {
        JsonElement b = await Block(Manual, 2);
        Assert.Equal("fir", b.GetProperty("type").GetString());
        double[] h = b.GetProperty("coefficients").Doubles();
        Assert.Equal(31, h.Length);
        for (int i = 0; i < h.Length / 2; i++)
        {
            Assert.Equal(h[i], h[^(i + 1)], 12);
        }

        JsonElement r = b.GetProperty("response");
        AssertUnwrapped(r);
        Assert.Equal(48000, r.Num("rate"), 6);
        Assert.Equal(20 * Math.Log10(h.Sum()), At(r, "magnitudeDb", 0), 6);
        foreach (double f in new[] { 3000.0, 6000, 12000 })
        {
            Assert.Equal(-360.0 * 15 * f / 48000, At(r, "phaseUnwrappedDeg", f), 3);
        }

        Assert.Equal(JsonValueKind.Null, b.GetProperty("polyphase").ValueKind);
        Assert.Equal(JsonValueKind.Null, b.GetProperty("farrow").ValueKind);
    }

    /// <summary>
    /// ИГФ R = 8, K = 4 на 384 кГц: АЧХ — (sin(πfR/F)/(R·sin(πf/F)))^K, нули на частотах, кратных 48 кГц; ФЧХ линейна
    /// (задержка звена с учетом номера первого выходного отсчета) и развернута без выбросов в нулях АЧХ.
    /// </summary>
    [Fact]
    public async Task Cic_ResponseMatchesFormula()
    {
        JsonElement b = await Block(Manual, 1);
        Assert.Equal("cic_dec", b.GetProperty("type").GetString());
        JsonElement r = b.GetProperty("response");
        AssertUnwrapped(r);
        foreach (double f in new[] { 3000.0, 12000, 24000, 72000 })
        {
            double x = Math.PI * f / 384000;
            double expected = 4 * 20 * Math.Log10(Math.Abs(Math.Sin(8 * x) / (8 * Math.Sin(x))));
            Assert.Equal(expected, At(r, "magnitudeDb", f), 6);
        }

        Assert.True(At(r, "magnitudeDb", 48000) < -150);
        // Скользящая сумма задерживает на K(R − 1)/2 = 14 отсчетов входа, выход берется с опережением на R − 1 = 7: остается 7,
        // то есть 0,875 отсчета выхода — та же задержка, что в delayOutputSamples
        Assert.Equal(0.875, b.Num("delayOutputSamples"), 9);
        Assert.InRange(At(r, "phaseUnwrappedDeg", 3000) - (-360.0 * 7 * 3000 / 384000), -1e-6, 1e-6);
    }

    /// <summary>
    /// Фильтр Фэрроу p = 3: матрица таблицы 2.1, узлы −1…2; АЧХ, измеренная прогоном синусоид, в полосе до четверти частоты
    /// дискретизации совпадает с АЧХ ядра по модели линий до 0,1 дБ; ФЧХ — прямая с наклоном по опережению начала выхода.
    /// </summary>
    [Fact]
    public async Task Farrow_Structure_AndMeasuredResponse()
    {
        JsonElement b = await Block(Manual, 3);
        Assert.Equal("farrow", b.GetProperty("type").GetString());
        JsonElement f = b.GetProperty("farrow");
        Assert.Equal(3, f.GetProperty("order").GetInt32());
        Assert.Equal([-1, 0, 1, 2], f.GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32()));
        double[][] c = f.GetProperty("matrix").Matrix();
        double[][] table21 = [[0, 1, 0, 0], [-1.0 / 3, -0.5, 1, -1.0 / 6], [0.5, -1, 0.5, 0], [-1.0 / 6, 0.5, -0.5, 1.0 / 6]];
        for (int k = 0; k < 4; k++)
        {
            for (int j = 0; j < 4; j++)
            {
                Assert.Equal(table21[k][j], c[k][j], 12);
            }
        }

        Assert.Equal(48000.0 / 44100, f.Num("step"), 8);

        JsonElement r = b.GetProperty("response");
        AssertUnwrapped(r);
        double[] mf = r.GetProperty("measuredFrequencies").Doubles(), mm = r.GetProperty("measuredMagnitudeDb").Doubles();
        Assert.True(mf.Length >= 64 && mf.Length == mm.Length);
        double worst = 0;
        for (int i = 0; i < mf.Length; i++)
        {
            if (mf[i] <= 12000)
            {
                worst = Math.Max(worst, Math.Abs(mm[i] - At(r, "magnitudeDb", mf[i])));
            }
        }

        output.WriteLine($"наибольшее расхождение измеренной АЧХ и модели до 12 кГц: {worst:F3} дБ");
        Assert.True(worst < 0.1, $"{worst}");

        // Опережение на StartPosition = 1 входной отсчет: фаза растет на 360°·f/F_вх
        Assert.Equal(360.0 * 6000 / 48000, At(r, "phaseUnwrappedDeg", 6000), 1);
        Assert.Equal(-1 / f.Num("step"), b.Num("delayOutputSamples"), 6);
    }

    /// <summary>
    /// Полифазное звено синтезированного тракта (ИГФ+К+ПФ, P = 147, Q = 160): фазы — прореженные коэффициенты прототипа,
    /// ключ r(m) = m·Q mod P обходит все фазы за период, за период принимается Q входных отсчетов.
    /// </summary>
    [Fact]
    public async Task Polyphase_PhasesAndKeyPositions()
    {
        var tract = new { structure = "ИГФ+К+ПФ", sourceRate = 384000, targetRate = 44100, band = 4000, cicStages = 4, correctorTaps = 15, attenuationDb = 60 };
        JsonElement b = await Block(tract, 3);
        JsonElement p = b.GetProperty("polyphase");
        int pp = p.GetProperty("p").GetInt32(), q = p.GetProperty("q").GetInt32(), taps = p.GetProperty("tapsPerPhase").GetInt32();
        Assert.Equal((147, 160), (pp, q));
        double[] h = b.GetProperty("coefficients").Doubles();
        Assert.Equal((h.Length + pp - 1) / pp, taps);

        double[][] phases = p.GetProperty("phases").Matrix();
        Assert.Equal(pp, phases.Length);
        for (int r = 0; r < pp; r++)
        {
            Assert.Equal(taps, phases[r].Length);
            for (int j = 0; j < taps; j++)
            {
                Assert.Equal(r + (j * pp) < h.Length ? h[r + (j * pp)] : 0, phases[r][j], 15);
            }
        }

        Assert.All(p.GetProperty("phaseGain").Doubles(), g => Assert.InRange(g, 0.99, 1.01));

        int[] key = [.. p.GetProperty("keyPhase").EnumerateArray().Select(v => v.GetInt32())];
        int[] advance = [.. p.GetProperty("keyAdvance").EnumerateArray().Select(v => v.GetInt32())];
        long[] input = [.. p.GetProperty("keyInput").EnumerateArray().Select(v => v.GetInt64())];
        Assert.Equal(pp, p.GetProperty("period").GetInt32());
        Assert.Equal(q, p.GetProperty("inputsPerPeriod").GetInt32());
        Assert.Equal(Enumerable.Range(0, pp), key.Order());
        Assert.Equal(q, advance.Sum());
        for (int m = 0; m < pp; m++)
        {
            Assert.Equal((int)((long)m * q % pp), key[m]);
            Assert.Equal((long)m * q / pp, input[m]);
        }

        // Прототип: полоса пропускания до B, на половине выходной частоты — полоса задерживания
        JsonElement resp = b.GetProperty("response");
        AssertUnwrapped(resp);
        Assert.Equal(48000.0 * 147, resp.Num("rate"), 3);
        Assert.InRange(At(resp, "magnitudeDb", 2000), -0.1, 0.1);
        Assert.True(At(resp, "magnitudeDb", 40000) < -55);
        output.WriteLine($"прототип: {h.Length} коэффициентов, {pp} фаз по {taps}; на 2 кГц {At(resp, "magnitudeDb", 2000):F3} дБ, на 40 кГц {At(resp, "magnitudeDb", 40000):F1} дБ");
    }

    /// <summary>Повышение частоты (ИГФ, R = 6) и БИХ-фильтр: АЧХ и развернутая ФЧХ есть для любого звена.</summary>
    [Fact]
    public async Task Interpolator_AndSos()
    {
        JsonElement up = await Block(new { scheme = "cic_corrector_farrow", sourceRate = 8000, targetRate = 48000, band = 3400 }, 2);
        Assert.Equal("cic_int", up.GetProperty("type").GetString());
        AssertUnwrapped(up.GetProperty("response"));
        Assert.Equal(0, At(up.GetProperty("response"), "magnitudeDb", 0), 6);
        Assert.True(At(up.GetProperty("response"), "magnitudeDb", 8000) < -150);

        JsonElement sos = await Block(new { sampleRate = 8000.0, sos = new[] { new[] { 0.2, 0.4, 0.2, 1, -0.5, 0.2 } } }, 1);
        Assert.Equal("sos", sos.GetProperty("type").GetString());
        AssertUnwrapped(sos.GetProperty("response"));
        Assert.Equal(20 * Math.Log10(0.8 / 0.7), At(sos.GetProperty("response"), "magnitudeDb", 0), 3);
        Assert.Single(sos.GetProperty("sos").EnumerateArray());
    }

    [Fact]
    public async Task WrongBlockNumber_IsError()
    {
        (bool isError, string text) = await server.Call("tract_block", new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000, block = 2 });
        Assert.True(isError);
        Assert.Contains("Звена 2 нет", text, StringComparison.Ordinal);
    }
}
