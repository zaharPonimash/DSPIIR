using System.Text.Json;
using AI.LLM.Core.Abstractions;
using AI.LLM.Core.Models.Common.Messages;
using AI.LLM.Core.Models.Common.Responses;
using AI.LLM.Core.Models.Common.ToolCalling;
using AI.LLM.Core.Models.Common.Requests;

namespace DSPIIR.Mcp.Assistant;

/// <summary>
/// Подставная модель для проверок без сети: по очереди отдает ответы из сценария (JSON-массив шагов
/// {"content": "...", "toolCalls": [{"name": "...", "arguments": {...}}]}). Так проверяется весь путь ассистента —
/// вызовы инструментов DSPIIR, протокол шагов, ответ — без обращения к настоящей модели.
/// </summary>
public sealed class ScriptedLlm : ILLMClient
{
    private readonly List<JsonElement> _steps;
    private int _next;

    public ScriptedLlm(string scriptPath)
    {
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException($"Сценарий подставной модели не найден: {scriptPath}");
        }

        _steps = [.. JsonDocument.Parse(File.ReadAllText(scriptPath)).RootElement.Clone().EnumerateArray()];
    }

    public Task<string> SendAsync(string text, GenerateSettings generateSettings = null!, CancellationToken cancellationToken = default) =>
        Task.FromResult(Next().Content?.ToString() ?? string.Empty);

    public Task<string> SendAsync(IEnumerable<LLMMessage> messages, GenerateSettings generateSettings = null!, CancellationToken cancellationToken = default) =>
        Task.FromResult(Next().Content?.ToString() ?? string.Empty);

    public Task<ChatCompletionsResponse> SendFullAsync(IEnumerable<LLMMessage> messages, GenerateSettings generateSettings = null!,
        CancellationToken cancellationToken = default)
    {
        LLMMessage m = Next();
        return Task.FromResult(new ChatCompletionsResponse
        {
            Model = LlmBackends.Scripted,
            Choices = [new Choice { Index = 0, Message = m, FinishReason = m.ToolCalls is { Count: > 0 } ? "tool_calls" : "stop" }],
        });
    }

    public Task<int> TokenizeAsync(IEnumerable<LLMMessage> messages, CancellationToken cancellationToken = default) => Task.FromResult(0);

    private LLMMessage Next()
    {
        if (_next >= _steps.Count)
        {
            return new LLMMessage(LLMMessage.AssistantRole, "Сценарий подставной модели закончился.");
        }

        JsonElement s = _steps[_next++];
        var m = new LLMMessage(LLMMessage.AssistantRole, s.TryGetProperty("content", out JsonElement c) ? c.GetString() ?? string.Empty : string.Empty);
        if (s.TryGetProperty("toolCalls", out JsonElement calls))
        {
            m.ToolCalls = [.. calls.EnumerateArray().Select((t, i) => new ToolCall
            {
                Id = $"call_{_next}_{i}", Type = "function",
                Function = new FunctionCall { Name = t.GetProperty("name").GetString(), Arguments = t.GetProperty("arguments").GetRawText() },
            })];
        }

        return m;
    }
}
