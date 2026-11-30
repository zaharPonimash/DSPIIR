using DSPIIR.Core;
using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Synthesis;

namespace DSPIIR.Mcp.Tools;

/// <summary>Синтез тракта ПЧД по ТЗ (методология диссертации, п. 2.5).</summary>
public sealed class SynthesisTools
{
    private const string SourceRate = "Исходная частота дискретизации F_S в герцах (384 кГц = 384000)";
    private const string TargetRate = "Целевая частота дискретизации F_T в герцах (44,1 кГц = 44100)";
    private const string Band = "Полоса полезного сигнала B в герцах (4 кГц = 4000); меньше половины меньшей из частот";
    private const string Snr = "Требуемое ОСШ тракта, дБ (например 60)";
    private const string Board = "Плата: rp2040, esp32, esp32s3, stm32f4, atmega328p (ОЗУ, флеш и веса тактов для ранжирования и загрузки)";
    private const string Language = "Язык кода: c_pico_sdk, c_arduino, c_esp_idf, c_generic, micropython (для micropython загрузка по тактам не оценивается)";
    private const string MaxLoad = "Допустимая загрузка вычислителя, доля (по умолчанию 0,8)";
    private const string Prescreen = "Предварительный отсев по функционалу (2.15) в спектральной форме; false — моделируются все допустимые варианты";

    [AgentTool("resampler_synthesize", "Синтез тракта передискретизации по ТЗ (методология диссертации, п. 2.5): сетка структур (ПФ, Ф, ПФM+Ф, ПФ+ПФ, " +
        "ИГФ+К+ПФ, ИГФ+К+Ф) и параметров; аналитический отсев (правило 1 — число каскадов ИГФ по подавлению наложений, правило 2 — допустимая " +
        "частота для фильтра Фэрроу); предварительный отсев по функционалу подобия (2.15) в спектральной форме без моделирования (оценка ниже " +
        "требования более чем на 3 дБ); моделирование в Q16 и ОСШ относительно идеального сигнала с поиском дробной задержки; отсев по памяти; ранжирование по тактам на плате " +
        "и отсев по загрузке; оценка результатов проверки по функционалу и проверка лучших на независимом сигнале и сигнале с внеполосной составляющей. Возвращает выбранную структуру и " +
        "параметры, звенья с частотами, все смоделированные варианты, отсеянные с причинами и протокол шагов. Код выбранной схемы — " +
        "firmware_generate с structure и параметрами из ответа. Расчет занимает от секунд до минуты.")]
    public string Synthesize(
        [ToolParameter(SourceRate)][Description(SourceRate)] int sourceRate,
        [ToolParameter(TargetRate)][Description(TargetRate)] int targetRate,
        [ToolParameter(Band)][Description(Band)] int band,
        [ToolParameter(Snr)][Description(Snr)] double snrDb,
        [ToolParameter(Board, Required = false)][Description(Board)] string board = "rp2040",
        [ToolParameter(Language, Required = false)][Description(Language)] string language = "c_generic",
        [ToolParameter(MaxLoad, Required = false)][Description(MaxLoad)] double maxLoad = 0.8,
        [ToolParameter(Prescreen, Required = false)][Description(Prescreen)] bool prescreen = true) =>
        ToolJson.Run(() =>
        {
            string b = SpecNormalizer.BoardAlias(board), l = SpecNormalizer.LanguageAlias(language);
            return Synthesizer.Run(new SynthesisSpec(sourceRate, targetRate, band, snrDb, b, l, maxLoad, Prescreen: prescreen), BoardCatalog.Get(b), ToolStatus.Report);
        });

    private const string Any = "Как написал пользователь (строкой); не угадывать, если не названо";

    [AgentTool("resampler_spec_check", "Проверка ТЗ на тракт передискретизации до синтеза (как validate_spec агента диссертации): приводит названия " +
        "платы и среды к ключам (Raspberry Pi Pico → rp2040, Arduino → c_arduino), частоты меньше 1000 считает килогерцами, «шум −60 дБ» — ОСШ 60 дБ; " +
        "возвращает нормализованное ТЗ, все ошибки сразу (чего не хватает, недопустимые значения, сочетание платы и среды) и примечания. " +
        "Вызывать, когда все шесть величин названы пользователем; при ошибках требований не менять их самому, а спросить пользователя.")]
    public string Check(
        [ToolParameter(SourceRate + ". " + Any, Required = false)][Description(SourceRate)] string? sourceRate = null,
        [ToolParameter(TargetRate + ". " + Any, Required = false)][Description(TargetRate)] string? targetRate = null,
        [ToolParameter(Band + ". " + Any, Required = false)][Description(Band)] string? band = null,
        [ToolParameter(Snr + ". " + Any, Required = false)][Description(Snr)] string? snrDb = null,
        [ToolParameter("Плата, как назвал пользователь (например Raspberry Pi Pico, Arduino Uno, ESP32)", Required = false)][Description(Board)] string? board = null,
        [ToolParameter("Среда разработки, как назвал пользователь (например Pico SDK, Arduino, ESP-IDF, MicroPython)", Required = false)][Description(Language)] string? language = null,
        [ToolParameter("Имя модуля (латиница); необязательно", Required = false)][Description("Имя модуля")] string? name = null) =>
        ToolJson.Run(() => SpecNormalizer.Check(new RawSynthesisSpec(sourceRate, targetRate, band, snrDb, board, language, name)));
}
