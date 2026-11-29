using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core;
using DSPIIR.Core.Iir;

namespace DSPIIR.Mcp.Tools;

/// <summary>Инструменты БИХ-фильтров (расчет — AI.DSP.IIR, совпадает со scipy.signal).</summary>
public sealed class IirTools
{
    private const string Band = "Вид полосы: lowpass (ФНЧ), highpass (ФВЧ), bandpass (ПФ), bandstop (РФ)";
    private const string Fs = "Частота дискретизации, Гц";
    private const string Pass = "Границы полосы пропускания, Гц: одна для ФНЧ и ФВЧ, две (нижняя, верхняя) для ПФ и РФ";
    private const string Stop = "Границы полосы задерживания, Гц: одна для ФНЧ и ФВЧ, две для ПФ и РФ";
    private const string Ripple = "Допустимая неравномерность в полосе пропускания, дБ (например 1)";
    private const string Atten = "Требуемое затухание в полосе задерживания, дБ (например 40)";
    private const string Families = "Типы фильтров для сравнения: butterworth, chebyshev1, chebyshev2, elliptic, bessel; не задано — все пять";
    private const string Family = "Тип фильтра: butterworth (Баттерворт), chebyshev1 (Чебышев I), chebyshev2 (Чебышев II), elliptic (эллиптический), bessel (Бессель)";
    private const string Order = "Порядок прототипа; 0 (по умолчанию) — минимальный порядок по ТЗ из passEdges/stopEdges";
    private const string Cutoff = "Частота среза, Гц (одна для ФНЧ/ФВЧ, две для ПФ/РФ), при заданном порядке. Для chebyshev2 — граница задерживания";
    private const string Norm = "Нормировка фильтра Бесселя при заданном порядке: phase (как scipy по умолчанию), delay, magnitude";

    [AgentTool("iir_order", "Минимальный порядок БИХ-фильтра по ТЗ для каждого типа (Баттерворт, Чебышев I и II, эллиптический, Бессель): " +
        "порядок прототипа, порядок цифрового фильтра, число звеньев второго порядка, частоты среза. Для сравнения вариантов до расчета. " +
        "Ошибка ТЗ (например, граница пропускания ФНЧ выше границы задерживания) возвращается понятным текстом.")]
    public string Order_(
        [ToolParameter(Band)][Description(Band)] string bandType,
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Pass)][Description(Pass)] double[] passEdges,
        [ToolParameter(Stop)][Description(Stop)] double[] stopEdges,
        [ToolParameter(Ripple)][Description(Ripple)] double rippleDb,
        [ToolParameter(Atten)][Description(Atten)] double attenuationDb,
        [ToolParameter(Families, Required = false)][Description(Families)] string[]? families = null) =>
        ToolJson.Run(() => IirService.Orders(new IirSpec(bandType, sampleRate, passEdges, stopEdges, rippleDb, attenuationDb), families));

    [AgentTool("iir_design", "Рассчитать БИХ-фильтр: по ТЗ (минимальный порядок) или по заданному порядку и частоте среза. Возвращает звенья " +
        "второго порядка SOS [b0, b1, b2, a0, a1, a2] (как scipy.signal), передаточную функцию b/a, нули, полюсы и усиление, устойчивость, " +
        "наибольший радиус полюса, фактические неравномерность и затухание с отметкой о выполнении ТЗ, число операций на отсчет.")]
    public string Design(
        [ToolParameter(Family)][Description(Family)] string family,
        [ToolParameter(Band)][Description(Band)] string bandType,
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null,
        [ToolParameter(Norm, Required = false)][Description(Norm)] string besselNormalization = "phase") =>
        ToolJson.Run(() =>
        {
            bool hasSpec = passEdges is { Length: > 0 } && stopEdges is { Length: > 0 };
            IirSpec? spec = hasSpec ? new IirSpec(bandType, sampleRate, passEdges!, stopEdges!, rippleDb, attenuationDb) : null;
            if (order > 0)
            {
                if (cutoff is not { Length: > 0 })
                {
                    throw new SpecificationException("При заданном порядке нужна частота среза cutoff, Гц.");
                }

                return IirService.DesignByOrder(family, bandType, order, sampleRate, cutoff, rippleDb, attenuationDb, besselNormalization, spec);
            }

            return spec == null
                ? throw new SpecificationException("Задайте ТЗ (passEdges и stopEdges) или порядок order с частотой среза cutoff.")
                : IirService.DesignBySpec(family, spec);
        });

    private const string Kind = "Вид биквада (формулы RBJ): lowpass, highpass, bandpass, notch, allpass, peaking, lowshelf, highshelf";
    private const string F0 = "Характерная частота, Гц";
    private const string Q = "Добротность Q; по умолчанию 0,7071";
    private const string Gain = "Усиление, дБ (peaking, lowshelf, highshelf)";

    [AgentTool("biquad_design", "Рассчитать одно звено второго порядка (биквад) по формулам RBJ: ФНЧ, ФВЧ, полосовой, режекторный, " +
        "фазовый, колокол, полки. Возвращает коэффициенты в том же виде, что iir_design.")]
    public string Biquad(
        [ToolParameter(Kind)][Description(Kind)] string kind,
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(F0)][Description(F0)] double frequency,
        [ToolParameter(Q, Required = false)][Description(Q)] double q = 0.7071067811865476,
        [ToolParameter(Gain, Required = false)][Description(Gain)] double gainDb = 0) =>
        ToolJson.Run(() => IirService.DesignBiquad(kind, sampleRate, frequency, q, gainDb));
}
