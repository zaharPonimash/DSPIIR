using AI.DSP.Multirate;
using DSPIIR.Core.Signals;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Core.Resampling;

/// <summary>Параметры сценария движущегося источника (п. 3.3, experiments/motion_compensation.py).</summary>
/// <param name="SampleRate">Частота дискретизации, Гц.</param>
/// <param name="PropagationSpeed">Скорость распространения c, м/с.</param>
/// <param name="Range0">R₀, начальная дальность, м.</param>
/// <param name="Velocity">V, м/с.</param>
/// <param name="Acceleration">a, м/с².</param>
/// <param name="Jerk">j, м/с³.</param>
/// <param name="Duration">Длительность, с.</param>
/// <param name="FractionBits">F, число дробных разрядов задержки.</param>
/// <param name="RebindPeriod">B, период пересчета задержки по точной формуле, отсчетов.</param>
/// <param name="Arithmetic">double или q16.</param>
/// <param name="Q16Rules">Правила Q16 (по умолчанию rounded, как в эксперименте).</param>
public sealed record MovingSourceSpec(double SampleRate = 48000, double PropagationSpeed = 343, double Range0 = 3, double Velocity = 1.5,
    double Acceleration = 0.5, double Jerk = -0.2, double Duration = 2, int FractionBits = 32, int RebindPeriod = 256,
    string Arithmetic = "q16", string Q16Rules = "rounded");

/// <summary>Результат компенсации: ОСШ восстановленного сигнала относительно излученного и накопленный сдвиг.</summary>
public sealed record MovingSourceResult(MovingSourceSpec Spec, string Signal, int OutputSamples, double? SnrDb, double DriftSamples,
    Operations OperationsPerOutput);

/// <summary>
/// Сценарий движущегося источника: принятый сигнал r(mT) = s(e(mT)), где e + R(e)/c = t, и его компенсация
/// блоком <see cref="MovingSourceResampler"/>.
/// </summary>
public static class MovingSourceScenario
{
    /// <summary>Моделирует прием и компенсацию.</summary>
    public static MovingSourceResult Run(MovingSourceSpec spec, ToneSignal signal)
    {
        if (!(spec.SampleRate > 0 && spec.PropagationSpeed > 0 && spec.Duration > 0 && spec.Duration <= 10))
        {
            throw new SpecificationException("Нужно: частота дискретизации и скорость распространения больше нуля, длительность от 0 до 10 с.");
        }

        double fs = spec.SampleRate, c = spec.PropagationSpeed;
        double[] r = [spec.Range0, spec.Velocity, spec.Acceleration / 2, spec.Jerk / 6];

        int total = (int)((spec.Duration + 0.1) * fs);
        var received = new double[total];
        for (int i = 0; i < total; i++)
        {
            received[i] = signal.Value(EmissionTime(i / fs, r, c));
        }

        Arithmetic arithmetic = spec.Arithmetic.Trim().ToLowerInvariant() switch
        {
            "double" => Arithmetic.Double,
            "q16" => Arithmetic.Q16,
            _ => throw new SpecificationException($"Арифметика «{spec.Arithmetic}»: допустимо double или q16."),
        };
        var block = new MovingSourceResampler(new Vector(r), c, fs, spec.FractionBits, spec.RebindPeriod, arithmetic: arithmetic,
            options: ResamplerBuilder.Q16Rules(spec.Q16Rules));
        Vector y = block.Process(new Vector(received));

        int n = (int)(spec.Duration * fs) - 8;
        var ideal = new Vector(Enumerable.Range(1, n - 1).Select(k => signal.Value(k / fs)));
        var restored = new Vector(y.Skip(1).Take(n - 1));
        double snr = ResamplingMetrics.SnrFromCorrelation(ResamplingMetrics.MaxNormalizedCrossCorrelation(ideal, restored, 4));
        double drift = block.Position(n) - n - (r[0] * fs / c);
        return new MovingSourceResult(spec, signal.Name, y.Count, ResamplerAnalysis.Finite(Math.Min(snr, 150)), drift,
            Operations.From(block.OperationsPerOutput));
    }

    /// <summary>Время излучения e для момента приема t: e + R(e)/c = t, метод Ньютона (как в эксперименте).</summary>
    private static double EmissionTime(double t, double[] r, double c)
    {
        double e = t - (r[0] / c);
        for (int it = 0; it < 30; it++)
        {
            double range = r[0] + (r[1] * e) + (r[2] * e * e) + (r[3] * e * e * e);
            double speed = r[1] + (2 * r[2] * e) + (3 * r[3] * e * e);
            e -= (e + (range / c) - t) / (1 + (speed / c));
        }

        return e;
    }
}
