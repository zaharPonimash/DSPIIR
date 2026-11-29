using AI.BackEnds.DSP.NWaves.Filters.Base;
using AI.BackEnds.DSP.NWaves.Filters.Fda;
using AI.BackEnds.DSP.NWaves.Signals;
using AI.BackEnds.DSP.NWaves.Utils;
using AI.BackEnds.DSP.NWaves.Windows;
using AI.DSP.Multirate;
using DSPIIR.Core.Iir;
using DSPIIR.Core.Resampling;

namespace DSPIIR.Core.Fir;

/// <summary>Длина КИХ-фильтра по ТЗ для одного метода.</summary>
/// <param name="Method">kaiser, equiripple или окно (hamming, hann, blackman, rectangular).</param>
/// <param name="EstimatedTaps">Оценка по формуле (Кайзер; Херрманн для равноволнового; ширина главного лепестка для окон).</param>
/// <param name="Taps">Длина, при которой ТЗ выполнено (null — не достигнуто: у окон затухание ограничено самим окном).</param>
public sealed record FirOrderRow(string Method, int EstimatedTaps, int? Taps, double? AttenuationDb, double? RippleDb, string? Note);

/// <summary>Рассчитанный КИХ-фильтр и его характеристики (по БПФ импульсной характеристики, без поиска корней).</summary>
/// <param name="Taps">Число коэффициентов N; порядок N − 1.</param>
/// <param name="EstimatedTaps">Длина по формуле до проверки ТЗ.</param>
/// <param name="H">Коэффициенты (числитель b; знаменатель a = [1]).</param>
/// <param name="DelaySamples">Групповая задержка линейно-фазового фильтра, (N − 1) / 2 отсчетов.</param>
/// <param name="Zeros">Нули [Re, Im] (для N ≤ 257; иначе пусто — поиск корней длинного полинома неточен).</param>
public sealed record FirResult(string Method, string? Window, string BandType, double SampleRate, int Taps, int EstimatedTaps, double? Beta,
    double[] Cutoff, double[] H, double[] B, double[] A, double DelaySamples, IirSpecCheck Check, string? Note,
    double[] Frequencies, double[] MagnitudeDb, double[] Magnitude, double[] PhaseUnwrappedDeg, double[][] Zeros,
    Operations OperationsPerSample);

/// <summary>
/// КИХ-фильтры по ТЗ. Расчет — AIF: окно Кайзера и длина по Кайзеру (<see cref="KaiserFir"/>), идеальные ядра метода окон
/// (<see cref="DesignFilter"/>.FirWin*), равноволновый синтез Паркса — Макклеллана (<see cref="Remez"/>) и оценка его длины
/// по Херрманну; характеристика — БПФ импульсной характеристики (<see cref="TransferFunction"/>). Здесь — разбор ТЗ,
/// масштаб как у scipy.signal.firwin, проверка ТЗ и наращивание длины, пока ТЗ не выполнено.
/// </summary>
public static class FirService
{
    public const string MethodNames = "kaiser, equiripple, hamming, hann, blackman, rectangular";
    private const int GridSize = 16384;
    private const int MaxTaps = 4001;

    /// <summary>Ширина главного лепестка окна в долях частоты дискретизации на коэффициент (Oppenheim, Schafer, табл. 7.2).</summary>
    private static readonly Dictionary<string, (WindowTypes Type, double Width, double SidelobeDb)> Windows = new()
    {
        ["rectangular"] = (WindowTypes.Rectangular, 0.9, 21),
        ["hann"] = (WindowTypes.Hann, 3.1, 44),
        ["hamming"] = (WindowTypes.Hamming, 3.3, 53),
        ["blackman"] = (WindowTypes.Blackman, 5.5, 74),
    };

    /// <summary>КИХ по ТЗ. taps &gt; 0 — длина задана (без подбора); иначе длина по формуле и наращивание до выполнения ТЗ.</summary>
    public static FirResult Design(IirSpec spec, string method, int taps = 0, int points = 1024)
    {
        AI.DSP.IIR.IirSpecification s = IirService.ToSpecification(spec);
        string m = ParseMethod(method);
        Band b = Band.From(spec);
        (double dp, double ds) = Deltas(spec.RippleDb, spec.AttenuationDb);
        int estimated = Estimate(m, b, dp, ds);
        bool fixedLength = taps > 0;
        int n = fixedLength ? taps : estimated;
        if (b.NeedsOddLength && n % 2 == 0)
        {
            n++;
        }

        double? beta = m == "kaiser" ? KaiserFir.Beta(-20 * Math.Log10(Math.Min(dp, ds))) : null;
        double[] h = Kernel(m, b, n, beta, dp, ds);
        IirSpecCheck check = Check(h, b, spec);
        string? note = null;
        while (!fixedLength && !check.Satisfied && n < MaxTaps && m is "kaiser" or "equiripple")
        {
            n += 2;
            h = Kernel(m, b, n, beta, dp, ds);
            check = Check(h, b, spec);
        }

        if (!fixedLength && n != estimated)
        {
            note = check.Satisfied
                ? $"по формуле {estimated} коэффициентов, ТЗ выполнено при {n}"
                : $"ТЗ не выполнено и при {n} коэффициентах";
        }

        if (!fixedLength && !check.Satisfied && Windows.ContainsKey(m))
        {
            note = $"окно {m} дает затухание около {Windows[m].SidelobeDb} дБ при любой длине; для {spec.AttenuationDb} дБ выберите kaiser или equiripple";
        }

        (double[] f, double[] db, double[] lin, double[] ph) = Response(h, spec.SampleRate, points);
        double[][] zeros = n <= 257 ? Zeros(h) : [];
        if (zeros.Length == 0)
        {
            note = (note == null ? string.Empty : note + "; ") + (n <= 257
                ? "нули не найдены: итерационный поиск корней AIF не сошелся для полинома этой степени"
                : "нули не ищутся при N > 257");
        }
        return new FirResult(m, Windows.ContainsKey(m) ? m : null, spec.BandType.Trim().ToLowerInvariant(), spec.SampleRate, n, estimated, beta,
            [.. b.Cutoff.Select(c => c * spec.SampleRate)], h, h, [1.0], (n - 1) / 2.0, check, note, f, db, lin, ph,
            zeros, new Operations(n, n - 1, 0, 0, 2 * n - 1));
    }

    /// <summary>Длины для всех методов по одному ТЗ (как iir_order для БИХ).</summary>
    public static IReadOnlyList<FirOrderRow> Orders(IirSpec spec)
    {
        var rows = new List<FirOrderRow>();
        foreach (string m in new[] { "kaiser", "equiripple", "hamming", "hann", "blackman", "rectangular" })
        {
            FirResult r = Design(spec, m, 0, 64);
            rows.Add(new FirOrderRow(m, r.EstimatedTaps, r.Check.Satisfied ? r.Taps : null, r.Check.StopbandAttenuationDb, r.Check.PassbandRippleDb, r.Note));
        }

        return rows;
    }

    public static string ParseMethod(string? method) => (method ?? "kaiser").Trim().ToLowerInvariant() switch
    {
        "kaiser" or "кайзер" or "кайзера" => "kaiser",
        "equiripple" or "remez" or "parks-mcclellan" or "pm" or "равноволновый" or "ремез" => "equiripple",
        "hamming" or "хэмминг" or "хемминг" => "hamming",
        "hann" or "hanning" or "ханн" => "hann",
        "blackman" or "блэкман" => "blackman",
        "rectangular" or "rect" or "boxcar" or "прямоугольное" => "rectangular",
        _ => throw new SpecificationException($"Неизвестный метод КИХ «{method}». Допустимо: {MethodNames}."),
    };

    /// <summary>δp и δs по неравномерности и затуханию в дБ.</summary>
    public static (double Dp, double Ds) Deltas(double rippleDb, double attenuationDb)
    {
        double g = Math.Pow(10, rippleDb / 20);
        return ((g - 1) / (g + 1), Math.Pow(10, -attenuationDb / 20));
    }

    private static int Estimate(string m, Band b, double dp, double ds)
    {
        if (m == "kaiser")
        {
            return KaiserFir.Length(-20 * Math.Log10(Math.Min(dp, ds)), b.Transition);
        }

        if (m == "equiripple")
        {
            int n = Remez.EstimateOrder(b.RemezFreqs, b.Desired.Select(d => d > 0 ? dp : ds).ToArray());
            return Math.Max(n, 5);
        }

        int w = (int)Math.Ceiling(Windows[m].Width / b.Transition);
        return w + (1 - (w % 2));
    }

    /// <summary>Коэффициенты: идеальное ядро FirWin* AIF, окно, масштаб как у scipy.signal.firwin(scale=True); равноволновый — Remez AIF.</summary>
    private static double[] Kernel(string m, Band b, int n, double? beta, double dp, double ds)
    {
        if (m == "equiripple")
        {
            double[] w = b.Desired.Select(d => d > 0 ? 1.0 : dp / ds).ToArray();
            return new Remez(n, b.RemezFreqs, b.Desired, w).Design();
        }

        WindowTypes ideal = WindowTypes.Rectangular;
        double[] h = b.Type switch
        {
            "lowpass" => DesignFilter.FirWinLp(n, b.Cutoff[0], ideal),
            "highpass" => DesignFilter.FirWinHp(n, b.Cutoff[0], ideal),
            "bandpass" => DesignFilter.FirWinBp(n, b.Cutoff[0], b.Cutoff[1], ideal),
            _ => DesignFilter.FirWinBs(n, b.Cutoff[0], b.Cutoff[1], ideal),
        };
        double[] window = WindowSamples(m, n, beta);
        for (int i = 0; i < n; i++)
        {
            h[i] *= window[i];
        }

        // Единичное усиление в центре первой полосы пропускания (scipy.signal.firwin, scale=True)
        double f = b.Type switch { "lowpass" or "bandstop" => 0, "highpass" => 0.5, _ => (b.Cutoff[0] + b.Cutoff[1]) / 2 };
        double c = (n - 1) / 2.0, gain = 0;
        for (int i = 0; i < n; i++)
        {
            gain += h[i] * Math.Cos(2 * Math.PI * f * (i - c));
        }

        return [.. h.Select(v => v / gain)];
    }

    /// <summary>
    /// Окно длины n. Кайзер — <see cref="KaiserFir.Window"/>; Ханн, Блэкман, прямоугольное — <see cref="AI.DSP.DSPCore.WindowForFFT"/>
    /// (double, коэффициенты как у scipy); Хэмминг — NWaves (классические 0,54 и 0,46, но float: в WindowForFFT другой вариант
    /// 0,53836 и 0,46164).
    /// </summary>
    private static double[] WindowSamples(string m, int n, double? beta) => m switch
    {
        "kaiser" => [.. KaiserFir.Window(n, beta!.Value)],
        "hann" => [.. AI.DSP.DSPCore.WindowForFFT.HannWindow(n)],
        "blackman" => [.. AI.DSP.DSPCore.WindowForFFT.BlackmanWindow(n)],
        "rectangular" => [.. AI.DSP.DSPCore.WindowForFFT.RectWindow(n)],
        _ => [.. Window.Hamming(n).Select(v => (double)v)],
    };

    /// <summary>Неравномерность (макс − мин в полосах пропускания, дБ) и затухание (−макс в полосах задерживания, дБ) по БПФ.</summary>
    public static IirSpecCheck Check(double[] h, Band b, IirSpec spec)
    {
        double[] db = Db(Fft(h, GridSize));
        int bins = db.Length;
        double pMax = double.NegativeInfinity, pMin = double.PositiveInfinity, sMax = double.NegativeInfinity;
        for (int i = 0; i < bins; i++)
        {
            double fr = 0.5 * i / (bins - 1);
            if (b.InPass(fr))
            {
                pMax = Math.Max(pMax, db[i]);
                pMin = Math.Min(pMin, db[i]);
            }
            else if (b.InStop(fr))
            {
                sMax = Math.Max(sMax, db[i]);
            }
        }

        double ripple = pMax - pMin, att = -sMax;
        bool pass = ripple <= spec.RippleDb + 1e-9, stop = att >= spec.AttenuationDb - 1e-9;
        return new IirSpecCheck(ripple, att, pass, stop, pass && stop);
    }

    private static (double[] F, double[] Db, double[] Lin, double[] Phase) Response(double[] h, double fs, int points)
    {
        int size = 1;
        while (size < Math.Max(2 * (points - 1), h.Length))
        {
            size <<= 1;
        }

        ComplexDiscreteSignal r = Fft(h, size);
        double[] lin = [.. r.Real.Zip(r.Imag, (re, im) => Math.Sqrt((re * re) + (im * im)))];
        double[] ph = MathUtilsDSP.Unwrap([.. r.Real.Zip(r.Imag, (re, im) => Math.Atan2(im, re))]);
        double[] f = [.. Enumerable.Range(0, lin.Length).Select(i => fs * 0.5 * i / (lin.Length - 1))];
        return (f, Db(r), lin, [.. ph.Select(v => v * 180 / Math.PI)]);
    }

    /// <summary>Частотная характеристика КИХ на сетке 0…Fs/2: БПФ импульсной характеристики (AIF TransferFunction).</summary>
    private static ComplexDiscreteSignal Fft(double[] h, int size) => new TransferFunction(h).FrequencyResponse(size);

    private static double[] Db(ComplexDiscreteSignal r) =>
        [.. r.Real.Zip(r.Imag, (re, im) => Math.Max(-400, 10 * Math.Log10(Math.Max((re * re) + (im * im), 1e-40))))];

    private static double[][] Zeros(double[] h)
    {
        int first = Array.FindIndex(h, v => v != 0);
        if (first < 0 || h.Length - first < 2)
        {
            return [];
        }

        // Корни — TfToZp AIF (Дюран — Кернер). Он сходится только для приведенного полинома, а сам не нормирует:
        // полином делится на старший коэффициент (корни те же). Если не сошлось — нулей нет (см. note).
        double lead = h[first];
        ComplexDiscreteSignal z = TransferFunction.TfToZp([.. h[first..].Select(v => v / lead)], 20000);
        double[][] pairs = [.. z.Real.Zip(z.Imag, (re, im) => new[] { re, im })];
        return pairs.All(p => double.IsFinite(p[0]) && double.IsFinite(p[1])) ? pairs : [];
    }

    /// <summary>Полосы ТЗ в долях частоты дискретизации.</summary>
    public sealed class Band
    {
        public string Type { get; private init; } = "lowpass";
        public double[] Pass { get; private init; } = [];
        public double[] Stop { get; private init; } = [];

        /// <summary>Частоты среза — середины переходных полос.</summary>
        public double[] Cutoff { get; private init; } = [];

        /// <summary>Самая узкая переходная полоса.</summary>
        public double Transition { get; private init; }

        /// <summary>Границы полос для Remez (0 … 0,5) и желаемые уровни в полосах.</summary>
        public double[] RemezFreqs { get; private init; } = [];
        public double[] Desired { get; private init; } = [];

        /// <summary>ФВЧ и РФ требуют нечетной длины (тип I): у четной нуль на частоте Найквиста.</summary>
        public bool NeedsOddLength => Type is "highpass" or "bandstop";

        public static Band From(IirSpec spec)
        {
            string t = spec.BandType.Trim().ToLowerInvariant() switch
            {
                "lp" or "фнч" => "lowpass",
                "hp" or "фвч" => "highpass",
                "bp" or "пф" or "полосовой" => "bandpass",
                "bs" or "рф" or "режекторный" => "bandstop",
                var x => x,
            };
            double fs = spec.SampleRate;
            double[] p = [.. spec.PassEdges.Select(v => v / fs)], s = [.. spec.StopEdges.Select(v => v / fs)];
            double[] cut = [.. p.Zip(s, (a, b) => (a + b) / 2)];
            double tr = p.Zip(s, (a, b) => Math.Abs(a - b)).Min();
            (double[] freqs, double[] desired) = t switch
            {
                "lowpass" => (new[] { 0, p[0], s[0], 0.5 }, new[] { 1.0, 0 }),
                "highpass" => (new[] { 0, s[0], p[0], 0.5 }, new[] { 0, 1.0 }),
                "bandpass" => (new[] { 0, s[0], p[0], p[1], s[1], 0.5 }, new[] { 0, 1.0, 0 }),
                _ => (new[] { 0, p[0], s[0], s[1], p[1], 0.5 }, new[] { 1.0, 0, 1.0 }),
            };
            return new Band { Type = t, Pass = p, Stop = s, Cutoff = cut, Transition = tr, RemezFreqs = freqs, Desired = desired };
        }

        public bool InPass(double f) => Type switch
        {
            "lowpass" => f <= Pass[0],
            "highpass" => f >= Pass[0],
            "bandpass" => f >= Pass[0] && f <= Pass[1],
            _ => f <= Pass[0] || f >= Pass[1],
        };

        public bool InStop(double f) => Type switch
        {
            "lowpass" => f >= Stop[0],
            "highpass" => f <= Stop[0],
            "bandpass" => f <= Stop[0] || f >= Stop[1],
            _ => f >= Stop[0] && f <= Stop[1],
        };
    }
}
