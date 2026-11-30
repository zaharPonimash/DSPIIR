using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSPIIR.Mcp.Assistant;

/// <summary>Сервер языковой модели: облачный или локальный, с OpenAI-совместимым адресом chat/completions (список как в Sharpp).</summary>
/// <param name="Mark">Буквы плитки, если нет логотипа.</param>
/// <param name="KeyVariable">Переменная окружения ключа по умолчанию (облачные серверы).</param>
public sealed record LlmBackend(string Id, string Name, string Mark, string Endpoint, bool Local, bool NeedsKey, string? KeyVariable = null, string? DefaultModel = null);

/// <summary>Серверы моделей для ассистента (ModelBackends.Chat в Sharpp) и подставная модель для проверок без сети.</summary>
public static class LlmBackends
{
    public const string Scripted = "scripted";

    public static readonly LlmBackend[] All =
    [
        new("openrouter", "OpenRouter", "OR", "https://openrouter.ai/api/v1/chat/completions", false, true, "OPENROUTER_API_KEY", "anthropic/claude-sonnet-4.5"),
        new("openai", "OpenAI", "OA", "https://api.openai.com/v1/chat/completions", false, true, "OPENAI_API_KEY", "gpt-4.1-mini"),
        new("anthropic", "Anthropic", "An", "https://api.anthropic.com/v1/chat/completions", false, true, "ANTHROPIC_API_KEY", "claude-sonnet-4-5"),
        new("gemini", "Google Gemini", "Ge", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", false, true, "GEMINI_API_KEY", "gemini-2.5-flash"),
        new("deepseek", "DeepSeek", "DS", "https://api.deepseek.com/chat/completions", false, true, "DEEPSEEK_API_KEY", "deepseek-chat"),
        new("mistral", "Mistral", "Mi", "https://api.mistral.ai/v1/chat/completions", false, true, "MISTRAL_API_KEY", "mistral-large-latest"),
        new("groq", "Groq", "Gq", "https://api.groq.com/openai/v1/chat/completions", false, true, "GROQ_API_KEY"),
        new("together", "Together AI", "To", "https://api.together.xyz/v1/chat/completions", false, true, "TOGETHER_API_KEY"),
        new("ollama", "Ollama", "Ol", "http://localhost:11434/v1/chat/completions", true, false, null, "qwen3:8b"),
        new("vllm", "vLLM", "vL", "http://localhost:8000/v1/chat/completions", true, false),
        new("llamacpp", "llama.cpp", "lc", "http://localhost:8080/v1/chat/completions", true, false),
        new("lmstudio", "LM Studio", "LM", "http://localhost:1234/v1/chat/completions", true, false),
        new("localai", "LocalAI", "LA", "http://localhost:8080/v1/chat/completions", true, false),
        new("jan", "Jan", "Ja", "http://localhost:1337/v1/chat/completions", true, false),
        new("custom", "OpenAI API", "AI", "http://localhost:8080/v1/chat/completions", true, true),
    ];

    public static LlmBackend Find(string id) => All.FirstOrDefault(b => b.Id == id)
        ?? (id == Scripted ? new LlmBackend(Scripted, "Подставная модель (проверки)", "Sc", string.Empty, true, false) : All[8]);
}

/// <summary>
/// Настройки ассистента: сервер, адрес, модель, ключ. Файл %APPDATA%\DSPIIR\llm.json (или путь из DSPIIR_LLM_SETTINGS).
/// Ключ хранится зашифрованным для текущего пользователя Windows (DPAPI, как в Sharpp) или берется из переменной окружения.
/// </summary>
public sealed class LlmSettings
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DSPIIR.LlmSettings");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    [JsonPropertyName("backend")] public string Backend { get; set; } = "ollama";
    [JsonPropertyName("endpoint")] public string? Endpoint { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("keyVariable")] public string? KeyVariable { get; set; }
    [JsonPropertyName("protectedKey")] public string? ProtectedKey { get; set; }

    /// <summary>Для подставной модели: путь к сценарию ответов (JSON).</summary>
    [JsonPropertyName("script")] public string? Script { get; set; }

    public static string Path => Environment.GetEnvironmentVariable("DSPIIR_LLM_SETTINGS") is { Length: > 0 } p
        ? p
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DSPIIR", "llm.json");

    public static LlmSettings Load() => File.Exists(Path)
        ? JsonSerializer.Deserialize<LlmSettings>(File.ReadAllText(Path)) ?? new LlmSettings()
        : new LlmSettings();

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(this, Options));
    }

    public LlmBackend BackendInfo => LlmBackends.Find(Backend);

    public string EffectiveEndpoint => Endpoint is { Length: > 0 } e ? e : BackendInfo.Endpoint;

    public string? EffectiveModel => Model is { Length: > 0 } m ? m : BackendInfo.DefaultModel;

    public string? EffectiveKeyVariable => KeyVariable is { Length: > 0 } v ? v : BackendInfo.KeyVariable;

    /// <summary>Ключ: сохраненный (расшифровывается) или из переменной окружения; null — нет.</summary>
    public string? Key()
    {
        if (ProtectedKey is { Length: > 0 } p && OperatingSystem.IsWindows())
        {
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        return EffectiveKeyVariable is { Length: > 0 } v ? Environment.GetEnvironmentVariable(v) : null;
    }

    /// <summary>Откуда ключ (для показа, без самого ключа).</summary>
    public string KeySource() =>
        ProtectedKey is { Length: > 0 } ? "сохранен зашифрованным"
        : EffectiveKeyVariable is { Length: > 0 } v && Environment.GetEnvironmentVariable(v) is { Length: > 0 } ? $"из переменной {v}"
        : BackendInfo.NeedsKey ? "не задан" : "не нужен";

    public void SetKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            ProtectedKey = null;
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Шифрование ключа (DPAPI) есть только в Windows: задайте ключ переменной окружения.");
        }

        ProtectedKey = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
    }
}
