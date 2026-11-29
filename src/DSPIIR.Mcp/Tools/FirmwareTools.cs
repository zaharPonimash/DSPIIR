using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core;
using DSPIIR.Core.Analysis;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Designs;
using DSPIIR.Core.Resampling;
using DSPIIR.Core.Signals;
using DSPIIR.Firmware;
using DSPIIR.Firmware.Tools;

namespace DSPIIR.Mcp.Tools;

/// <summary>Профили плат, генерация кода, сборка и сверка (инструменты 5а, 5в, 6).</summary>
public sealed class FirmwareTools
{
    private const string Board = "Плата: rp2040 (Raspberry Pi Pico), esp32, esp32s3, stm32f4, atmega328p (Arduino Uno) или другой профиль из board_list";
    private const string DesignPath = "Путь к design.json Python-версии srcsynth (тогда нужна sourceRate)";
    private const string Structure = "Структура методологии: ПФ, Ф, ПФM+Ф, ИГФ+К+Ф, ИГФ+К+ПФ, ПФ+ПФ (или pph, farrow, pph_m_farrow, cic_k_farrow, cic_k_pph, pph_pph)";
    private const string Scheme = "Схема этапа 1: polyphase (= ПФ), cic_corrector_farrow (= ИГФ+К+Ф), chain (своя цепочка stages)";
    private const string Src = "F_S, Гц";
    private const string Dst = "F_T, Гц";
    private const string Band = "Полоса сигнала, Гц";
    private const string A = "A, затухание КИХ по Кайзеру, дБ (ПФ, ИГФ+К+ПФ, ПФ+ПФ); по умолчанию 80";
    private const string K = "K, каскадов ИГФ; по умолчанию 4";
    private const string O = "O, коэффициентов корректора (нечетное); по умолчанию 31";
    private const string P = "p, степень полинома Фэрроу: 1, 3, 5; по умолчанию 3";
    private const string M = "M, кратность предварительного повышения (ПФM+Ф); по умолчанию 2";
    private const string L2 = "Длина КИХ перед Фэрроу (ПФM+Ф); по умолчанию 31";
    private const string Stages = "Звенья цепочки для scheme = chain (как в resampler_design)";
    private const string Fs = "Для БИХ: частота дискретизации, Гц";
    private const string Sos = "Для БИХ: звенья [[b0, b1, b2, a0, a1, a2], ...]";
    private const string FirTaps = "Для КИХ: коэффициенты h из fir_design (одно звено fir без изменения частоты, Q16); нужна sampleRate";
    private const string Family = "Для БИХ: тип (butterworth, chebyshev1, chebyshev2, elliptic, bessel)";
    private const string BandType = "Для БИХ: вид полосы (lowpass, highpass, bandpass, bandstop)";
    private const string Pass = "Для БИХ: границы пропускания, Гц";
    private const string Stop = "Для БИХ: границы задерживания, Гц";
    private const string Ripple = "Для БИХ: неравномерность, дБ; по умолчанию 1";
    private const string Atten = "Для БИХ: затухание, дБ; по умолчанию 40";
    private const string Order = "Для БИХ: порядок (0 — по ТЗ)";
    private const string Cutoff = "Для БИХ: частоты среза при заданном порядке, Гц";
    private const string Name = "Имя модуля: латиница, цифры, подчеркивание; по умолчанию dspiir_design";
    private const string Lang = "Язык и среда: c_pico_sdk (Pico SDK), c_arduino (Arduino для любой платы), c_esp_idf (ESP-IDF), c_generic (переносимый C), micropython";
    private const string OutDir = "Папка проекта; по умолчанию рабочая папка DSPIIR\\projects\\<имя>_<язык>";

    [AgentTool("board_list", "Профили плат (частота, ядро, FPU, DSP-инструкции, MAC, разрядность, ОЗУ и флеш, языки, веса модели тактов) и найденные " +
        "на компьютере утилиты сборки и прошивки. Новая плата добавляется файлом boards/<id>.json.")]
    public string Boards() => ToolJson.Run(() => new { boards = BoardCatalog.All(), boardsDirectory = BoardCatalog.Directory, tools = Toolchains.Available() });

    [AgentTool("firmware_estimate", "Оценка схемы на плате без генерации: операции за 1 с по модели стоимости (2.25), такты за 1 с и на выходной отсчет " +
        "по откалиброванным весам профиля, загрузка ядра, предельная частота отсчетов в реальном времени, ОЗУ и флеш. Схема задается одним " +
        "из способов: structure, scheme, designPath или БИХ-фильтр.")]
    public string Estimate(
        [ToolParameter(Board)][Description(Board)] string board,
        [ToolParameter(Structure, Required = false)][Description(Structure)] string? structure = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(DesignPath, Required = false)][Description(DesignPath)] string? designPath = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(Band, Required = false)][Description(Band)] double band = 0,
        [ToolParameter(A, Required = false)][Description(A)] double attenuationDb = 80,
        [ToolParameter(K, Required = false)][Description(K)] int cicStages = 4,
        [ToolParameter(O, Required = false)][Description(O)] int correctorTaps = 31,
        [ToolParameter(P, Required = false)][Description(P)] int farrowOrder = 3,
        [ToolParameter(M, Required = false)][Description(M)] int m = 2,
        [ToolParameter(L2, Required = false)][Description(L2)] int l2 = 31,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(FirTaps, Required = false)][Description(FirTaps)] double[]? firTaps = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(BandType, Required = false)][Description(BandType)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double iirAttenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null) =>
        ToolJson.Run(() =>
        {
            FirmwareDesign d = DesignSource.Resolve(Request(structure, scheme, designPath, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps,
                farrowOrder, m, l2, stages, sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, iirAttenuationDb, order, cutoff, firTaps));
            return new { design = d.Origin, blocks = DesignSource.Summary(d), estimate = DesignModel.Estimate(d, BoardCatalog.Get(board)) };
        });

    [AgentTool("firmware_generate", "Сгенерировать программу для платы: ядро на C в Q16 (64-битные накопители, без переполнения листинга Г.3) " +
        "и вариант с плавающей запятой для сравнения, таблицы коэффициентов, инициализацию и программу замера тактов; для БИХ — звенья Q16 " +
        "(прямая форма I); для MicroPython — модуль и описание схемы. Для схем передискретизации файлы совпадают с Python-версией srcsynth " +
        "побайтно. Возвращает папку, список файлов, тексты файлов (sources: file, syntax, text) и оценку на плате. Схема задается как в firmware_estimate.")]
    public string Generate(
        [ToolParameter(Board)][Description(Board)] string board,
        [ToolParameter(Lang)][Description(Lang)] string language,
        [ToolParameter(Name, Required = false)][Description(Name)] string name = "dspiir_design",
        [ToolParameter(OutDir, Required = false)][Description(OutDir)] string? outputDir = null,
        [ToolParameter(Structure, Required = false)][Description(Structure)] string? structure = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(DesignPath, Required = false)][Description(DesignPath)] string? designPath = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(Band, Required = false)][Description(Band)] double band = 0,
        [ToolParameter(A, Required = false)][Description(A)] double attenuationDb = 80,
        [ToolParameter(K, Required = false)][Description(K)] int cicStages = 4,
        [ToolParameter(O, Required = false)][Description(O)] int correctorTaps = 31,
        [ToolParameter(P, Required = false)][Description(P)] int farrowOrder = 3,
        [ToolParameter(M, Required = false)][Description(M)] int m = 2,
        [ToolParameter(L2, Required = false)][Description(L2)] int l2 = 31,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(FirTaps, Required = false)][Description(FirTaps)] double[]? firTaps = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(BandType, Required = false)][Description(BandType)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double iirAttenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null) =>
        ToolJson.Run(() =>
        {
            BoardProfile b = BoardCatalog.Get(board);
            string lang = language.Trim().ToLowerInvariant();
            if (lang != "c_generic" && !b.Languages.Contains(lang))
            {
                throw new SpecificationException($"Язык {lang} не поддерживается для платы {b.Id}: допустимо {string.Join(", ", b.Languages)} и c_generic.");
            }

            FirmwareDesign d = DesignSource.Resolve(Request(structure, scheme, designPath, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps,
                farrowOrder, m, l2, stages, sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, iirAttenuationDb, order, cutoff, firTaps));
            string dir = Path.GetFullPath(outputDir ?? Path.Combine(ToolSettings.Load().Work, "projects", $"{name}_{lang}"));
            if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any() && outputDir == null)
            {
                Directory.Delete(dir, true);
            }

            IReadOnlyList<string> files = FirmwareGenerator.Generate(d, name, lang, dir);
            var sources = files.Select(f => new { file = f, syntax = Syntax(f), text = ReadSource(Path.Combine(dir, f)) });
            return new { outputDir = dir, name, language = lang, board = b.Id, design = d.Origin, blocks = DesignSource.Summary(d), files, sources, estimate = DesignModel.Estimate(d, b) };
        });

    /// <summary>Вид текста для подсветки в клиенте.</summary>
    private static string Syntax(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".c" or ".h" or ".ino" or ".cpp" => "c",
        ".py" => "python",
        ".json" => "json",
        _ => Path.GetFileName(file) == "CMakeLists.txt" ? "cmake" : "text",
    };

    /// <summary>Текст файла для показа; большие таблицы обрезаются (полный файл в папке проекта).</summary>
    private static string ReadSource(string path)
    {
        const int Limit = 400_000;
        string text = File.ReadAllText(path);
        return text.Length <= Limit ? text : text[..Limit] + $"\n/* ... файл обрезан для показа: {text.Length} знаков, полностью в {path} */\n";
    }

    private const string ProjectDir = "Папка проекта из firmware_generate";
    private const string Ram = "Разместить таблицы коэффициентов в ОЗУ (-DRS_COEF_STORAGE=): на RP2040 таблицы больше 16 КБ во флеш-памяти работают медленнее из-за кеша XIP";

    [AgentTool("firmware_build", "Собрать сгенерированный проект имеющимся тулчейном: c_arduino — arduino-cli для платы профиля (RP2040, ATmega; ESP32 и " +
        "STM32 — если установлено ядро), c_generic — компилятор C на компьютере (MSVC), micropython — проверка синтаксиса CPython. Возвращает успех, " +
        "занятые флеш и ОЗУ по отчету компоновщика, команду и журнал; если тулчейна нет, понятную подсказку, что поставить.")]
    public string Build(
        [ToolParameter(ProjectDir)][Description(ProjectDir)] string outputDir,
        [ToolParameter(Name)][Description(Name)] string name,
        [ToolParameter(Lang)][Description(Lang)] string language,
        [ToolParameter(Board)][Description(Board)] string board,
        [ToolParameter(Ram, Required = false)][Description(Ram)] bool coefficientsInRam = false) =>
        ToolJson.Run(() =>
        {
            if (!Directory.Exists(outputDir))
            {
                throw new SpecificationException($"Папка проекта не найдена: {outputDir}. Сначала вызовите firmware_generate.");
            }

            return Toolchains.Build(outputDir, name, language, BoardCatalog.Get(board), coefficientsInRam);
        });

    private const string Signal = "Тестовый сигнал: wide (Ш), narrow (У) или свои tones; амплитуда 0,18 на тон";
    private const string Tones = "Свои тоны, Гц";
    private const string Dur = "Длительность, с; по умолчанию 0,1";

    [AgentTool("firmware_verify_host", "Побитная сверка кода C с целочисленной моделью DSPIIR на компьютере: схема генерируется, собирается MSVC с обвязкой, " +
        "обрабатывает тестовый сигнал в Q16 блоками по 64 отсчета; выход сравнивается с моделью AIF той же схемы. Возвращает признак побитного совпадения, " +
        "число сравненных отсчетов и при расхождении первую расходящуюся выборку со значениями C и модели. Схема задается как в firmware_estimate.")]
    public string VerifyHost(
        [ToolParameter(Name, Required = false)][Description(Name)] string name = "dspiir_design",
        [ToolParameter(Signal, Required = false)][Description(Signal)] string signal = "wide",
        [ToolParameter(Tones, Required = false)][Description(Tones)] double[]? tones = null,
        [ToolParameter(Dur, Required = false)][Description(Dur)] double duration = 0.1,
        [ToolParameter(Structure, Required = false)][Description(Structure)] string? structure = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(DesignPath, Required = false)][Description(DesignPath)] string? designPath = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(Band, Required = false)][Description(Band)] double band = 0,
        [ToolParameter(A, Required = false)][Description(A)] double attenuationDb = 80,
        [ToolParameter(K, Required = false)][Description(K)] int cicStages = 4,
        [ToolParameter(O, Required = false)][Description(O)] int correctorTaps = 31,
        [ToolParameter(P, Required = false)][Description(P)] int farrowOrder = 3,
        [ToolParameter(M, Required = false)][Description(M)] int m = 2,
        [ToolParameter(L2, Required = false)][Description(L2)] int l2 = 31,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(FirTaps, Required = false)][Description(FirTaps)] double[]? firTaps = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(BandType, Required = false)][Description(BandType)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double iirAttenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null) =>
        ToolJson.Run(() =>
        {
            FirmwareDesign d = DesignSource.Resolve(Request(structure, scheme, designPath, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps,
                farrowOrder, m, l2, stages, sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, iirAttenuationDb, order, cutoff, firTaps));
            ToneSignal s = TestSignals.Resolve(signal, tones, null, null);
            int[] x = [.. s.Sample(d.SourceRate, duration).Select(v => (int)Math.Round(v * 65536.0))];
            return new { design = d.Origin, inputSamples = x.Length, result = Toolchains.VerifyOnHost(d, name, x) };
        });

    [AgentTool("board_detect", "Что подключено к компьютеру: последовательные порты с описанием и VID:PID USB (Raspberry Pi Pico — 2E8A), диск загрузчика " +
        "RP2040 (режим BOOTSEL) и порты, с которыми владелец разрешил работать (allowedPorts в settings.json).")]
    public string Detect() => ToolJson.Run(BoardRunner.Detect);

    private const string Port = "Порт платы (например COM8); должен быть в allowedPorts settings.json. Не задан — запись копированием UF2 на диск загрузчика " +
        "и чтение с первого разрешенного порта";
    private const string Passes = "Проходов замера по 0,5 с (первый отбрасывается); по умолчанию 4";

    [AgentTool("board_run", "Запуск на плате (отладка, этап 3а): схема генерируется (c_arduino) с программой замера DSPIIR, собирается arduino-cli, " +
        "записывается на плату через разрешенный порт или копированием UF2 на диск загрузчика, с порта читаются строки результата. Возвращает такты " +
        "на выходной отсчет на плате (целочисленный вариант и с плавающей запятой), такты по модели и отличие модели от платы, а также " +
        "побитную проверку: контрольная сумма FNV-1a выхода платы на известном входе (64 блока по 64 отсчета) сравнивается с той же суммой " +
        "по модели DSPIIR. Работает только с портами из allowedPorts. Схема задается как в firmware_estimate.")]
    public string RunOnBoard(
        [ToolParameter(Board)][Description(Board)] string board,
        [ToolParameter(Port, Required = false)][Description(Port)] string? port = null,
        [ToolParameter(Name, Required = false)][Description(Name)] string name = "dspiir_design",
        [ToolParameter(Passes, Required = false)][Description(Passes)] int passes = 4,
        [ToolParameter(Structure, Required = false)][Description(Structure)] string? structure = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(DesignPath, Required = false)][Description(DesignPath)] string? designPath = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(Band, Required = false)][Description(Band)] double band = 0,
        [ToolParameter(A, Required = false)][Description(A)] double attenuationDb = 80,
        [ToolParameter(K, Required = false)][Description(K)] int cicStages = 4,
        [ToolParameter(O, Required = false)][Description(O)] int correctorTaps = 31,
        [ToolParameter(P, Required = false)][Description(P)] int farrowOrder = 3,
        [ToolParameter(M, Required = false)][Description(M)] int m = 2,
        [ToolParameter(L2, Required = false)][Description(L2)] int l2 = 31,
        [ToolParameter(Stages, Required = false)][Description(Stages)] ChainStage[]? stages = null,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(FirTaps, Required = false)][Description(FirTaps)] double[]? firTaps = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(BandType, Required = false)][Description(BandType)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double iirAttenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null) =>
        ToolJson.Run(() =>
        {
            FirmwareDesign d = DesignSource.Resolve(Request(structure, scheme, designPath, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps,
                farrowOrder, m, l2, stages, sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, iirAttenuationDb, order, cutoff, firTaps));
            return new { design = d.Origin, blocks = DesignSource.Summary(d), result = BoardRunner.Run(d, name, BoardCatalog.Get(board), port, Math.Max(2, passes)) };
        });

    private const string Format = "Формат: json, csv, c (заголовок), python";
    private const string FilePath = "Путь для записи (необязательно); текст возвращается в любом случае";

    [AgentTool("coefficients_export", "Выгрузить коэффициенты: для БИХ — звенья SOS, передаточная функция b/a, нули и полюсы и Q16 (b0 b1 b2 a1 a2); " +
        "для схемы передискретизации — таблицы Q16 звеньев. Форматы json, csv, заголовок C, Python. Схема задается как в firmware_estimate.")]
    public string Export(
        [ToolParameter(Format)][Description(Format)] string format,
        [ToolParameter(Name, Required = false)][Description(Name)] string name = "dspiir_design",
        [ToolParameter(FilePath, Required = false)][Description(FilePath)] string? path = null,
        [ToolParameter(Structure, Required = false)][Description(Structure)] string? structure = null,
        [ToolParameter(Scheme, Required = false)][Description(Scheme)] string? scheme = null,
        [ToolParameter(DesignPath, Required = false)][Description(DesignPath)] string? designPath = null,
        [ToolParameter(Src, Required = false)][Description(Src)] int sourceRate = 0,
        [ToolParameter(Dst, Required = false)][Description(Dst)] int targetRate = 0,
        [ToolParameter(Band, Required = false)][Description(Band)] double band = 0,
        [ToolParameter(A, Required = false)][Description(A)] double attenuationDb = 80,
        [ToolParameter(K, Required = false)][Description(K)] int cicStages = 4,
        [ToolParameter(O, Required = false)][Description(O)] int correctorTaps = 31,
        [ToolParameter(P, Required = false)][Description(P)] int farrowOrder = 3,
        [ToolParameter(Fs, Required = false)][Description(Fs)] double sampleRate = 0,
        [ToolParameter(Sos, Required = false)][Description(Sos)] double[][]? sos = null,
        [ToolParameter(FirTaps, Required = false)][Description(FirTaps)] double[]? firTaps = null,
        [ToolParameter(Family, Required = false)][Description(Family)] string? family = null,
        [ToolParameter(BandType, Required = false)][Description(BandType)] string? bandType = null,
        [ToolParameter(Pass, Required = false)][Description(Pass)] double[]? passEdges = null,
        [ToolParameter(Stop, Required = false)][Description(Stop)] double[]? stopEdges = null,
        [ToolParameter(Ripple, Required = false)][Description(Ripple)] double rippleDb = 1,
        [ToolParameter(Atten, Required = false)][Description(Atten)] double iirAttenuationDb = 40,
        [ToolParameter(Order, Required = false)][Description(Order)] int order = 0,
        [ToolParameter(Cutoff, Required = false)][Description(Cutoff)] double[]? cutoff = null) =>
        ToolJson.Run(() => CoefficientExport.Export(Request(structure, scheme, designPath, sourceRate, targetRate, band, attenuationDb, cicStages, correctorTaps,
            farrowOrder, 2, 31, null, sampleRate, sos, family, bandType, passEdges, stopEdges, rippleDb, iirAttenuationDb, order, cutoff, null), format, name, path));

    private static DesignRequest Request(string? structure, string? scheme, string? designPath, int sourceRate, int targetRate, double band, double a,
        int k, int o, int p, int m, int l2, ChainStage[]? stages, double sampleRate, double[][]? sos, string? family, string? bandType, double[]? pass,
        double[]? stop, double ripple, double atten, int order, double[]? cutoff, double[]? firTaps)
    {
        bool iir = sos is { Length: > 0 } || family != null;
        FilterInput? f = firTaps is { Length: > 0 }
            ? new FilterInput(sampleRate, B: firTaps, A: [1.0])
            : iir ? new FilterInput(sampleRate, sos, family, bandType, pass, stop, ripple, atten, order, cutoff) : null;
        return new DesignRequest(designPath, structure, scheme, sourceRate, targetRate, band, a, k, o, p, m, l2, stages, f);
    }
}
