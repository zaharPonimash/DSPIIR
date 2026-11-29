using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Генерация кода через вызовы MCP против Python-версии srcsynth (tools/export_codegen_golden.py): файлы побайтно,
/// схемы (коэффициенты Q16), побитная сверка C с моделью, сборка arduino-cli.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class FirmwareGoldenTests(McpServer server, ITestOutputHelper output)
{
    private static string GoldenDir => Path.Combine(AppContext.BaseDirectory, "Golden", "codegen");

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (string d in Directory.GetDirectories(GoldenDir).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(d));
        }

        return data;
    }

    private static JsonElement Case(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(GoldenDir, name, "case.json"))).RootElement.Clone();

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Generate_FromPythonDesign_ByteIdentical(string name)
    {
        JsonElement c = Case(name);
        foreach (JsonElement l in c.GetProperty("languages").EnumerateArray())
        {
            string lang = l.GetString()!;
            string outDir = Path.Combine(Path.GetTempPath(), "dspiir-test", name, lang);
            if (Directory.Exists(outDir))
            {
                Directory.Delete(outDir, true);
            }

            await server.Ok("firmware_generate", new
            {
                board = lang == "c_esp_idf" ? "esp32" : "rp2040", language = lang, name, outputDir = outDir,
                designPath = Path.Combine(GoldenDir, name, "design.json"), sourceRate = c.GetProperty("Fs").GetInt32(),
            });
            string expectedDir = Path.Combine(GoldenDir, name, lang);
            string[] expected = [.. Directory.GetFiles(expectedDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(expectedDir, f)).Order(StringComparer.Ordinal)];
            string[] actual = [.. Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(outDir, f)).Order(StringComparer.Ordinal)];
            Assert.Equal(expected, actual);
            foreach (string f in expected)
            {
                byte[] e = File.ReadAllBytes(Path.Combine(expectedDir, f)), a = File.ReadAllBytes(Path.Combine(outDir, f));
                int diff = Enumerable.Range(0, Math.Min(e.Length, a.Length)).FirstOrDefault(i => e[i] != a[i], -1);
                Assert.True(e.AsSpan().SequenceEqual(a), $"{name}/{lang}/{f}: {a.Length} байт против {e.Length}, первое отличие в байте {diff}");
            }
        }
    }

    /// <summary>Схема, рассчитанная DSPIIR по структуре (коэффициенты AIF), совпадает с design.to_design Python-версии.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Structure_MatchesPythonDesign(string name)
    {
        JsonElement c = Case(name);
        JsonElement prm = c.GetProperty("prm");
        int Get(string k, int def) => prm.TryGetProperty(k, out JsonElement v) ? v.GetInt32() : def;
        JsonElement r = await server.Ok("coefficients_export", new
        {
            format = "json", structure = c.GetProperty("structure").GetString(), sourceRate = c.GetProperty("Fs").GetInt32(),
            targetRate = c.GetProperty("Ft").GetInt32(), band = c.GetProperty("band").GetDouble(), attenuationDb = (double)Get("A", 80),
            cicStages = Get("K", 4), correctorTaps = Get("O", 31), farrowOrder = Get("p", 3),
        });
        JsonElement mine = JsonDocument.Parse(r.GetProperty("text").GetString()!).RootElement.GetProperty("blocks");
        JsonElement py = JsonDocument.Parse(File.ReadAllText(Path.Combine(GoldenDir, name, "design.json"))).RootElement.GetProperty("blocks");
        Assert.Equal(py.GetArrayLength(), mine.GetArrayLength());
        int diffs = 0, total = 0;
        for (int i = 0; i < py.GetArrayLength(); i++)
        {
            foreach (JsonProperty p in py[i].EnumerateObject())
            {
                JsonElement m = mine[i].GetProperty(p.Name);
                if (p.Value.ValueKind == JsonValueKind.Array)
                {
                    long[] e = Flat(p.Value), a = Flat(m);
                    Assert.Equal(e.Length, a.Length);
                    total += e.Length;
                    for (int j = 0; j < e.Length; j++)
                    {
                        Assert.True(Math.Abs(e[j] - a[j]) <= 1, $"{name}, звено {i}, {p.Name}[{j}]: {a[j]} против {e[j]}");
                        diffs += e[j] != a[j] ? 1 : 0;
                    }
                }
                else
                {
                    Assert.Equal(p.Value.ToString(), m.ToString());
                }
            }
        }

        output.WriteLine($"{name}: коэффициентов {total}, отличий в младший разряд {diffs}");
        Assert.True(diffs <= Math.Max(1, total / 1000), $"{name}: {diffs} отличий из {total}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task HostC_BitExactWithModel(string name)
    {
        JsonElement c = Case(name);
        JsonElement r = await server.Ok("firmware_verify_host", new
        {
            name, designPath = Path.Combine(GoldenDir, name, "design.json"), sourceRate = c.GetProperty("Fs").GetInt32(),
            signal = c.GetProperty("band").GetDouble() > 5000 ? "wide" : "narrow", duration = 0.05,
        });
        JsonElement v = r.GetProperty("result");
        output.WriteLine($"{name}: сравнено {v.GetProperty("compared")}, C {v.GetProperty("cSamples")}, модель {v.GetProperty("modelSamples")}");
        Assert.True(v.GetProperty("bitExact").GetBoolean(), $"{name}: первое расхождение {v.GetProperty("firstMismatchIndex")}: C {v.GetProperty("cValue")}, модель {v.GetProperty("modelValue")}\n{v.GetProperty("log")}");
        Assert.True(v.GetProperty("compared").GetInt32() > 100);
    }

    [Fact]
    public async Task HostC_Iir_BitExactWithModel()
    {
        JsonElement r = await server.Ok("firmware_verify_host", new
        {
            name = "lp600", sampleRate = 600.0, family = "elliptic", bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 },
            tones = new[] { 10.0, 40.0, 70.0, 150.0 }, duration = 2.0,
        });
        JsonElement v = r.GetProperty("result");
        Assert.True(v.GetProperty("bitExact").GetBoolean(), v.ToString());
        Assert.Equal(1200, v.GetProperty("compared").GetInt32());
    }

    [Fact]
    public async Task Build_Rp2040_Arduino()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dspiir-test", "build_rp2040");
        await server.Ok("firmware_generate", new
        {
            board = "rp2040", language = "c_arduino", name = "syn384_441", outputDir = dir, scheme = "cic_corrector_farrow",
            sourceRate = 384000, targetRate = 44100, band = 20000.0,
        });
        JsonElement b = await server.Ok("firmware_build", new { outputDir = dir, name = "syn384_441", language = "c_arduino", board = "rp2040" });
        output.WriteLine(b.ToString());
        if (b.GetProperty("hint").ValueKind == JsonValueKind.String)
        {
            return; // тулчейна нет на этой машине: подсказка проверена ниже отдельным тестом
        }

        Assert.True(b.GetProperty("ok").GetBoolean(), b.GetProperty("log").GetString());
        Assert.True(b.GetProperty("programBytes").GetInt64() > 1000);
    }

    /// <summary>Сборка Pico SDK самим сервером: CMake + Ninja, SDK и компилятор из найденного тулчейна, UF2 через picotool.</summary>
    [Fact]
    public async Task Build_Rp2040_PicoSdk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dspiir-test", "build_pico_sdk");
        JsonElement g = await server.Ok("firmware_generate", new
        {
            board = "rp2040", language = "c_pico_sdk", name = "syn384_441", outputDir = dir, scheme = "cic_corrector_farrow",
            sourceRate = 384000, targetRate = 44100, band = 20000.0,
        });
        Assert.Contains(g.GetProperty("sources").EnumerateArray(), s => s.GetProperty("file").GetString() == "syn384_441.c" && s.GetProperty("syntax").GetString() == "c");
        JsonElement b = await server.Ok("firmware_build", new { outputDir = dir, name = "syn384_441", language = "c_pico_sdk", board = "rp2040" });
        output.WriteLine(b.ToString());
        if (b.GetProperty("hint").ValueKind == JsonValueKind.String)
        {
            return; // тулчейна нет на этой машине
        }

        Assert.True(b.GetProperty("ok").GetBoolean(), b.GetProperty("log").GetString());
        Assert.True(b.GetProperty("programBytes").GetInt64() > 10000);
        Assert.EndsWith(".uf2", b.GetProperty("artifact").GetString());
    }

    [Fact]
    public async Task Build_Atmega_Iir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dspiir-test", "build_avr");
        await server.Ok("firmware_generate", new
        {
            board = "atmega328p", language = "c_arduino", name = "lp600", outputDir = dir, sampleRate = 600.0, family = "elliptic",
            bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 },
        });
        JsonElement b = await server.Ok("firmware_build", new { outputDir = dir, name = "lp600", language = "c_arduino", board = "atmega328p" });
        output.WriteLine(b.ToString());
        if (b.GetProperty("hint").ValueKind == JsonValueKind.String)
        {
            return;
        }

        Assert.True(b.GetProperty("ok").GetBoolean(), b.GetProperty("log").GetString());
    }

    /// <summary>Порты, разрешенные владельцем, видны инструменту; чужой порт отклоняется до сборки.</summary>
    [Fact]
    public async Task Board_PortNotAllowed_Refused()
    {
        JsonElement d = await server.Ok("board_detect", new { });
        Assert.Contains("COM8", d.GetProperty("allowedPorts").EnumerateArray().Select(p => p.GetString()));
        (bool isError, string text) = await server.Call("board_run", new
        {
            board = "rp2040", port = "COM99", scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000.0,
        });
        Assert.True(isError);
        Assert.Contains("не разрешен", text);
    }

    /// <summary>
    /// Запуск на Raspberry Pi Pico (COM8): выход платы побитно совпадает с моделью (контрольная сумма).
    /// Без платы программа замера должна собраться, а запись — объяснить, чего нет.
    /// </summary>
    [Fact]
    public async Task Board_Rp2040_RunOrExplain()
    {
        JsonElement? r = await RunOnPico(new
        {
            board = "rp2040", port = "COM8", name = "syn384_441", scheme = "cic_corrector_farrow", sourceRate = 384000, targetRate = 44100, band = 20000.0,
        });
        if (r is JsonElement e)
        {
            Assert.True(e.GetProperty("bitExact").GetBoolean(), $"плата {e.GetProperty("boardChecksum")}, модель {e.GetProperty("modelChecksum")}");
        }
    }

    /// <summary>
    /// Повтор прошлых замеров на той же плате (results/board_cycles.json диссертации, конвейер board_all.py): такты на
    /// выходной отсчет совпадают в пределах 2 %, выход побитно совпадает с моделью, модель тактов (по ней откалиброваны веса) — в пределах 5 %.
    /// </summary>
    [Theory]
    [InlineData("1")]
    [InlineData("7")]
    public async Task Board_Rp2040_RepeatsEarlierMeasurement(string run)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Golden", "board");
        JsonElement earlier = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "board_cycles.json"))).RootElement.GetProperty(run);
        JsonElement? r = await RunOnPico(new
        {
            board = "rp2040", port = "COM8", name = earlier.GetProperty("name").GetString(), designPath = Path.Combine(dir, "run" + run, "design.json"),
            sourceRate = earlier.GetProperty("Fs").GetInt32(),
        });
        if (r is not JsonElement e)
        {
            return;
        }

        double board = e.GetProperty("cyclesPerOutput").GetDouble(), before = earlier.GetProperty("per_out").GetDouble();
        Assert.True(e.GetProperty("bitExact").GetBoolean(), $"плата {e.GetProperty("boardChecksum")}, модель {e.GetProperty("modelChecksum")}");
        Assert.InRange(Math.Abs(board - before) / before, 0, 0.02);
        Assert.InRange(Math.Abs(e.GetProperty("modelDifference").GetDouble()), 0, 0.05);
    }

    /// <summary>board_run; null — платы нет (тогда сборка должна пройти, а ответ объяснить, чего нет).</summary>
    private async Task<JsonElement?> RunOnPico(object args)
    {
        JsonElement r = (await server.Ok("board_run", args)).GetProperty("result");
        output.WriteLine(r.ToString());
        Assert.True(r.GetProperty("build").GetProperty("ok").GetBoolean(), r.GetProperty("build").GetProperty("log").GetString());
        if (!r.GetProperty("ok").GetBoolean())
        {
            Assert.Contains("не найден", r.GetProperty("error").GetString());
            return null;
        }

        return r;
    }

    [Fact]
    public async Task Build_Esp32_WithoutToolchain_GivesHint()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dspiir-test", "build_esp32");
        await server.Ok("firmware_generate", new
        {
            board = "esp32", language = "c_esp_idf", name = "syn384_48", outputDir = dir, scheme = "cic_corrector_farrow",
            sourceRate = 384000, targetRate = 48000, band = 20000.0,
        });
        JsonElement b = await server.Ok("firmware_build", new { outputDir = dir, name = "syn384_48", language = "c_esp_idf", board = "esp32" });
        Assert.False(b.GetProperty("ok").GetBoolean());
        Assert.Contains("ESP-IDF", b.GetProperty("hint").GetString());
    }

    /// <summary>Операции, такты по весам профилей и память совпадают с design.cost / estimate_cycles / memory_bytes Python-версии.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Estimate_MatchesPythonCostModel(string name)
    {
        JsonElement c = Case(name);
        foreach (string board in new[] { "rp2040", "stm32f4", "atmega328p" })
        {
            JsonElement r = await server.Ok("firmware_estimate", new
            {
                board, designPath = Path.Combine(GoldenDir, name, "design.json"), sourceRate = c.GetProperty("Fs").GetInt32(),
            });
            JsonElement e = r.GetProperty("estimate");
            foreach (JsonProperty op in c.GetProperty("cost").EnumerateObject())
            {
                double expected = op.Value.GetDouble(), actual = e.GetProperty("operationsPerSecond").GetProperty(op.Name).GetDouble();
                Assert.True(Math.Abs(expected - actual) <= 1e-9 * Math.Max(1, expected), $"{name} {op.Name}: {actual} против {expected}");
            }

            double cyc = c.GetProperty("cycles").GetProperty(board).GetDouble();
            Assert.True(Math.Abs(cyc - e.GetProperty("cyclesPerSecond").GetDouble()) <= 1e-9 * cyc, $"{name} {board}: такты");
            Assert.Equal(c.GetProperty("ram").GetInt64(), e.GetProperty("ramBytes").GetInt64());
            Assert.Equal(c.GetProperty("flash").GetInt64(), e.GetProperty("flashBytes").GetInt64());
        }
    }

    [Fact]
    public async Task WrongLanguageForBoard_ReadableError()
    {
        (bool isError, string text) = await server.Call("firmware_generate", new
        {
            board = "atmega328p", language = "micropython", scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 20000.0,
        });
        Assert.True(isError);
        Assert.Contains("не поддерживается для платы atmega328p", text);
    }

    private static long[] Flat(JsonElement e) => e.ValueKind == JsonValueKind.Array
        ? [.. e.EnumerateArray().SelectMany(x => x.ValueKind == JsonValueKind.Array ? Flat(x) : [x.GetInt64()])]
        : [e.GetInt64()];
}
