using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Ассистент через MCP на подставной модели (сценарий ответов): весь путь — агент AI.LLM, вызовы инструментов DSPIIR, протокол, ответ —
/// без сети. Плюс проверка ТЗ (resampler_spec_check) — перенос normalize_spec/validate_spec агента диссертации.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class AssistantTests(McpServer server, ITestOutputHelper output)
{
    private static string Script(string name, object steps)
    {
        string path = Path.Combine(Path.GetTempPath(), "dspiir-test", name + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(steps));
        return path;
    }

    private async Task UseScript(string name, object steps) =>
        await server.Ok("assistant_configure", new { backend = "scripted", script = Script(name, steps) });

    /// <summary>ТЗ случая 1 оценки диссертации: модель передает величины как в тексте, инструменты их нормализуют и синтезируют тракт.</summary>
    [Fact]
    public async Task Ask_FullSpec_ChecksThenSynthesizes()
    {
        await UseScript("full", new object[]
        {
            new { toolCalls = new[] { new { name = "resampler_spec_check", arguments = new { sourceRate = "384000", targetRate = "44100", band = "4000", snrDb = "-60", board = "Raspberry Pi Pico", language = "Pico SDK" } } } },
            new { toolCalls = new[] { new { name = "resampler_synthesize", arguments = new { sourceRate = 384000, targetRate = 44100, band = 4000, snrDb = 60, board = "rp2040", language = "c_pico_sdk" } } } },
            new { content = "Выбрана ИГФ+К+ПФ (K = 3, O = 15, A = 80): ОСШ 73,9 дБ, загрузка RP2040 58 %." },
        });
        JsonElement r = await server.Ok("assistant_ask", new { message = "Нужно перевести поток с АЦП 384 кГц на 44,1 кГц. Полоса до 4 кГц, шум не хуже -60 дБ. Raspberry Pi Pico, Pico SDK." });
        output.WriteLine(r.ToString());
        JsonElement[] calls = [.. r.GetProperty("toolCalls").EnumerateArray()];
        Assert.Equal(["resampler_spec_check", "resampler_synthesize"], calls.Select(c => c.GetProperty("tool").GetString()));
        Assert.All(calls, c => Assert.False(c.GetProperty("error").GetBoolean()));
        Assert.Contains("rp2040", calls[0].GetProperty("result").GetString());
        Assert.Contains("ОСШ -60 дБ принято как 60 дБ", calls[0].GetProperty("result").GetString());
        Assert.Contains("выбрана ИГФ+К+ПФ K = 3, O = 15, A = 80", calls[1].GetProperty("result").GetString());
        Assert.Contains("ИГФ+К+ПФ", r.GetProperty("answer").GetString());
        Assert.Equal(3, r.GetProperty("steps").GetInt32());
    }

    /// <summary>Диалог: история передается клиентом; ответ без вызова инструментов (вопрос пользователю).</summary>
    [Fact]
    public async Task Ask_MissingValue_AsksWithoutTools()
    {
        await UseScript("ask", new object[] { new { content = "Какое требуемое отношение сигнал/шум, дБ?" } });
        JsonElement r = await server.Ok("assistant_ask", new
        {
            message = "Нужно преобразовать 384 кГц в 48 кГц на Raspberry Pi Pico, прошивка на C (Pico SDK). Полоса 4 кГц.",
            history = new[] { new { role = "user", text = "Привет" }, new { role = "assistant", text = "Здравствуйте! Опишите ТЗ." } },
        });
        Assert.Empty(r.GetProperty("toolCalls").EnumerateArray());
        Assert.Contains("?", r.GetProperty("answer").GetString());
    }

    /// <summary>Ассистенту не дана работа с платой: вызов board_run — ошибка инструмента, а не запись на плату.</summary>
    [Fact]
    public async Task Ask_BoardRunNotAvailable()
    {
        await UseScript("board", new object[]
        {
            new { toolCalls = new[] { new { name = "board_run", arguments = new { board = "rp2040", port = "COM8", scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 4000 } } } },
            new { content = "Запись на плату недоступна." },
        });
        JsonElement r = await server.Ok("assistant_ask", new { message = "Запиши на плату" });
        output.WriteLine(r.ToString());
        JsonElement call = Assert.Single(r.GetProperty("toolCalls").EnumerateArray());
        Assert.Equal("board_run", call.GetProperty("tool").GetString());
        Assert.DoesNotContain("flash", call.GetProperty("result").GetString());
    }

    /// <summary>
    /// Случай 18 оценки: проверка нашла ошибку, а модель все равно вызывает синтез, подменив среду. Синтез отказывает — требования не меняются
    /// без пользователя; синтез без проверки тоже не выполняется.
    /// </summary>
    [Fact]
    public async Task Ask_SynthesisRefusedAfterFailedCheck()
    {
        await UseScript("refuse", new object[]
        {
            new { toolCalls = new[] { new { name = "resampler_synthesize", arguments = new { sourceRate = 48000, targetRate = 16000, band = 4000, snrDb = 40, board = "atmega328p", language = "c_arduino" } } } },
            new { toolCalls = new[] { new { name = "resampler_spec_check", arguments = new { sourceRate = "48 кГц", targetRate = "16 кГц", band = "4 кГц", snrDb = "40 дБ", board = "Arduino Uno", language = "MicroPython" } } } },
            new { toolCalls = new[] { new { name = "resampler_synthesize", arguments = new { sourceRate = 48000, targetRate = 16000, band = 4000, snrDb = 40, board = "atmega328p", language = "c_arduino" } } } },
            new { content = "MicroPython для Arduino Uno не поддерживается. Какую среду использовать?" },
        });
        JsonElement r = await server.Ok("assistant_ask", new { message = "48 кГц в 16 кГц, полоса 4 кГц, ОСШ 40 дБ, Arduino Uno, MicroPython" });
        output.WriteLine(r.ToString());
        JsonElement[] calls = [.. r.GetProperty("toolCalls").EnumerateArray()];
        Assert.Equal(3, calls.Length);
        Assert.True(calls[0].GetProperty("error").GetBoolean());
        Assert.Contains("Сначала проверьте ТЗ", calls[0].GetProperty("result").GetString());
        Assert.True(calls[2].GetProperty("error").GetBoolean());
        Assert.Contains("ТЗ не прошло проверку", calls[2].GetProperty("result").GetString());
        Assert.DoesNotContain("нет схемы", calls[2].GetProperty("result").GetString());
    }

    /// <summary>Настройки: ключ сохраняется зашифрованным, в ответах его нет; сервер по умолчанию — Ollama.</summary>
    [Fact]
    public async Task Configure_KeyIsProtected()
    {
        JsonElement c = await server.Ok("assistant_configure", new { backend = "openrouter", apiKey = "sk-test-12345", model = "x/y" });
        Assert.Equal("сохранен зашифрованным", c.GetProperty("keySource").GetString());
        string file = File.ReadAllText(McpServer.LlmSettingsPath);
        Assert.DoesNotContain("sk-test-12345", file);
        JsonElement p = await server.Ok("assistant_providers", new { });
        Assert.DoesNotContain("sk-test-12345", p.ToString());
        Assert.Contains(p.GetProperty("backends").EnumerateArray(), b => b.GetProperty("id").GetString() == "ollama" && b.GetProperty("local").GetBoolean());
        await server.Ok("assistant_configure", new { backend = "openrouter", apiKey = "" });
        Assert.Equal("не задан", (await server.Ok("assistant_providers", new { })).GetProperty("current").GetProperty("keySource").GetString());
    }

    /// <summary>
    /// Проверка ТЗ — как validate_spec диссертации: синонимы плат и сред, килогерцы, отрицательное ОСШ, все ошибки сразу (случаи 18–20 оценки).
    /// </summary>
    [Theory]
    [InlineData("44,1", "48", "4", "60", "ESP32", "ESP-IDF", true, "esp32|c_esp_idf|44100|48000|4000")]
    [InlineData("384000", "44100", "4", "60", "Pico", "Pico SDK", true, "rp2040|c_pico_sdk|384000|44100|4000")]
    [InlineData("48 кГц", "44,1 кГц", "4 кГц", "60 дБ", "ESP32", "Arduino IDE", true, "esp32|c_arduino|48000|44100|4000")]
    [InlineData("384 кГц", "44,1 кГц", "4 кГц", "шум −60 дБ", "Raspberry Pi Pico", "C (Pico SDK)", true, "rp2040|c_pico_sdk|384000|44100|4000")]
    [InlineData("48000", "16000", "4000", "40", "Arduino Uno", "MicroPython", false, "среда micropython не поддерживается для atmega328p")]
    [InlineData("48000", "16000", "10000", "60", "Raspberry Pi Pico", "C (Pico SDK)", false, "полоса 10000 Гц должна быть больше нуля и меньше половины меньшей частоты (8000 Гц)")]
    [InlineData("48000", "44100", "4000", "120", "ESP32", "ESP-IDF", false, "требуемое ОСШ 120 дБ вне допустимого диапазона 20–90 дБ")]
    [InlineData("384000", "48000", "4000", null, "Raspberry Pi Pico", "Pico SDK", false, "нет поля snrDb")]
    public async Task SpecCheck_LikeThesisAgent(string fs, string ft, string band, string? snr, string board, string lang, bool ok, string expect)
    {
        JsonElement r = await server.Ok("resampler_spec_check", new { sourceRate = fs, targetRate = ft, band, snrDb = snr, board, language = lang });
        output.WriteLine(r.ToString());
        Assert.Equal(ok, r.GetProperty("ok").GetBoolean());
        if (ok)
        {
            string got = string.Join("|", r.GetProperty("board").GetString(), r.GetProperty("language").GetString(), r.GetProperty("sourceRate"), r.GetProperty("targetRate"), r.GetProperty("band"));
            Assert.Equal(expect, got);
        }
        else
        {
            Assert.Contains(r.GetProperty("errors").EnumerateArray(), e => e.GetString()!.Contains(expect, StringComparison.Ordinal));
        }
    }
}
