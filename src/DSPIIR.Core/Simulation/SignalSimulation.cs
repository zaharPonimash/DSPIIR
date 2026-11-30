using AI.DSP.Analyse;
using AI.DSP.DSPCore;
using AI.DSP.Multirate;
using DSPIIR.Core.Analysis;
using DSPIIR.Core.Resampling;
using DSPIIR.Core.Signals;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Simulation;

/// <summary>Описание входного сигнала моделирования.</summary>
/// <param name="Signal">band (пять тонов в полосе B системы передискретизации), wide (Ш), narrow (У), noise (только шум) или null при заданных Tones / WavPath.</param>
/// <param name="Tones">Свои тоны, Гц.</param>
/// <param name="Phases">Фазы своих тонов, рад.</param>
/// <param name="Amplitude">Амплитуда каждого тона.</param>
/// <param name="NoiseRms">СКО добавляемого белого нормального шума.</param>
/// <param name="Seed">Зерно шума.</param>
/// <param name="WavPath">Путь к WAV-файлу (первый канал); частота файла должна совпадать с частотой входа системы.</param>
/// <param name="Duration">Длительность, с.</param>
public sealed record SignalSpec(string? Signal = "wide", double[]? Tones = null, double[]? Phases = null, double? Amplitude = null,
    double NoiseRms = 0, int Seed = 1, string? WavPath = null, double Duration = 1);

/// <summary>Спектр: частоты и уровень в дБ относительно максимума спектра входа.</summary>
public sealed record Spectrum(double SampleRate, double[] Frequencies, double[] LevelDb, double[][] Peaks);

/// <summary>Результат моделирования.</summary>
public sealed record SimulationResult(string System, string Signal, double InputRate, double OutputRate, int InputSamples, int OutputSamples,
    double? QuantizationSnrDb, double QuantizationNoiseVariance, double MaxAbsOutput, double[] OutputHead, double[] OutputHeadQ16,
    Spectrum InputSpectrum, Spectrum OutputSpectrum, Spectrum OutputSpectrumQ16, string? WrittenWav, double ElapsedMilliseconds);

/// <summary>
/// Прогон сигнала через фильтр или систему передискретизации в double и Q16, спектры по Уэлчу (AI.DSP.Analyse).
/// </summary>
public static class SignalSimulation
{
    private const int SpectrumPoints = 1024;

    public static SimulationResult Run(SignalSpec signal, FilterInput? filter, ResamplerSpec? resampler, string? q16Rules, string? outputWav)
    {
        if ((filter == null) == (resampler == null))
        {
            throw new SpecificationException("Задайте ровно одну систему: фильтр (sos или параметры БИХ) либо систему передискретизации (scheme).");
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        double inRate = filter?.SampleRate ?? resampler!.SourceRate;
        (double[] x, string name) = Input(signal, inRate, resampler?.Band);

        IMultirateBlock d, q;
        string system;
        if (filter != null)
        {
            ResolvedFilter f = FilterSource.Resolve(filter);
            Q16Options opt = ResamplerBuilder.Q16Rules(q16Rules ?? "recommended");
            d = f.Sections.CreateFilter();
            q = f.Sections.CreateFilter(Arithmetic.Q16, opt);
            system = "БИХ-фильтр: " + f.Origin;
        }
        else
        {
            d = ResamplerBuilder.Build(resampler!, Arithmetic.Double);
            q = ResamplerBuilder.Build(resampler!, Arithmetic.Q16, ResamplerBuilder.Q16Rules(q16Rules ?? "author"));
            system = "передискретизация: " + ResamplerBuilder.NormalizeScheme(resampler!.Scheme);
        }

        var xv = new Vector(x);
        Vector yd = d.ProcessBlock(xv);
        Vector yq = q.ProcessBlock(xv);
        double outRate = inRate * d.RateFactor;

        string? written = null;
        if (!string.IsNullOrWhiteSpace(outputWav))
        {
            written = Path.GetFullPath(outputWav);
            SignalFactory.WriteWav(written, yq, (int)Math.Round(outRate));
        }

        Spectrum sx = Of(xv, inRate, null);
        double reference = sx.LevelDb.Length == 0 ? 0 : MaxDb(xv);
        watch.Stop();
        return new SimulationResult(system, name, inRate, outRate, x.Length, yd.Count,
            ResamplerAnalysis.Finite(ResamplingMetrics.QuantizationSnr(yq, yd)), ResamplingMetrics.QuantizationNoiseVariance(yq, yd),
            yq.Count == 0 ? 0 : yq.Max(Math.Abs), [.. yd.Take(64)], [.. yq.Take(64)],
            sx, Of(yd, outRate, reference), Of(yq, outRate, reference), written, watch.Elapsed.TotalMilliseconds);
    }

    private static (double[] X, string Name) Input(SignalSpec s, double rate, double? band)
    {

        if (!string.IsNullOrWhiteSpace(s.WavPath))
        {
            (double[] w, int wr) = SignalFactory.ReadWav(s.WavPath, s.Duration);
            if (wr != (int)Math.Round(rate))
            {
                throw new SpecificationException($"Частота файла {wr} Гц не совпадает с частотой входа системы {rate} Гц.");
            }

            return (w, "WAV " + Path.GetFileName(s.WavPath));
        }

        ToneSignal tones = (s.Signal ?? string.Empty).Trim().ToLowerInvariant() is "noise" or "шум" && s.Tones is not { Length: > 0 }
            ? new ToneSignal("шум", [], [], 0)
            : TestSignals.Resolve(s.Signal, s.Tones, s.Phases, s.Amplitude, band ?? 0);
        if (tones.Tones.Length == 0 && !(s.NoiseRms > 0))
        {
            throw new SpecificationException("Для сигнала noise задайте СКО шума noiseRms больше нуля.");
        }

        foreach (double t in tones.Tones)
        {
            if (!(t >= 0 && t < rate / 2))
            {
                throw new SpecificationException($"Тон {t} Гц вне диапазона 0…{rate / 2} Гц (половина частоты дискретизации входа).");
            }
        }

        string name = tones.Name + (s.NoiseRms > 0 ? $" + шум СКО {s.NoiseRms}" : string.Empty);
        return (SignalFactory.Generate(tones, rate, s.Duration, s.NoiseRms, s.Seed), name);
    }

    /// <summary>Окно Уэлча: степень двойки до 8192, не длиннее сигнала; окно Ханна, перекрытие 50 %.</summary>
    private static int Window(int n)
    {
        int w = 8192;
        while (w > 16 && w > n)
        {
            w /= 2;
        }

        return w;
    }

    /// <summary>Наибольший уровень спектра, дБ (опора для спектров выхода).</summary>
    public static double MaxDb(Vector x)
    {
        int w = Window(x.Count);
        Vector psd = Welch.WelchRun(x, w, 0.5, WindowForFFT.HannWindow(w));
        return 10 * Math.Log10(psd.Take(w / 2 + 1).Max() + 1e-300);
    }

    /// <summary>Спектр по Уэлчу; referenceDb — опорный уровень (null — максимум этого спектра).</summary>
    public static Spectrum Of(Vector x, double rate, double? referenceDb)
    {
        if (x.Count < 16)
        {
            return new Spectrum(rate, [], [], []);
        }

        int w = Window(x.Count);
        Vector psd = Welch.WelchRun(x, w, 0.5, WindowForFFT.HannWindow(w));
        int half = (w / 2) + 1;
        double[] db = [.. psd.Take(half).Select(v => 10 * Math.Log10(v + 1e-300))];
        double reference = referenceDb ?? db.Max();
        double[] f = [.. Enumerable.Range(0, half).Select(i => i * rate / w)];
        double[] level = [.. db.Select(v => Math.Max(v - reference, -300))];

        // Пики: локальные максимумы не ниже −80 дБ, восемь наибольших.
        double[][] peaks = [.. Enumerable.Range(1, half - 2)
            .Where(i => level[i] > level[i - 1] && level[i] >= level[i + 1] && level[i] > -80)
            .OrderByDescending(i => level[i]).Take(8).OrderBy(i => i)
            .Select(i => new[] { f[i], level[i] })];

        // Для передачи по протоколу — не более 1024 точек: в каждой группе берется максимум.
        int group = (int)Math.Ceiling(half / (double)SpectrumPoints);
        if (group > 1)
        {
            int m = (int)Math.Ceiling(half / (double)group);
            f = [.. Enumerable.Range(0, m).Select(k => f[Math.Min(half - 1, k * group)])];
            level = [.. Enumerable.Range(0, m).Select(k => level.Skip(k * group).Take(group).Max())];
        }

        return new Spectrum(rate, f, level, peaks);
    }
}
