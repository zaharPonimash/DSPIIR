using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Analysis;
using DSPIIR.Core.Resampling;
using DSPIIR.Core.Signals;
using DSPIIR.Core.Simulation;

namespace DSPIIR.Mcp.Tools;

/// <summary>Анализ фильтров и моделирование сигналов (инструменты 2 и 3).</summary>
public sealed class AnalysisTools
{
    private const string Fs = "Частота дискретизации фильтра, Гц";
    private const string Sos = "Звенья второго порядка [[b0, b1, b2, a0, a1, a2], ...], например из iir_design. Если заданы, параметры расчета не нужны";
    private const string Family = "Тип БИХ для расчета (если нет sos): butterworth, chebyshev1, chebyshev2, elliptic, bessel";
    private const string Band = "Вид полосы: lowpass, highpass, bandpass, bandstop. С passEdges и stopEdges это ТЗ, по которому фильтр и рассчитывается, и проверяется";
    private const string Pass = "Границы пропускания, Гц";
    private const string Stop = "Границы задерживания, Гц";
    private const string Ripple = "Неравномерность в полосе пропускания, дБ; по умолчанию 1";
    private const string Atten = "Затухание в полосе задерживания, дБ; по умолчанию 40";
    private const string Order = "Порядок прототипа при расчете по порядку; 0 — по ТЗ";
    private const string Cutoff = "Частоты среза при заданном порядке, Гц";
    private const string B = "Числитель b передаточной функции (КИХ или БИХ, например из filter_load); переводится в звенья SOS";
    private const string A = "Знаменатель a передаточной функции";
    private const string Points = "Число точек сетки частот, от 8 до 4096; по умолчанию 512";
    private const string From = "Нижняя частота сетки, Гц; по умолчанию 0";
    private const string To = "Верхняя частота сетки, Гц; по умолчанию половина частоты дискретизации";
    private const string Log = "Логарифмическая сетка частот (нужна нижняя частота больше 0)";
    private const string Len = "Длина импульсной и переходной характеристик, отсчетов; по умолчанию 128";

    [AgentTool("filter_analyze", "Анализ БИХ-фильтра, заданного звеньями SOS или параметрами расчета: АЧХ (дБ), ФЧХ (рад, без скачков 2π), " +
        "групповая задержка (отсчеты) на сетке частот, нули и полюсы, устойчивость и наибольший радиус полюса, импульсная и переходная " +
        "характеристики, проверка ТЗ (если заданы bandType, passEdges, stopEdges), число операций на отсчет. Нули АЧХ на единичной окружности " +
        "даются как −400 дБ.")]
    public string Analyze(
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(Band, Required = false)][Description(Band)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null,
        [ToolParameter(B, Required = false)][Description(B)] double[]? b = null,
        [ToolParameter(A, Required = false)][Description(A)] double[]? a = null,
        [ToolParameter(Points, Required = false)][Description(Points)] int points = 512,
        [ToolParameter(From, Required = false)][Description(From)] double fromHz = 0,
        [ToolParameter(To, Required = false)][Description(To)] double? toHz = null,
        [ToolParameter(Log, Required = false)][Description(Log)] bool logarithmic = false,
        [ToolParameter(Len, Required = false)][Description(Len)] int responseLength = 128) =>
        ToolJson.Run(() => FilterAnalysis.Analyze(
            FilterSource.Resolve(new FilterInput(sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, attenuationDb, order, cutoff, b, a)),
            new FrequencyGrid(points, fromHz, toHz, logarithmic), responseLength));

    private const string Arith = "Арифметика: q16 (прямая форма I, 64-битный накопитель при правилах recommended). q15, q31, float32 пока не реализованы";
    private const string Rules = "Правила Q16: recommended (округление, 64-битный накопитель; по умолчанию), author (отбрасывание, как в диссертации), rounded";
    private const string Tones = "Тоны тестового сигнала для ОСШ квантования выхода, Гц; по умолчанию 0,01; 0,05; 0,2 от частоты дискретизации";
    private const string Amp = "Амплитуда каждого тона; по умолчанию 0,1";
    private const string Noise = "СКО белого нормального шума, добавляемого к тонам; по умолчанию 0";
    private const string Dur = "Длительность тестового сигнала, с; по умолчанию 1";

    [AgentTool("filter_quantize", "Влияние целочисленной арифметики на БИХ-фильтр: квантованные коэффициенты в целых Q16, наибольшая ошибка " +
        "коэффициента, полюсы и устойчивость после квантования, отклонение АЧХ, выполнение ТЗ до и после квантования, ОСШ квантования и D_N " +
        "выхода целочисленного фильтра относительно double на тестовом сигнале, наибольшее значение выхода. Фильтр задается как в filter_analyze. " +
        "Предельные циклы и переполнение промежуточных сумм пока не проверяются (перечислены в notImplemented).")]
    public string Quantize(
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(Band, Required = false)][Description(Band)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null,
        [ToolParameter(Arith, Required = false)][Description(Arith)] string arithmetic = "q16",
        [ToolParameter(Rules, Required = false)][Description(Rules)] string q16Rules = "recommended",
        [ToolParameter(Tones, Required = false)][Description(Tones)] double[]? tones = null,
        [ToolParameter(Amp, Required = false)][Description(Amp)] double amplitude = 0.1,
        [ToolParameter(Noise, Required = false)][Description(Noise)] double noiseRms = 0,
        [ToolParameter(Dur, Required = false)][Description(Dur)] double duration = 1,
        [ToolParameter(Points, Required = false)][Description(Points)] int points = 512) =>
        ToolJson.Run(() => QuantizationAnalysis.Analyze(
            FilterSource.Resolve(new FilterInput(sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, attenuationDb, order, cutoff)),
            arithmetic, q16Rules, new FrequencyGrid(points),
            tones is { Length: > 0 } ? new ToneSignal("свои тоны", tones, new double[tones.Length], amplitude) : null, noiseRms, duration));

    private const string Signal = "Сигнал: wide (Ш диссертации), narrow (У), noise (только шум, нужен noiseRms) или свои tones; WAV задается wavPath";
    private const string SigTones = "Свои тоны, Гц";
    private const string Phases = "Фазы своих тонов, рад";
    private const string SigAmp = "Амплитуда каждого тона; по умолчанию 0,18 (как в главе 3)";
    private const string Seed = "Зерно генератора шума; по умолчанию 1";
    private const string Wav = "Путь к WAV-файлу (PCM, первый канал); его частота должна совпадать с частотой входа системы";
    private const string SigDur = "Длительность, с (до 10); по умолчанию 1";
    private const string OutWav = "Путь для записи выхода целочисленной модели в WAV 16 бит (необязательно)";
    private const string SimRules = "Правила Q16; по умолчанию recommended для фильтра и author для передискретизации";
    private const string Scheme = "Если задана, моделируется система передискретизации: polyphase, cic_corrector_farrow или chain (как в resampler_design); иначе фильтр";
    private const string Src = "F_S системы передискретизации, Гц";
    private const string Dst = "F_T системы передискретизации, Гц";
    private const string RsBand = "Полоса сигнала системы передискретизации, Гц";
    private const string Stages = "Звенья цепочки для scheme = chain (как в resampler_design)";

    [AgentTool("signal_simulate", "Пропустить тестовый сигнал (тоны, сигналы Ш и У диссертации, белый шум, WAV) через БИХ-фильтр или систему " +
        "передискретизации в double и в целочисленной модели Q16. Возвращает ОСШ квантования и D_N, наибольшее значение выхода, первые 64 " +
        "отсчета обоих выходов, спектры входа и выходов по Уэлчу (окно Ханна до 8192, дБ относительно максимума спектра входа, до 1024 точек) " +
        "с пиками; по желанию пишет выход в WAV. Фильтр задается как в filter_analyze (sampleRate и sos или параметры расчета), система " +
        "передискретизации — параметром scheme и частотами.")]
    public string Simulate(
        [ToolParameter(Signal, Required = false)][Description(Signal)] string signal = "wide",
        [ToolParameter(SigTones, Required = false)][Description(SigTones)] double[]? tones = null,
        [ToolParameter(Phases, Required = false)][Description(Phases)] double[]? phases = null,
        [ToolParameter(SigAmp, Required = false)][Description(SigAmp)] double? amplitude = null,
        [ToolParameter(Noise, Required = false)][Description(Noise)] double noiseRms = 0,
        [ToolParameter(Seed, Required = false)][Description(Seed)] int seed = 1,
        [ToolParameter(Wav, Required = false)][Description(Wav)] string? wavPath = null,
        [ToolParameter(SigDur, Required = false)][Description(SigDur)] double duration = 1,
        [ToolParameter(OutWav, Required = false)][Description(OutWav)] string? outputWav = null,
        [ToolParameter(SimRules, Required = false)][Description(SimRules)] string? q16Rules = null,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(Band, Required = false)][Description(Band)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(RsBand, Required = false)][Description(RsBand)] double band = 0,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null,
        [ToolParameter("K, каскадов ИГФ (scheme = cic_corrector_farrow)", Required = false)][Description("K, каскадов ИГФ (scheme = cic_corrector_farrow)")] int cicStages = 4,
        [ToolParameter("O, длина корректора (scheme = cic_corrector_farrow)", Required = false)][Description("O, длина корректора (scheme = cic_corrector_farrow)")] int correctorTaps = 31,
        [ToolParameter("p, степень Фэрроу: 1, 3 или 5 (scheme = cic_corrector_farrow)", Required = false)][Description("p, степень Фэрроу: 1, 3 или 5 (scheme = cic_corrector_farrow)")] int farrowOrder = 3) =>
        ToolJson.Run(() =>
        {
            var sig = new SignalSpec(signal, tones, phases, amplitude, noiseRms, seed, wavPath, duration);
            if (!string.IsNullOrWhiteSpace(scheme))
            {
                return SignalSimulation.Run(sig, null, new ResamplerSpec(scheme, sourceRate, targetRate, band, CicStages: cicStages, CorrectorTaps: correctorTaps,
                    FarrowOrder: farrowOrder, Stages: stages), q16Rules, outputWav);
            }

            return SignalSimulation.Run(sig,
                new FilterInput(sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, attenuationDb, order, cutoff), null, q16Rules, outputWav);
        });
}
