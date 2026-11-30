using DSPIIR.Core;
using System.ComponentModel;
using System.Net.Http.Headers;
using System.Text.Json;
using AI.LLM.Agents.Tools;
using DSPIIR.Mcp.Assistant;

namespace DSPIIR.Mcp.Tools;

/// <summary>Ассистент на языковой модели (уровень MCP): настройки провайдера и запрос на естественном языке.</summary>
public sealed class AssistantTools
{
    private const string Backend = "Сервер модели: openrouter, openai, anthropic, gemini, deepseek, mistral, groq, together, ollama, vllm, llamacpp, lmstudio, localai, jan, custom";
    private const string Endpoint = "Адрес chat/completions; пусто — адрес сервера по умолчанию";
    private const string Model = "Модель у сервера (например qwen3:8b для Ollama); пусто — по умолчанию";
    private const string Key = "Ключ API: сохраняется зашифрованным для текущего пользователя Windows; пустая строка — удалить сохраненный; не задан — не менять";
    private const string KeyVariable = "Переменная окружения с ключом (если ключ не сохранен)";
    private const string Message = "Сообщение пользователя: ТЗ или вопрос на естественном языке";
    private const string History = "Предыдущие реплики диалога [{role: user|assistant, text}] — сервер диалог не хранит";

    [AgentTool("assistant_providers", "Серверы языковых моделей для ассистента (облачные и локальные, как в Sharpp) и текущие настройки: сервер, адрес, " +
        "модель, откуда ключ (сам ключ не возвращается), файл настроек.")]
    public string Providers() => ToolJson.Run(() =>
    {
        LlmSettings s = LlmSettings.Load();
        return new
        {
            backends = LlmBackends.All, current = new
            {
                backend = s.Backend, endpoint = s.EffectiveEndpoint, model = s.EffectiveModel, keyVariable = s.EffectiveKeyVariable, keySource = s.KeySource(),
            },
            settingsPath = LlmSettings.Path,
        };
    });

    [AgentTool("assistant_configure", "Сохранить настройки ассистента: сервер модели, адрес, модель, ключ (шифруется DPAPI) или переменную ключа.")]
    public string Configure(
        [ToolParameter(Backend)][Description(Backend)] string backend,
        [ToolParameter(Endpoint, Required = false)][Description(Endpoint)] string? endpoint = null,
        [ToolParameter(Model, Required = false)][Description(Model)] string? model = null,
        [ToolParameter(Key, Required = false)][Description(Key)] string? apiKey = null,
        [ToolParameter(KeyVariable, Required = false)][Description(KeyVariable)] string? keyVariable = null,
        [ToolParameter("Только для проверок: путь к сценарию подставной модели (backend = scripted)", Required = false)][Description("Сценарий подставной модели")] string? script = null) =>
        ToolJson.Run(() =>
        {
            LlmSettings s = LlmSettings.Load();
            if (backend != LlmBackends.Scripted && LlmBackends.All.All(b => b.Id != backend))
            {
                throw new Core.SpecificationException($"Неизвестный сервер «{backend}». Допустимо: {string.Join(", ", LlmBackends.All.Select(b => b.Id))}.");
            }

            if (s.Backend != backend)
            {
                s.Endpoint = null;
                s.Model = null;
                s.KeyVariable = null;
            }

            s.Backend = backend;
            s.Endpoint = endpoint ?? s.Endpoint;
            s.Model = model ?? s.Model;
            s.KeyVariable = keyVariable ?? s.KeyVariable;
            s.Script = script ?? s.Script;
            if (apiKey != null)
            {
                s.SetKey(apiKey);
            }

            s.Save();
            return new { backend = s.Backend, endpoint = s.EffectiveEndpoint, model = s.EffectiveModel, keySource = s.KeySource(), settingsPath = LlmSettings.Path };
        });

    [AgentTool("assistant_models", "Проверить подключение к серверу модели: запросить список моделей (GET …/models) с текущими адресом и ключом.")]
    public string Models() => ToolJson.Run(() =>
    {
        LlmSettings s = LlmSettings.Load();
        if (s.Backend == LlmBackends.Scripted)
        {
            return new { ok = true, models = new[] { "сценарий" }, error = (string?)null };
        }

        string url = s.EffectiveEndpoint;
        int cut = url.LastIndexOf("/chat/completions", StringComparison.Ordinal);
        string modelsUrl = (cut > 0 ? url[..cut] : url.TrimEnd('/')) + "/models";
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
        if (s.Key() is { Length: > 0 } key)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        try
        {
            using HttpResponseMessage resp = http.Send(req);
            string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
            {
                return new { ok = false, models = Array.Empty<string>(), error = (string?)$"{(int)resp.StatusCode} {resp.ReasonPhrase}: {Trim(body)}" };
            }

            using JsonDocument d = JsonDocument.Parse(body);
            string[] ids = d.RootElement.TryGetProperty("data", out JsonElement data)
                ? [.. data.EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order()]
                : [];
            return new { ok = true, models = ids, error = (string?)null };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new { ok = false, models = Array.Empty<string>(), error = (string?)$"{modelsUrl}: {e.Message}" };
        }
    });

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "…";

    [AgentTool("assistant_ask", "Запрос к ассистенту на естественном языке (как слой агента диссертации): модель извлекает ТЗ, при нехватке величин " +
        "задает вопрос, вызывает инструменты DSPIIR (проверка ТЗ, синтез тракта, КИХ, БИХ, анализ, код) и объясняет результат только по их " +
        "ответам. Возвращает ответ, вызовы инструментов с аргументами и кратким итогом, модель, время, токены.")]
    public string Ask(
        [ToolParameter(Message)][Description(Message)] string message,
        [ToolParameter(History, Required = false)][Description(History)] ChatTurn[]? history = null) =>
        ToolJson.Run(() => AssistantService.AskAsync(message, history, ToolStatus.Report).GetAwaiter().GetResult());
}
