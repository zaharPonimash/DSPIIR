using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Статусы долгих вызовов через MCP: клиент передает progressToken, сервер присылает notifications/progress с текстом шага.
/// Проверяется, что шаги приходят по порядку, все — до ответа, и что их сообщают синтез, ассистент (вместе с вложенным синтезом),
/// внешние утилиты сборки и рисование графиков.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class StatusTests(McpServer server, ITestOutputHelper output)
{
    private sealed class Collect : IProgress<ProgressNotificationValue>
    {
        public ConcurrentQueue<ProgressNotificationValue> Items { get; } = new();

        public void Report(ProgressNotificationValue value) => Items.Enqueue(value);
    }

    private async Task<(CallToolResult Result, string[] Statuses)> CallWithStatus(string tool, object args)
    {
        Dictionary<string, object?> map = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        var progress = new Collect();
        CallToolResult r = await server.Client.CallToolAsync(tool, map, progress);
        // Клиент MCP обрабатывает уведомления параллельно: порядок восстанавливается по номеру шага
        ProgressNotificationValue[] items = [.. progress.Items.OrderBy(v => v.Progress)];
        foreach (ProgressNotificationValue v in items)
        {
            output.WriteLine($"{v.Progress}: {v.Message}");
        }

        Assert.False(r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        // Номера шагов идут подряд с 1: ни один статус не потерян, все пришли до ответа
        Assert.Equal(Enumerable.Range(1, items.Length).Select(i => (float)i), items.Select(v => v.Progress));
        return (r, [.. items.Select(v => v.Message ?? string.Empty)]);
    }

    [Fact]
    public async Task Synthesis_ReportsGridModelingAndPlots()
    {
        (_, string[] s) = await CallWithStatus("resampler_synthesize", new { sourceRate = 384000, targetRate = 44100, band = 4000, snrDb = 60, board = "rp2040", language = "c_pico_sdk" });
        Assert.Contains(s, m => m.StartsWith("Сетка", StringComparison.Ordinal));
        Assert.Contains(s, m => m.StartsWith("Моделирование ", StringComparison.Ordinal) && m.Contains(" из 70: ", StringComparison.Ordinal));
        Assert.Equal("Рисуются графики", s[^1]);
    }

    [Fact]
    public async Task Synthesis_NoPlots_NoPlotStatus()
    {
        (_, string[] s) = await CallWithStatus("resampler_synthesize", new { sourceRate = 48000, targetRate = 16000, band = 4000, snrDb = 40, board = "rp2040", language = "c_pico_sdk", plots = false });
        Assert.NotEmpty(s);
        Assert.DoesNotContain("Рисуются графики", s);
    }

    /// <summary>Ассистент: запрос к модели, вызовы инструментов и шаги вложенного синтеза приходят клиенту во время assistant_ask.</summary>
    [Fact]
    public async Task Assistant_ReportsModelToolsAndNestedSynthesis()
    {
        string script = Path.Combine(Path.GetTempPath(), "dspiir-test", "status.json");
        File.WriteAllText(script, JsonSerializer.Serialize(new object[]
        {
            new { toolCalls = new[] { new { name = "resampler_spec_check", arguments = new { sourceRate = "48 кГц", targetRate = "16 кГц", band = "4 кГц", snrDb = "40", board = "Pico", language = "Pico SDK" } } } },
            new { toolCalls = new[] { new { name = "resampler_synthesize", arguments = new { sourceRate = 48000, targetRate = 16000, band = 4000, snrDb = 40, board = "rp2040", language = "c_pico_sdk" } } } },
            new { content = "Готово." },
        }));
        await server.Ok("assistant_configure", new { backend = "scripted", script });
        (_, string[] s) = await CallWithStatus("assistant_ask", new { message = "48 кГц в 16 кГц" });
        Assert.StartsWith("Запрос к модели", s[0], StringComparison.Ordinal);
        Assert.Contains("resampler_spec_check: готово; запрос к модели", s);
        Assert.Contains(s, m => m.StartsWith("Моделирование", StringComparison.Ordinal));
        Assert.Contains("resampler_synthesize: готово; запрос к модели", s);
    }

    /// <summary>Сверка с моделью собирает код C компилятором: запуск и итог утилиты приходят статусами.</summary>
    [Fact]
    public async Task VerifyHost_ReportsCompilerRun()
    {
        (_, string[] s) = await CallWithStatus("firmware_verify_host", new
        {
            name = "lp600", sampleRate = 600.0, family = "elliptic", bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 },
            tones = new[] { 10.0, 40.0 }, duration = 0.5,
        });
        Assert.Contains(s, m => m.StartsWith("Запуск", StringComparison.Ordinal));
        Assert.Contains(s, m => m.Contains(": готово за", StringComparison.Ordinal));
    }

    /// <summary>Без progressToken (обычный вызов) инструмент отвечает как прежде.</summary>
    [Fact]
    public async Task WithoutToken_SameAnswer()
    {
        JsonElement r = await server.Ok("resampler_spec_check", new { sourceRate = "48 кГц", targetRate = "16 кГц", band = "4 кГц", snrDb = "40", board = "Pico", language = "Pico SDK" });
        Assert.True(r.GetProperty("ok").GetBoolean());
    }
}
