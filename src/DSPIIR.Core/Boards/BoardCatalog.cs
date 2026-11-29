using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSPIIR.Core.Boards;

/// <summary>
/// Профиль вычислителя (платы): файл boards/&lt;id&gt;.json. Новая плата добавляется файлом, без изменения кода.
/// </summary>
public sealed class BoardProfile
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("core")] public string? Core { get; init; }
    [JsonPropertyName("clock_hz")] public double ClockHz { get; init; }
    [JsonPropertyName("cores")] public int Cores { get; init; } = 1;
    [JsonPropertyName("word_bits")] public int WordBits { get; init; } = 32;
    [JsonPropertyName("fpu")] public string? Fpu { get; init; }
    [JsonPropertyName("dsp_instructions")] public bool DspInstructions { get; init; }
    [JsonPropertyName("mac")] public bool Mac { get; init; }
    [JsonPropertyName("mul32_cycles")] public double? Mul32Cycles { get; init; }
    [JsonPropertyName("mul64_instruction")] public bool? Mul64Instruction { get; init; }
    [JsonPropertyName("hw_divider_cycles")] public JsonElement? HwDividerCycles { get; init; }
    [JsonPropertyName("ram_bytes")] public long RamBytes { get; init; }
    [JsonPropertyName("flash_bytes")] public long FlashBytes { get; init; }
    [JsonPropertyName("languages")] public string[] Languages { get; init; } = [];
    [JsonPropertyName("toolchains")] public string[] Toolchains { get; init; } = [];
    [JsonPropertyName("arduino_fqbn")] public string? ArduinoFqbn { get; init; }
    [JsonPropertyName("flash_tool")] public string? FlashTool { get; init; }
    [JsonPropertyName("usb_vid_pid")] public string[] UsbVidPid { get; init; } = [];

    /// <summary>Веса модели стоимости (2.25): такты на операцию add, shift, div, mul_q16; null — не откалиброваны.</summary>
    [JsonPropertyName("w_est")] public Dictionary<string, double>? Weights { get; init; }
    [JsonPropertyName("w_doc")] public Dictionary<string, double>? WeightsDocumented { get; init; }
    [JsonPropertyName("w_note")] public string? WeightsNote { get; init; }
}

/// <summary>Каталог профилей из папки boards.</summary>
public static class BoardCatalog
{
    /// <summary>Папка профилей: переменная DSPIIR_BOARDS или boards рядом со сборкой.</summary>
    public static string Directory => Environment.GetEnvironmentVariable("DSPIIR_BOARDS") is { Length: > 0 } d
        ? d
        : Path.Combine(AppContext.BaseDirectory, "boards");

    public static IReadOnlyList<BoardProfile> All()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            throw new InvalidOperationException($"Папка профилей плат не найдена: {Directory}.");
        }

        return [.. System.IO.Directory.GetFiles(Directory, "*.json").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => JsonSerializer.Deserialize<BoardProfile>(File.ReadAllText(f))!)];
    }

    /// <summary>Профиль по ключу или названию так, как его назвал пользователь.</summary>
    public static BoardProfile Get(string board)
    {
        string key = (board ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty).Replace("-", string.Empty);
        key = key switch
        {
            "pico" or "raspberrypipico" or "rpipico" or "rp2040pico" => "rp2040",
            "esp32s3" or "esp32s3devkit" => "esp32s3",
            "arduinouno" or "uno" or "atmega" or "atmega328" => "atmega328p",
            "stm32" or "stm32f407" or "stm32f411" => "stm32f4",
            _ => key,
        };
        IReadOnlyList<BoardProfile> all = All();
        return all.FirstOrDefault(b => b.Id == key)
            ?? throw new SpecificationException($"Неизвестная плата «{board}». Есть профили: {string.Join(", ", all.Select(b => b.Id))}. " +
                "Новая плата добавляется файлом boards/<id>.json.");
    }
}
