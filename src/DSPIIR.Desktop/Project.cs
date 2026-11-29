using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSPIIR.Desktop;

/// <summary>
/// ТЗ текущего фильтра проекта: что выбрано в меню и введено в окне ТЗ. Расчет по нему делает сервер.
/// </summary>
public sealed class FilterSpec
{
    /// <summary>Тип: butterworth, chebyshev1, chebyshev2, elliptic, bessel или biquad.</summary>
    public string Family { get; set; } = "elliptic";

    /// <summary>Вид полосы: lowpass, highpass, bandpass, bandstop.</summary>
    public string BandType { get; set; } = "lowpass";

    public double[] PassEdges { get; set; } = [];
    public double[] StopEdges { get; set; } = [];
    public double RippleDb { get; set; } = 1;
    public double AttenuationDb { get; set; } = 40;

    /// <summary>Добротность биквада.</summary>
    public double Q { get; set; } = 0.7071067811865476;

    /// <summary>Число коэффициентов КИХ; 0 — по ТЗ.</summary>
    public int Taps { get; set; }

    [JsonIgnore]
    public bool IsBiquad => Family == "biquad";

    /// <summary>КИХ: Family = "fir:&lt;метод&gt;" (kaiser, equiripple, hamming, hann, blackman, rectangular).</summary>
    [JsonIgnore]
    public bool IsFir => Family.StartsWith("fir:", StringComparison.Ordinal);

    [JsonIgnore]
    public string Method => IsFir ? Family[4..] : Family;
}

/// <summary>
/// Проект DSPIIR: имя, описание, частота дискретизации. Файл совместим с DSPIIR 1.0 (поля Fd, Name, Description);
/// версия 2.0 дописывает ТЗ текущего фильтра.
/// </summary>
public sealed class Project
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public int Fd { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>ТЗ текущего фильтра (нет в файлах версии 1.0).</summary>
    public FilterSpec? Filter { get; set; }

    [JsonIgnore]
    public string? Path { get; private set; }

    public static Project Open(string path)
    {
        Project p = JsonSerializer.Deserialize<Project>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("Файл проекта пуст.");
        if (p.Fd <= 2)
        {
            throw new InvalidDataException($"В проекте неверная частота дискретизации: {p.Fd} Гц.");
        }

        p.Path = path;
        return p;
    }

    public void Save(string? path = null)
    {
        Path = path ?? Path ?? throw new InvalidOperationException("Не задан файл проекта.");
        File.WriteAllText(Path, JsonSerializer.Serialize(this, Options));
    }
}
