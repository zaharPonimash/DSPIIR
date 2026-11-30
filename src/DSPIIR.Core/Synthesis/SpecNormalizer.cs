using System.Globalization;
using System.Text.RegularExpressions;
using DSPIIR.Core.Boards;

namespace DSPIIR.Core.Synthesis;

/// <summary>ТЗ на тракт в том виде, как его извлекла языковая модель (поля могут отсутствовать или быть строками).</summary>
public sealed record RawSynthesisSpec(string? SourceRate, string? TargetRate, string? Band, string? SnrDb, string? Board, string? Language, string? Name);

/// <summary>Итог проверки: нормализованное ТЗ, все ошибки сразу и примечания о приведении.</summary>
public sealed record SpecCheck(bool Ok, IReadOnlyList<string> Errors, IReadOnlyList<string> Notes, int? SourceRate, int? TargetRate, int? Band,
    double? SnrDb, string? Board, string? Language, string? Name);

/// <summary>
/// Детерминированное приведение и проверка ТЗ (перенос agent.normalize_spec и agent.validate_spec Python-версии): названия плат
/// и сред к ключам профилей, частоты меньше 1000 — в килогерцах, отрицательное ОСШ («шум −60 дБ») — к положительному, имя модуля
/// по умолчанию. Модель только извлекает величины из текста; все остальное решают эти правила.
/// </summary>
public static partial class SpecNormalizer
{
    private static readonly Dictionary<string, string[]> BoardAliases = new()
    {
        ["rp2040"] = ["rp2040", "raspberry pi pico", "raspberry_pi_pico", "rpi pico", "pico"],
        ["esp32s3"] = ["esp32s3", "esp32-s3", "esp32 s3"],
        ["esp32"] = ["esp32", "esp-32", "esp 32"],
        ["stm32f4"] = ["stm32f4", "stm32f407", "stm32f411", "stm32f405", "stm32f446"],
        ["atmega328p"] = ["atmega328p", "atmega328", "arduino uno", "arduino nano", "uno"],
    };

    private static readonly Dictionary<string, string[]> LanguageAliases = new()
    {
        ["c_pico_sdk"] = ["c_pico_sdk", "pico sdk", "pico-sdk", "pico_sdk", "c/c++ sdk", "c sdk"],
        ["c_esp_idf"] = ["c_esp_idf", "esp-idf", "esp idf", "esp_idf", "idf"],
        ["micropython"] = ["micropython", "micro python", "micro-python"],
        ["c_arduino"] = ["c_arduino", "arduino ide", "arduino"],
        ["c_generic"] = ["c_generic", "голый c", "голый си", "bare metal", "c", "си"],
    };

    public static string Alias(string value, Dictionary<string, string[]> table)
    {
        string v = value.Trim().ToLowerInvariant().Replace('ё', 'е');
        foreach ((string key, string[] names) in table)
        {
            if (v == key || names.Contains(v))
            {
                return key;
            }
        }

        foreach ((string key, string[] names) in table)
        {
            if (names.Any(n => n.Length > 3 && v.Contains(n, StringComparison.Ordinal)))
            {
                return key;
            }
        }

        return value;
    }

    public static string BoardAlias(string value) => Alias(value, BoardAliases);

    public static string LanguageAlias(string value) => Alias(value, LanguageAliases);

    /// <summary>
    /// Число из строки модели, в том числе с единицами: «48 кГц» — 48000, «44,1 kHz» — 44100, «2 МГц» — 2000000, «60 дБ» — 60,
    /// «-60 dB» — −60. Без единиц — как есть (килогерцы тогда распознаются по величине, см. ниже).
    /// </summary>
    private static double? Number(string? s)
    {
        if (s == null)
        {
            return null;
        }

        // Минус из Юникода (U+2212) и короткое тире — как обычный минус; пробелы, в том числе неразрывные, убираются
        string t = s.Trim().ToLowerInvariant().Replace('ё', 'е').Replace(',', '.').Replace('\u2212', '-').Replace('\u2013', '-')
            .Replace(" ", string.Empty).Replace("\u00a0", string.Empty);
        double scale = 1;
        foreach ((string unit, double k) in new[] { ("мгц", 1e6), ("mhz", 1e6), ("кгц", 1e3), ("khz", 1e3) })
        {
            if (t.Contains(unit, StringComparison.Ordinal))
            {
                scale = k;
                break;
            }
        }

        // Первое число в строке: «шум−60дб» — −60, «44.1кгц» — 44,1 (кГц)
        Match m = NumberRegex().Match(t);
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v * scale : null;
    }

    [GeneratedRegex(@"[-+]?\d+(\.\d+)?")]
    private static partial Regex NumberRegex();

    public static SpecCheck Check(RawSynthesisSpec raw)
    {
        var notes = new List<string>();
        var errors = new List<string>();
        string? board = raw.Board, lang = raw.Language;
        if (board != null)
        {
            string b = BoardAlias(board);
            if (b != board)
            {
                notes.Add($"вычислитель «{board}» принят как {b}");
            }

            board = b;
        }

        if (lang != null)
        {
            string l = LanguageAlias(lang);
            if (l != lang)
            {
                notes.Add($"среда «{lang}» принята как {l}");
            }

            lang = l;
        }

        double? fs = Number(raw.SourceRate), ft = Number(raw.TargetRate), band = Number(raw.Band), snr = Number(raw.SnrDb);
        if (fs is > 0 and < 1000 && ft is > 0 and < 1000)
        {
            fs *= 1000;
            ft *= 1000;
            band *= 1000;
            notes.Add("частоты меньше 1000 приняты как заданные в килогерцах");
        }

        if (band is > 0 and <= 50 && fs is >= 8000 && ft is >= 8000)
        {
            band *= 1000;
            notes.Add($"полоса {band / 1000} при частотах дискретизации в герцах принята как заданная в килогерцах: {band} Гц");
        }

        int? Fs = fs is double a ? (int)Math.Round(a) : null, Ft = ft is double b2 ? (int)Math.Round(b2) : null, B = band is double c ? (int)Math.Round(c) : null;
        if (snr is < 0)
        {
            notes.Add($"ОСШ {snr} дБ принято как {-snr} дБ (ОСШ задается положительным числом)");
            snr = -snr;
        }

        string? name = raw.Name;
        if (string.IsNullOrWhiteSpace(name) && Fs != null && Ft != null)
        {
            name = $"src_{Fs / 100}_{Ft / 100}";
            notes.Add($"имя модуля не задано, принято {name}");
        }

        foreach ((string field, object? v) in new (string, object?)[] { ("sourceRate", Fs), ("targetRate", Ft), ("band", B), ("snrDb", snr), ("board", board), ("language", lang) })
        {
            if (v == null)
            {
                errors.Add($"нет поля {field}: уточните его у пользователя");
            }
        }

        if (name != null && (name.Length == 0 || !char.IsAsciiLetter(name[0]) || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')))
        {
            errors.Add("имя модуля должно начинаться с латинской буквы и содержать только латиницу, цифры и подчеркивание");
        }

        if (Fs is int f1 && Ft is int f2)
        {
            if (!(f1 is >= 1000 and <= 10_000_000 && f2 is >= 1000 and <= 10_000_000))
            {
                errors.Add("частоты дискретизации должны быть от 1 кГц до 10 МГц");
            }

            if (f1 == f2)
            {
                errors.Add("частоты совпадают: передискретизация не требуется");
            }

            if (B is int bb && !(bb > 0 && bb < Math.Min(f1, f2) / 2.0))
            {
                errors.Add($"полоса {bb} Гц должна быть больше нуля и меньше половины меньшей частоты ({Math.Min(f1, f2) / 2.0:0} Гц)");
            }
        }

        if (snr is double s && !(s is >= 20 and <= 90))
        {
            errors.Add($"требуемое ОСШ {s:0.##} дБ вне допустимого диапазона 20–90 дБ (формат Q16 ограничивает качество)");
        }

        if (board != null)
        {
            BoardProfile? p = BoardCatalog.All().FirstOrDefault(x => x.Id == board);
            if (p == null)
            {
                errors.Add($"неизвестный вычислитель {board}; поддерживаются: {string.Join(", ", BoardCatalog.All().Select(x => x.Id))}");
            }
            else if (lang != null && lang != "c_generic" && !p.Languages.Contains(lang))
            {
                errors.Add($"среда {lang} не поддерживается для {board}: допустимы {string.Join(", ", p.Languages.Append("c_generic"))}");
            }
        }

        return new SpecCheck(errors.Count == 0, errors, notes, Fs, Ft, B, snr, board, lang, name);
    }
}
