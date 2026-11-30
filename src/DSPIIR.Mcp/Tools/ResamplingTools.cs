using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Resampling;
using DSPIIR.Core.Signals;

namespace DSPIIR.Mcp.Tools;

/// <summary>
/// Инструменты передискретизации. Описание параметра стоит дважды: [ToolParameter] читает агент AI.LLM,
/// [Description] — схема MCP (мост AIF пока не переносит [ToolParameter] в схему, см. отчет, «Нужно в AIF», п. 11).
/// </summary>
public sealed class ResamplingTools
{
    private const string Scheme = "Схема: polyphase (стандартная схема главы 3: КИХ-ФНЧ по Кайзеру на частоте P·F_S, полифазная реализация), " +
        "cic_corrector_farrow (ИГФ + корректор + фильтр Фэрроу, рис. 3.1 диссертации), chain (своя многоскоростная цепочка из stages)";
    private const string SourceRate = "Исходная частота дискретизации F_S, Гц (384 кГц = 384000)";
    private const string TargetRate = "Целевая частота дискретизации F_T, Гц (44,1 кГц = 44100)";
    private const string Band = "Граница полосы полезного сигнала B, Гц; меньше половины меньшей из частот";
    private const string Atten = "Затухание КИХ-фильтра по Кайзеру в полосе задерживания, дБ (схема polyphase); по умолчанию 80";
    private const string CicStages = "K, число каскадов ИГФ (схема cic_corrector_farrow); по умолчанию 4";
    private const string Taps = "O, число коэффициентов корректора ИГФ, нечетное; по умолчанию 31";
    private const string Beta = "Параметр окна Кайзера корректора; по умолчанию 5";
    private const string FarrowOrder = "Степень полинома Лагранжа фильтра Фэрроу: 1, 3 (по умолчанию) или 5";
    private const string Stages = "Звенья цепочки для схемы chain, по порядку от входа. Поля звена: type (cic_decimator, cic_interpolator, corrector, " +
        "polyphase, farrow), factor (R для ИГФ и корректора), cicStages, interpolation и decimation (P и Q для polyphase), attenuationDb, " +
        "taps и beta (корректор), cutoffHz (граница корректора), outputRate (частота на выходе Фэрроу, Гц), farrowOrder";
    private const string Signal = "Тестовый сигнал: wide (сигнал Ш диссертации: 1; 5; 11; 17; 19,5 кГц) или narrow (сигнал У: 0,3; 0,7; 1,5; 2,6; 3,9 кГц); " +
        "фазы как в экспериментах главы 3. Не нужен, если заданы tones";
    private const string Tones = "Свои частоты тонов, Гц (вместо signal)";
    private const string Phases = "Фазы своих тонов, рад; по умолчанию нулевые";
    private const string Amplitude = "Амплитуда каждого тона; по умолчанию 0,18";
    private const string Duration = "Длительность сигнала, с (до 10); по умолчанию 1, как в таблицах 3.2–3.4";
    private const string Rules = "Правила Q16: author (умножение автора с отбрасыванием, таблица 3.4), rounded (с округлением), recommended (округление и 64-битный накопитель)";

    [AgentTool("resampler_design", "Построить систему передискретизации из диссертации: стандартную полифазную схему, ИГФ + корректор + Фэрроу " +
        "или свою многоскоростную цепочку. Возвращает звенья с параметрами, частоты между звеньями, задержку и число операций на выходной " +
        "отсчет и за секунду (в double и в Q16). Моделирование сигнала не выполняется (для этого resampler_simulate).")]
    public string Design(
        [ToolParameter(Scheme)][Description(Scheme)] string scheme,
        [ToolParameter(SourceRate)][Description(SourceRate)] int sourceRate,
        [ToolParameter(TargetRate)][Description(TargetRate)] int targetRate,
        [ToolParameter(Band)][Description(Band)] double band,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 80,
        [ToolParameter(CicStages, Required = false)][Description(CicStages)] int cicStages = 4,
        [ToolParameter(Taps, Required = false)][Description(Taps)] int correctorTaps = 31,
        [ToolParameter(Beta, Required = false)][Description(Beta)] double correctorBeta = 5.0,
        [ToolParameter(FarrowOrder, Required = false)][Description(FarrowOrder)] int farrowOrder = 3,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null) =>
        ToolJson.Run(() => ResamplerAnalysis.Describe(new ResamplerSpec(scheme, sourceRate, targetRate, band, attenuationDb, cicStages,
            correctorTaps, correctorBeta, farrowOrder, stages)));

    [AgentTool("resampler_simulate", "Промоделировать систему передискретизации на тестовом сигнале в double и в целочисленной арифметике Q16. " +
        "Возвращает ОСШ относительно стандартной схемы (Кайзер, 80 дБ; как таблица 3.3), ОСШ относительно идеального сигнала, D_N — дисперсию " +
        "шума квантования Q16 (таблица 3.4), ОСШ квантования, число операций за секунду (таблица 3.2) и время расчета. ОСШ относительно идеального " +
        "сигнала считается с поиском дробной задержки (snrVsIdealDb, для Q16 snrVsIdealQ16Db, найденная задержка measuredDelayOutputSamples). " +
        "В lines — показатели по модели спектральных линий: усиление на каждом тоне, неравномерность, наибольшие побочные составляющие " +
        "(копии спектра и наложение), диапазон без побочных составляющих sfdrDb, оценка ОСШ по функционалу (2.15). Параметры системы те же, " +
        "что у resampler_design.")]
    public string Simulate(
        [ToolParameter(Scheme)][Description(Scheme)] string scheme,
        [ToolParameter(SourceRate)][Description(SourceRate)] int sourceRate,
        [ToolParameter(TargetRate)][Description(TargetRate)] int targetRate,
        [ToolParameter(Band)][Description(Band)] double band,
        [ToolParameter(Signal, Required = false)][Description(Signal)] string signal = "wide",
        [ToolParameter(Tones, Required = false)][Description(Tones)] double[]? tones = null,
        [ToolParameter(Phases, Required = false)][Description(Phases)] double[]? phases = null,
        [ToolParameter(Amplitude, Required = false)][Description(Amplitude)] double? amplitude = null,
        [ToolParameter(Duration, Required = false)][Description(Duration)] double duration = 1.0,
        [ToolParameter(Rules, Required = false)][Description(Rules)] string q16Rules = "author",
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 80,
        [ToolParameter(CicStages, Required = false)][Description(CicStages)] int cicStages = 4,
        [ToolParameter(Taps, Required = false)][Description(Taps)] int correctorTaps = 31,
        [ToolParameter(Beta, Required = false)][Description(Beta)] double correctorBeta = 5.0,
        [ToolParameter(FarrowOrder, Required = false)][Description(FarrowOrder)] int farrowOrder = 3,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null) =>
        ToolJson.Run(() => ResamplerAnalysis.Evaluate(
            new ResamplerSpec(scheme, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps, correctorBeta, farrowOrder, stages),
            TestSignals.Resolve(signal, tones, phases, amplitude, band), duration, q16Rules));

    private const string Fs = "Частота дискретизации, Гц; по умолчанию 48000";
    private const string C = "Скорость распространения, м/с; по умолчанию 343 (звук в воздухе)";
    private const string R0 = "Начальная дальность R₀, м; по умолчанию 3";
    private const string V = "Скорость удаления V, м/с; по умолчанию 1,5";
    private const string Acc = "Ускорение, м/с²; по умолчанию 0,5";
    private const string Jerk = "Рывок, м/с³; по умолчанию −0,2";
    private const string Dur = "Длительность, с; по умолчанию 2";
    private const string F = "F, число дробных разрядов задержки; по умолчанию 32";
    private const string B = "B, период пересчета задержки по точной формуле, отсчетов; по умолчанию 256";
    private const string Arith = "Арифметика: q16 (по умолчанию) или double";
    private const string MotionRules = "Правила Q16; по умолчанию rounded, как в эксперименте motion_compensation.py";

    [AgentTool("moving_source_simulate", "Промоделировать компенсацию движения источника (п. 3.3): принятый сигнал при дальности " +
        "R(t) = R₀ + V·t + a·t²/2 + j·t³/6 пересчитывается рекурсивным вычислением задержки с F дробными разрядами и пересчетом через B отсчетов, " +
        "затем фильтром Фэрроу. Возвращает ОСШ восстановленного сигнала относительно излученного (сигнал У) и накопленный сдвиг в отсчетах.")]
    public string MovingSource(
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 48000,
        [ToolParameter(C, Required = false)][Description(C)] double propagationSpeed = 343,
        [ToolParameter(R0, Required = false)][Description(R0)] double range0 = 3,
        [ToolParameter(V, Required = false)][Description(V)] double velocity = 1.5,
        [ToolParameter(Acc, Required = false)][Description(Acc)] double acceleration = 0.5,
        [ToolParameter(Jerk, Required = false)][Description(Jerk)] double jerk = -0.2,
        [ToolParameter(Dur, Required = false)][Description(Dur)] double duration = 2,
        [ToolParameter(F, Required = false)][Description(F)] int fractionBits = 32,
        [ToolParameter(B, Required = false)][Description(B)] int rebindPeriod = 256,
        [ToolParameter(Arith, Required = false)][Description(Arith)] string arithmetic = "q16",
        [ToolParameter(MotionRules, Required = false)][Description(MotionRules)] string q16Rules = "rounded",
        [ToolParameter(Signal, Required = false)][Description(Signal)] string signal = "narrow") =>
        ToolJson.Run(() => MovingSourceScenario.Run(
            new MovingSourceSpec(sampleRate, propagationSpeed, range0, velocity, acceleration, jerk, duration, fractionBits, rebindPeriod, arithmetic, q16Rules),
            TestSignals.Resolve(signal, null, null, null)));
}
