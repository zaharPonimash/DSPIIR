using AI.BackEnds.DSP.NWaves.Audio;
using AI.BackEnds.DSP.NWaves.Signals;
using AI.Statistics;

namespace DSPIIR.Core.Signals;

/// <summary>
/// Тестовые сигналы: тоны, нормальный шум (AI.Statistics), WAV (NWaves в AI.DSP).
/// </summary>
public static class SignalFactory
{
    /// <summary>Тоны плюс белый нормальный шум с заданным СКО (seed фиксирует реализацию).</summary>
    public static double[] Generate(ToneSignal tones, double sampleRate, double duration, double noiseRms, int seed)
    {
        if (!(duration > 0 && duration <= 10))
        {
            throw new SpecificationException($"Длительность сигнала {duration} с: нужно больше 0 и не более 10 с.");
        }

        if (noiseRms < 0)
        {
            throw new SpecificationException($"СКО шума {noiseRms}: нужно не меньше нуля.");
        }

        double[] x = tones.Tones.Length == 0 ? new double[(int)(sampleRate * duration)] : tones.Sample(sampleRate, duration);
        if (noiseRms > 0)
        {
            var noise = Statistic.RandNorm(x.Length, new Random(seed));
            for (int i = 0; i < x.Length; i++)
            {
                x[i] += noiseRms * noise[i];
            }
        }

        return x;
    }

    /// <summary>Первый канал WAV-файла, отсчеты в [−1; 1], и его частота дискретизации.</summary>
    public static (double[] Samples, int SampleRate) ReadWav(string path, double? maxDuration)
    {
        if (!File.Exists(path))
        {
            throw new SpecificationException($"Файл WAV не найден: {path}.");
        }

        WaveFile wav;
        try
        {
            using FileStream stream = File.OpenRead(path);
            wav = new WaveFile(stream);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or ArgumentException or EndOfStreamException)
        {
            throw new SpecificationException($"Файл {Path.GetFileName(path)} не читается как WAV (PCM 8, 16, 24, 32 бит): {ex.Message}");
        }

        DiscreteSignal s = wav.Signals[0];
        int n = maxDuration is double d ? Math.Min(s.Samples.Length, (int)(d * s.SamplingRate)) : s.Samples.Length;
        return ([.. s.Samples.Take(n).Select(v => (double)v)], s.SamplingRate);
    }

    /// <summary>Запись одноканального WAV 16 бит; отсчеты ограничиваются диапазоном [−1; 1].</summary>
    public static void WriteWav(string path, IEnumerable<double> samples, int sampleRate)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir != null)
        {
            Directory.CreateDirectory(dir);
        }

        var signal = new DiscreteSignal(sampleRate, samples.Select(v => (float)Math.Clamp(v, -1.0, 1.0)));
        using FileStream stream = File.Create(path);
        new WaveFile(signal, 16).SaveTo(stream);
    }
}
