namespace DSPIIR.Core.Signals;

/// <summary>
/// Полигармонический тестовый сигнал: набор тонов с фазами и общей амплитудой.
/// </summary>
/// <param name="Name">Имя сигнала.</param>
/// <param name="Tones">Частоты тонов, Гц.</param>
/// <param name="Phases">Начальные фазы тонов, рад.</param>
/// <param name="Amplitude">Амплитуда каждого тона.</param>
public sealed record ToneSignal(string Name, double[] Tones, double[] Phases, double Amplitude)
{
    /// <summary>
    /// Отсчеты сигнала на заданной частоте дискретизации: s[i] = Σ A·cos(2π f_k i/F + φ_k).
    /// Порядок операций тот же, что у test_signal в experiments/resampling_compare.py.
    /// </summary>
    public double[] Sample(double sampleRate, double duration)
    {
        int n = (int)(sampleRate * duration);
        var s = new double[n];
        for (int i = 0; i < n; i++)
        {
            s[i] = Value(i / sampleRate);
        }

        return s;
    }

    /// <summary>Значение сигнала в момент t, с.</summary>
    public double Value(double t)
    {
        double sum = 0;
        for (int k = 0; k < Tones.Length; k++)
        {
            sum += Amplitude * Math.Cos((2 * Math.PI * Tones[k] * t) + Phases[k]);
        }

        return sum;
    }
}

/// <summary>
/// Сигналы диссертации и разбор описания сигнала из параметров инструмента.
/// </summary>
public static class TestSignals
{
    /// <summary>
    /// Фазы тонов в экспериментах главы 3: numpy.random.default_rng(42).uniform(0, 2π, 5)
    /// (experiments/resampling_compare.py, выгружены tools/export_golden.py).
    /// </summary>
    private static readonly double[] ExperimentPhases =
        [4.862909272689599, 2.757554564287996, 5.3947298351621535, 4.381692553882582, 0.5917337285168199];

    /// <summary>Сигнал Ш: широкополосный, пять тонов до 19,5 кГц (таблицы 3.2–3.4).</summary>
    public static ToneSignal Wide { get; } = new("Ш", [1000, 5000, 11000, 17000, 19500], ExperimentPhases, 0.18);

    /// <summary>Сигнал У: узкополосный, пять тонов до 3,9 кГц.</summary>
    public static ToneSignal Narrow { get; } = new("У", [300, 700, 1500, 2600, 3900], ExperimentPhases, 0.18);

    /// <summary>
    /// Сигнал для тракта с полосой band: «band»/«полоса» — пять тонов в полосе B (тоны выбора методологии, п. 2.5), остальное — как обычно.
    /// Тоны вне полосы тракт подавляет не полностью, и они дают на выходе зеркальные составляющие; о тракте судят по тонам в полосе.
    /// </summary>
    public static ToneSignal Resolve(string? name, double[]? tones, double[]? phases, double? amplitude, double band)
    {
        if (tones is { Length: > 0 } || (name ?? string.Empty).Trim().ToLowerInvariant() is not ("band" or "полоса"))
        {
            return Resolve(name, tones, phases, amplitude);
        }

        if (!(band > 0))
        {
            throw new SpecificationException("Сигнал band (тоны в полосе B) требует полосу band больше нуля.");
        }

        return new ToneSignal("в полосе B", Synthesis.Synthesizer.SelectionTones((int)Math.Round(band)), ExperimentPhases, amplitude ?? 0.18);
    }

    /// <summary>
    /// Сигнал по описанию: «wide»/«Ш», «narrow»/«У» или свои тоны (фазы по умолчанию нулевые).
    /// </summary>
    public static ToneSignal Resolve(string? name, double[]? tones, double[]? phases, double? amplitude)
    {
        if (tones is { Length: > 0 })
        {
            if (phases != null && phases.Length != tones.Length)
            {
                throw new SpecificationException($"Задано {tones.Length} тонов и {phases.Length} фаз: числа должны совпадать.");
            }

            return new ToneSignal("свой", tones, phases ?? new double[tones.Length], amplitude ?? 0.18);
        }

        ToneSignal s = (name ?? "wide").Trim().ToLowerInvariant() switch
        {
            "wide" or "ш" or "широкополосный" => Wide,
            "narrow" or "у" or "узкополосный" => Narrow,
            _ => throw new SpecificationException($"Неизвестный сигнал «{name}». Допустимо: wide (Ш), narrow (У) или свои тоны в tones."),
        };
        return amplitude is double a ? s with { Amplitude = a } : s;
    }
}
