using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Fir;
using DSPIIR.Core.Iir;

namespace DSPIIR.Mcp.Tools;

/// <summary>Инструменты КИХ-фильтров (расчет — AIF: окно Кайзера, метод окон, Паркс — Макклеллан; совпадает со scipy.signal).</summary>
public sealed class FirTools
{
    private const string Band = "Вид полосы: lowpass (ФНЧ), highpass (ФВЧ), bandpass (ПФ), bandstop (РФ)";
    private const string Fs = "Частота дискретизации, Гц";
    private const string Pass = "Границы полосы пропускания, Гц: одна для ФНЧ и ФВЧ, две (нижняя, верхняя) для ПФ и РФ";
    private const string Stop = "Границы полосы задерживания, Гц: одна для ФНЧ и ФВЧ, две для ПФ и РФ";
    private const string Ripple = "Допустимая неравномерность в полосе пропускания, дБ (например 0,5)";
    private const string Atten = "Требуемое затухание в полосе задерживания, дБ (например 60)";
    private const string Method = "Метод: kaiser (окно Кайзера, длина и β по затуханию), equiripple (равноволновый, Паркс — Макклеллан), " +
        "hamming, hann, blackman, rectangular (метод окон); по умолчанию kaiser";
    private const string Taps = "Число коэффициентов; 0 (по умолчанию) — по ТЗ: оценка по формуле и наращивание, пока ТЗ не выполнено";
    private const string Points = "Число точек АЧХ и ФЧХ в ответе (0…Fs/2); по умолчанию 1024";

    [AgentTool("fir_order", "Длина КИХ-фильтра по ТЗ для каждого метода (окно Кайзера, равноволновый, окна Хэмминга, Ханна, Блэкмана, " +
        "прямоугольное): оценка по формуле и длина, при которой ТЗ выполнено; для окон, у которых затухания не хватает при любой длине, — " +
        "пояснение. Для сравнения с БИХ (iir_order) и выбора метода.")]
    public string Order(
        [ToolParameter(Band)][Description(Band)] string bandType,
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Pass)][Description(Pass)] double[] passEdges,
        [ToolParameter(Stop)][Description(Stop)] double[] stopEdges,
        [ToolParameter(Ripple)][Description(Ripple)] double rippleDb,
        [ToolParameter(Atten)][Description(Atten)] double attenuationDb) =>
        ToolJson.Run(() => FirService.Orders(new IirSpec(bandType, sampleRate, passEdges, stopEdges, rippleDb, attenuationDb)));

    [AgentTool("fir_design", "Рассчитать КИХ-фильтр по ТЗ или по заданной длине. Возвращает коэффициенты h (b = h, a = [1]), длину, β окна Кайзера, " +
        "частоты среза, задержку (N − 1)/2, фактические неравномерность и затухание с отметкой о выполнении ТЗ, АЧХ (дБ и разы) и " +
        "развернутую ФЧХ на сетке 0…Fs/2, нули (до 257 коэффициентов), число операций на отсчет. Характеристики считаются по БПФ " +
        "импульсной характеристики. Фильтр сохраняется filter_save (b = h, a = [1]) и переводится в код через firmware_* (stages).")]
    public string Design(
        [ToolParameter(Band)][Description(Band)] string bandType,
        [ToolParameter(Fs)][Description(Fs)] double sampleRate,
        [ToolParameter(Pass)][Description(Pass)] double[] passEdges,
        [ToolParameter(Stop)][Description(Stop)] double[] stopEdges,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 0.5,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double attenuationDb = 60,
        [ToolParameter(Method, Required = false)][Description(Method)] string method = "kaiser",
        [ToolParameter(Taps, Required = false)][Description(Taps)] int taps = 0,
        [ToolParameter(Points, Required = false)][Description(Points)] int points = 1024) =>
        ToolJson.Run(() => FirService.Design(new IirSpec(bandType, sampleRate, passEdges, stopEdges, rippleDb, attenuationDb), method, taps, points));
}
