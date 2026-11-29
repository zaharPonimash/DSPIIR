using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Synthesis;

namespace DSPIIR.Mcp.Tools;

/// <summary>Синтез тракта ПЧД по ТЗ (методология диссертации, п. 2.5).</summary>
public sealed class SynthesisTools
{
    private const string SourceRate = "Исходная частота дискретизации F_S, Гц (например 384000)";
    private const string TargetRate = "Целевая частота дискретизации F_T, Гц (например 44100)";
    private const string Band = "Полоса полезного сигнала B, Гц; меньше половины меньшей из частот";
    private const string Snr = "Требуемое ОСШ тракта, дБ (например 60)";
    private const string Board = "Плата: rp2040, esp32, esp32s3, stm32f4, atmega328p (ОЗУ, флеш и веса тактов для ранжирования и загрузки)";
    private const string Language = "Язык кода: c_pico_sdk, c_arduino, c_esp_idf, c_generic, micropython (для micropython загрузка по тактам не оценивается)";
    private const string MaxLoad = "Допустимая загрузка вычислителя, доля (по умолчанию 0,8)";

    [AgentTool("resampler_synthesize", "Синтез тракта передискретизации по ТЗ (методология диссертации, п. 2.5): сетка структур (ПФ, Ф, ПФM+Ф, ПФ+ПФ, " +
        "ИГФ+К+ПФ, ИГФ+К+Ф) и параметров; аналитический отсев (правило 1 — число каскадов ИГФ по подавлению наложений, правило 2 — допустимая " +
        "частота для фильтра Фэрроу); моделирование в Q16 и ОСШ относительно стандартной схемы; отсев по памяти; ранжирование по тактам на плате " +
        "и отсев по загрузке; проверка лучших на независимом сигнале и сигнале с внеполосной составляющей. Возвращает выбранную структуру и " +
        "параметры, звенья с частотами, все смоделированные варианты, отсеянные с причинами и протокол шагов. Код выбранной схемы — " +
        "firmware_generate с structure и параметрами из ответа. Расчет занимает от секунд до минуты.")]
    public string Synthesize(
        [ToolParameter(SourceRate)][Description(SourceRate)] int sourceRate,
        [ToolParameter(TargetRate)][Description(TargetRate)] int targetRate,
        [ToolParameter(Band)][Description(Band)] int band,
        [ToolParameter(Snr)][Description(Snr)] double snrDb,
        [ToolParameter(Board, Required = false)][Description(Board)] string board = "rp2040",
        [ToolParameter(Language, Required = false)][Description(Language)] string language = "c_generic",
        [ToolParameter(MaxLoad, Required = false)][Description(MaxLoad)] double maxLoad = 0.8) =>
        ToolJson.Run(() => Synthesizer.Run(new SynthesisSpec(sourceRate, targetRate, band, snrDb, board, language.Trim().ToLowerInvariant(), maxLoad),
            BoardCatalog.Get(board)));
}
