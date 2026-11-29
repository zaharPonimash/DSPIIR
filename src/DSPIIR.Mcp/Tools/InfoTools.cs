using AI.LLM.Agents.Tools;

namespace DSPIIR.Mcp.Tools;

/// <summary>Сведения о сервере: что умеет и что еще не реализовано.</summary>
public sealed class InfoTools
{
    private static readonly object Capabilities = new
    {
        server = "DSPIIR",
        purpose = "Синтез, анализ и генерация кода фильтров и систем передискретизации с целочисленной арифметикой (диссертация, специальность 2.2.13).",
        ready = new[]
        {
            "resampler_design: стандартная полифазная схема, ИГФ + корректор + Фэрроу, своя многоскоростная цепочка",
            "resampler_simulate: ОСШ, D_N, операции на тестовых сигналах диссертации в double и Q16",
            "moving_source_simulate: компенсация движения источника",
            "iir_order, iir_design, biquad_design: БИХ по ТЗ (Баттерворт, Чебышев I и II, эллиптический, Бессель; ФНЧ, ФВЧ, ПФ, РФ)",
            "filter_analyze: АЧХ, ФЧХ, ГВЗ, нули и полюсы, устойчивость, импульсная и переходная характеристики, проверка ТЗ; фильтр звеньями SOS, параметрами расчета или полиномами b/a",
            "filter_save, filter_load: файлы фильтров DSPIIR (*.ai_fr_filter AI Framework и JSON версии 1.0)",
            "board_detect, board_run: запуск на плате через разрешенный порт, такты и побитная проверка выхода",
            "filter_quantize: квантование коэффициентов и арифметика Q16 для БИХ, ОСШ квантования выхода",
            "signal_simulate: тоны, сигналы диссертации, шум, WAV через фильтр или систему передискретизации; спектры",
            "board_list, firmware_estimate: профили плат данными, оценка тактов, загрузки и памяти",
            "firmware_generate: код C (Pico SDK, Arduino, ESP-IDF, переносимый) и MicroPython для схем передискретизации, C для БИХ",
            "firmware_build: сборка arduino-cli (RP2040, ATmega), MSVC, проверка MicroPython",
            "firmware_verify_host: побитная сверка кода C с моделью на компьютере",
            "coefficients_export: коэффициенты в JSON, CSV, заголовке C, Python",
        },
        planned = new[]
        {
            "КИХ по ТЗ (DSPIIR 2.0, этап C)",
            "синтез тракта ПЧД по ТЗ: выбор структуры по методологии диссертации (этап D)",
            "работа с LLM: разбор ТЗ на естественном языке (этап E)",
            "ход выполнения длинных расчетов в клиенте (этап F)",
        },
        notImplemented = new[]
        {
            "Q15, Q31 и float32 как арифметика модели: в AIF есть только double и Q16",
            "решетчатая форма БИХ: нет в AIF",
            "АЧХ многоскоростной цепочки: в AIF нет частотной характеристики MultirateChain",
            "предельные циклы и переполнение в целочисленном SOS: нет в AIF",
            "сборка под ESP32 и STM32: нет тулчейна (ESP-IDF, ядра arduino-cli esp32 и stm32 ставятся только с разрешения владельца)",
            "модуль MicroPython для БИХ-фильтра",
        },
    };

    [AgentTool("dspiir_capabilities", "Что умеет сервер DSPIIR: готовые инструменты, запланированные и не реализованные возможности " +
        "с причинами. Вызывать, если неясно, есть ли нужная функция.")]
    public string Info() => ToolJson.Run(() => Capabilities);
}
