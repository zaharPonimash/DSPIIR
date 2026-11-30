using System.Diagnostics;
using System.Text.Json;
using AI.LLM.Agents;
using AI.LLM.Agents.Memory;
using AI.LLM.Clients.Base;
using AI.LLM.Core.Abstractions;
using AI.LLM.Core.Models.Common.Messages;
using AI.LLM.Services.LLM;
using DSPIIR.Mcp.Tools;

namespace DSPIIR.Mcp.Assistant;

/// <summary>Реплика диалога, которую клиент передает обратно (сервер не хранит диалог).</summary>
public sealed record ChatTurn(string Role, string Text);

/// <summary>Вызов инструмента в ответе ассистента: что вызвано, с какими аргументами и что вернулось (кратко).</summary>
public sealed record AssistantToolCall(int Step, string Tool, string Arguments, bool Error, string Result);

/// <summary>Ответ ассистента.</summary>
public sealed record AssistantAnswer(string Answer, IReadOnlyList<AssistantToolCall> ToolCalls, string Backend, string Model, int Steps,
    double ElapsedSeconds, int? PromptTokens, int? CompletionTokens);

/// <summary>
/// Ассистент на уровне MCP (как слой агента диссертации, tools/srcsynth/agent.py): языковая модель переводит ТЗ из текста в параметры,
/// вызывает инструменты DSPIIR и объясняет результат; сама ничего не рассчитывает. Агент — AI.LLM (цикл вызова инструментов),
/// инструменты — те же классы, что у сервера MCP, кроме работы с платой (запись программ на плату вызывает только человек).
/// </summary>
public static class AssistantService
{
    public const string SystemPrompt = """
        Ты помощник инженера в программе DSPIIR: синтез цифровых фильтров и трактов преобразования частоты дискретизации (ПЧД)
        для встраиваемых вычислителей. Ты НЕ рассчитываешь коэффициенты, параметры структур, такты и НЕ пишешь программный код сам.
        Все расчеты выполняют инструменты; отвечай только сведениями из их ответов.
        Тракт передискретизации по ТЗ:
        1. Извлеки из сообщения шесть величин: исходную и целевую частоты дискретизации (Гц), полосу полезного сигнала (Гц), требуемое
           отношение сигнал/шум (дБ, положительное; «шум −60 дБ» означает ОСШ 60 дБ), вычислитель и среду разработки. Названия платы и
           среды передавай как написал пользователь: инструменты сами приводят их к допустимым значениям.
        2. Если хотя бы одной величины нет в тексте явно, НЕ угадывай, НЕ подставляй значение по умолчанию и НЕ вызывай инструменты:
           задай пользователю вопрос со знаком «?». Название платы без среды допустимо, если среда однозначно следует из платы
           (Arduino Uno программируется в среде Arduino).
        3. Когда все величины известны, вызови resampler_spec_check. Если инструмент сообщает об ошибке в требованиях (недопустимое ОСШ,
           полоса, сочетание платы и среды), НЕ меняй требования сам: объясни причину и спроси, как поступить.
        4. После успешной проверки вызови resampler_synthesize с нормализованными значениями из ответа проверки (sourceRate, targetRate,
           band, snrDb, board, language).
        5. Сообщи результат по ответу инструмента: выбранную структуру (ИГФ — интегрально-гребенчатый фильтр, К — корректор,
           ПФ — полифазный КИХ-фильтр, Ф — фильтр Фэрроу; K — число каскадов ИГФ, O — длина корректора, A — затухание, дБ,
           p — степень полинома Фэрроу), ОСШ, загрузку вычислителя, память; если result не ok — причину. Ничего не добавляй от себя.
        Список поддерживаемых плат и сред — board_list.
        Отвечай по-русски, кратко.
        """;

    /// <summary>
    /// Инструменты ассистента — узкий набор, как у агента диссертации (list_platforms, validate_spec, synthesize): список плат,
    /// проверка ТЗ, синтез тракта. Небольшие локальные модели (qwen3:8b) при двух десятках инструментов с большими схемами
    /// путаются: проверка показала вызов firmware_generate с выдуманными аргументами вместо синтеза. Работа с платой не дается.
    /// </summary>
    public static object[] Tools() => [new AssistantToolset()];

    public static ILLMClient Client(LlmSettings s)
    {
        if (s.Backend == LlmBackends.Scripted)
        {
            return new ScriptedLlm(s.Script ?? throw new InvalidOperationException("Для подставной модели не задан сценарий (script)."));
        }

        string model = s.EffectiveModel ?? throw new InvalidOperationException($"Не задана модель для сервера {s.BackendInfo.Name}.");
        string? key = s.Key();
        if (s.BackendInfo.NeedsKey && string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException($"Для {s.BackendInfo.Name} нужен ключ: сохраните его в окне «Модель и провайдер» " +
                $"или задайте переменную {s.EffectiveKeyVariable}.");
        }

        var api = new ChatLLMApi(key ?? "local", model, string.Empty) { ApiUrl = s.EffectiveEndpoint };
        return new LLMBase(api);
    }

    public static async Task<AssistantAnswer> AskAsync(string message, IReadOnlyList<ChatTurn>? history, Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        LlmSettings s = LlmSettings.Load();
        ILLMClient llm = Client(s);
        var builder = AgentBuilder.Create().WithLLM(llm).WithSystemPrompt(SystemPrompt).WithMemory(new HistoryMemory(history ?? []))
            .WithMaxIterations(8).WithTemperature(0.1);
        foreach (object t in Tools())
        {
            builder.WithTools(t);
        }

        Agent agent = builder.Build();
        var calls = new List<AssistantToolCall>();
        int step = 0;
        agent.OnStepCompleted += (_, st) =>
        {
            step = st.StepNumber;
        };
        agent.OnToolExecuted += (_, r) =>
        {
            calls.Add(new AssistantToolCall(step + 1, r.ToolName, string.Empty, IsError(r.Content), Short(r.Content)));
            progress?.Invoke($"{r.ToolName}: {(IsError(r.Content) ? "ошибка" : "готово")}; запрос к модели");
        };
        var watch = Stopwatch.StartNew();
        progress?.Invoke($"Запрос к модели {(s.Backend == LlmBackends.Scripted ? "сценарий" : s.EffectiveModel)} ({s.BackendInfo.Name})");
        AgentResult result = await agent.RunAsync(message, cancellationToken);

        // Аргументы вызовов — из шагов агента (событие инструмента их не несет)
        var args = result.Steps.SelectMany(st => (st.ToolCalls ?? []).Select(c => (st.StepNumber, c.Function?.Name, c.Function?.Arguments))).ToList();
        for (int i = 0; i < calls.Count && i < args.Count; i++)
        {
            calls[i] = calls[i] with { Step = args[i].StepNumber, Arguments = args[i].Arguments ?? string.Empty };
        }

        return new AssistantAnswer(result.Answer ?? string.Empty, calls, s.BackendInfo.Name, s.Backend == LlmBackends.Scripted ? "сценарий" : s.EffectiveModel ?? "",
            result.TotalSteps, watch.Elapsed.TotalSeconds, result.Usage?.PromptTokens, result.Usage?.CompletionTokens);
    }

    private static bool IsError(string? content) =>
        content != null && (content.StartsWith("ОШИБКА", StringComparison.Ordinal) || content.Contains("An error occurred", StringComparison.Ordinal)
            || content.StartsWith("Ошибка", StringComparison.Ordinal));

    /// <summary>Краткий результат вызова для протокола (полный ответ инструмента получает только модель).</summary>
    private static string Short(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument d = JsonDocument.Parse(content);
            JsonElement r = d.RootElement;
            if (r.ValueKind == JsonValueKind.Object)
            {
                var parts = new List<string>();
                foreach (string k in new[] { "result", "ok", "errors", "notes", "design", "filterOrder", "taps", "outputDir" })
                {
                    if (r.TryGetProperty(k, out JsonElement v))
                    {
                        parts.Add($"{k}: {(v.ValueKind == JsonValueKind.Array ? string.Join("; ", v.EnumerateArray().Select(x => x.ToString())) : v.ToString())}");
                    }
                }

                if (r.TryGetProperty("chosen", out JsonElement c) && c.ValueKind == JsonValueKind.Object)
                {
                    parts.Add($"выбрана {c.GetProperty("structure").GetString()} " +
                              string.Join(", ", c.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {p.Value}")));
                }

                if (parts.Count > 0)
                {
                    return string.Join(" | ", parts);
                }
            }
        }
        catch (JsonException)
        {
        }

        return content.Length <= 300 ? content : content[..300] + "…";
    }

    /// <summary>Память агента из реплик, присланных клиентом.</summary>
    private sealed class HistoryMemory(IReadOnlyList<ChatTurn> history) : IAgentMemory
    {
        public Task<List<LLMMessage>> BuildContextAsync(string query, string systemPrompt)
        {
            var m = new List<LLMMessage> { LLMMessage.CreateMessage(Roles.System, systemPrompt) };
            foreach (ChatTurn t in history)
            {
                m.Add(LLMMessage.CreateMessage(t.Role == "assistant" ? Roles.Assistant : Roles.User, t.Text));
            }

            m.Add(LLMMessage.CreateMessage(Roles.User, query));
            return Task.FromResult(m);
        }

        public Task SaveInteractionAsync(string query, string answer, List<LLMMessage> fullHistory) => Task.CompletedTask;

        public Task ClearAsync() => Task.CompletedTask;
    }
}
