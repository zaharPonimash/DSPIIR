using System.ComponentModel;
using System.Text.Json;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Synthesis;
using DSPIIR.Mcp.Tools;

namespace DSPIIR.Mcp.Assistant;

/// <summary>
/// Инструменты ассистента — как у агента диссертации (list_platforms, validate_spec, synthesize): короткие ответы. Полный ответ
/// синтеза (все смоделированные варианты, отсеянные, протокол) модели не нужен и мешает: небольшая модель начинает пересказывать
/// поля JSON и додумывать. Модель получает итог — структуру, качество, загрузку, память, звенья и расшифровку сокращений.
/// </summary>
public sealed class AssistantToolset
{
    private static readonly SynthesisTools Synthesis = new();

    private static readonly Dictionary<string, string> Glossary = new()
    {
        ["ИГФ"] = "интегрально-гребенчатый фильтр (каскад интеграторов и гребенчатых звеньев, без умножений)",
        ["К"] = "корректирующий КИХ-фильтр, компенсирующий спад АЧХ ИГФ",
        ["ПФ"] = "полифазный КИХ-фильтр преобразования частоты в рациональное число раз",
        ["Ф"] = "фильтр Фэрроу (полиномиальная интерполяция с переменной дробной задержкой)",
        ["ПФM"] = "полифазный интерполятор, повышающий частоту в M раз",
        ["K"] = "число каскадов ИГФ", ["O"] = "длина корректирующего фильтра", ["A"] = "затухание полифазного фильтра, дБ",
        ["p"] = "степень полинома фильтра Фэрроу", ["M"] = "кратность предварительного повышения частоты", ["L2"] = "длина КИХ перед Фэрроу",
    };

    [AgentTool("board_list", "Поддерживаемые платы: ключ, название, частота, ОЗУ, флеш, FPU и допустимые среды разработки.")]
    public string Boards() => ToolJson.Run(() => BoardCatalog.All().Select(b => new
    {
        board = b.Id, b.Name, clockMHz = b.ClockHz / 1e6, ramBytes = b.RamBytes, flashBytes = b.FlashBytes, b.Fpu, languages = b.Languages.Append("c_generic"),
    }));

    [AgentTool("resampler_spec_check", "Проверка ТЗ на тракт до синтеза: приводит названия платы и среды к ключам, единицы (кГц, дБ) — к числам, " +
        "«шум −60 дБ» — к ОСШ 60 дБ; возвращает нормализованное ТЗ, все ошибки сразу и примечания. Вызывать, когда все шесть величин названы " +
        "пользователем; при ошибках требований не менять их самому, а спросить пользователя.")]
    public string Check(
        [ToolParameter("Исходная частота дискретизации, как назвал пользователь (например «384 кГц»)", Required = false)][Description("F_S")] string? sourceRate = null,
        [ToolParameter("Целевая частота дискретизации, как назвал пользователь (например «44,1 кГц»)", Required = false)][Description("F_T")] string? targetRate = null,
        [ToolParameter("Полоса полезного сигнала, как назвал пользователь (например «4 кГц»)", Required = false)][Description("B")] string? band = null,
        [ToolParameter("Требуемое ОСШ, как назвал пользователь (например «60 дБ» или «шум −60 дБ»)", Required = false)][Description("ОСШ")] string? snrDb = null,
        [ToolParameter("Плата, как назвал пользователь (например Raspberry Pi Pico, Arduino Uno, ESP32)", Required = false)][Description("Плата")] string? board = null,
        [ToolParameter("Среда разработки, как назвал пользователь, полностью (например «C (Pico SDK)», Arduino IDE, ESP-IDF, MicroPython)", Required = false)][Description("Среда")] string? language = null)
    {
        _lastCheck = SpecNormalizer.Check(new RawSynthesisSpec(sourceRate, targetRate, band, snrDb, board, language, null));
        return Synthesis.Check(sourceRate, targetRate, band, snrDb, board, language);
    }

    /// <summary>
    /// Последняя проверка ТЗ в этом вопросе (набор создается на каждый вопрос). Синтез — только по ТЗ, прошедшему проверку, и с теми же
    /// значениями: оценка показала, что qwen3:8b после ошибки проверки все равно вызывает синтез, а иногда сама меняет требование
    /// (MicroPython на c_arduino). Правило системного промпта «не менять требования» здесь закреплено в инструменте.
    /// </summary>
    private SpecCheck? _lastCheck;

    private string? Refusal(int sourceRate, int targetRate, int band, double snrDb, string board, string language)
    {
        const string Ask = " Синтез не выполнен. Не меняйте требования сами: сообщите пользователю, что не так, и спросите, как исправить.";
        if (_lastCheck is null)
        {
            return "Сначала проверьте ТЗ (resampler_spec_check) со значениями, как их назвал пользователь.";
        }

        if (!_lastCheck.Ok)
        {
            return "ТЗ не прошло проверку: " + string.Join("; ", _lastCheck.Errors) + "." + Ask;
        }

        bool same = _lastCheck.SourceRate == sourceRate && _lastCheck.TargetRate == targetRate && _lastCheck.Band == band
            && Math.Abs((_lastCheck.SnrDb ?? double.NaN) - snrDb) < 1e-9 && _lastCheck.Board == board && _lastCheck.Language == language;
        return same ? null
            : $"Значения синтеза не совпадают с проверенным ТЗ (sourceRate = {_lastCheck.SourceRate}, targetRate = {_lastCheck.TargetRate}, " +
              $"band = {_lastCheck.Band}, snrDb = {_lastCheck.SnrDb}, board = {_lastCheck.Board}, language = {_lastCheck.Language})." + Ask;
    }

    [AgentTool("resampler_synthesize", "Синтез тракта передискретизации по проверенному ТЗ (значения из ответа resampler_spec_check). Возвращает итог: " +
        "выбранную структуру и параметры, ОСШ, загрузку вычислителя, память, звенья, расшифровку сокращений (glossary) или причину отказа.")]
    public string Synthesize(
        [ToolParameter("F_S в герцах (из ответа проверки)")][Description("F_S")] int sourceRate,
        [ToolParameter("F_T в герцах (из ответа проверки)")][Description("F_T")] int targetRate,
        [ToolParameter("Полоса в герцах (из ответа проверки)")][Description("B")] int band,
        [ToolParameter("ОСШ, дБ (из ответа проверки)")][Description("ОСШ")] double snrDb,
        [ToolParameter("Ключ платы (из ответа проверки)")][Description("Плата")] string board,
        [ToolParameter("Ключ среды (из ответа проверки)")][Description("Среда")] string language)
    {
        if (Refusal(sourceRate, targetRate, band, snrDb, board, language) is { } refusal)
        {
            throw new ModelContextProtocol.McpException(refusal);
        }

        string full = Synthesis.Synthesize(sourceRate, targetRate, band, snrDb, board, language);
        try
        {
            using JsonDocument d = JsonDocument.Parse(full);
            JsonElement r = d.RootElement;
            JsonElement c = r.GetProperty("chosen");
            object? chosen = c.ValueKind != JsonValueKind.Object ? null : new
            {
                structure = c.GetProperty("structure").GetString(),
                parameters = c.GetProperty("parameters"),
                snrDb = Math.Round(c.GetProperty("snrDb").GetDouble(), 1),
                load = c.GetProperty("load").ValueKind == JsonValueKind.Number ? $"{c.GetProperty("load").GetDouble() * 100:0.0} %" : "не оценивается",
                ramBytes = c.GetProperty("ramBytes").GetInt64(),
                flashBytes = c.GetProperty("flashBytes").GetInt64(),
            };
            JsonElement best = r.GetProperty("bestOverloaded");
            return JsonSerializer.Serialize(new
            {
                result = r.GetProperty("result").GetString(),
                chosen,
                blocks = r.GetProperty("blocks").ValueKind == JsonValueKind.Array
                    ? r.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("title").GetString()).ToArray()
                    : null,
                verification = r.GetProperty("tried").EnumerateArray().Select(t => new
                {
                    structure = t.GetProperty("structure").GetString(), snrIndependentDb = Math.Round(t.GetProperty("snrIndependentDb").GetDouble(), 1),
                    passed = t.GetProperty("passed").GetBoolean(),
                }).ToArray(),
                bestOverloaded = best.ValueKind == JsonValueKind.Object
                    ? new { structure = best.GetProperty("structure").GetString(), load = $"{best.GetProperty("load").GetDouble() * 100:0} %" }
                    : null,
                candidates = r.GetProperty("candidates").GetArrayLength(),
                glossary = Glossary,
            }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return full; // ошибка ТЗ или ответ без итога — как есть
        }
    }
}
