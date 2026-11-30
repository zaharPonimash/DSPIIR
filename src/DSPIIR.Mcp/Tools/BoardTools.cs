using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Designs;
using DSPIIR.Core.Resampling;
using DSPIIR.Firmware.Tools;
using static DSPIIR.Mcp.Tools.FirmwareTools;

namespace DSPIIR.Mcp.Tools;

/// <summary>
/// Работа с подключенной платой (этап 3а): порты и запуск программы на плате. Отдельно от FirmwareTools, чтобы ассистент
/// (assistant_ask) не мог сам записывать программы на плату: эти инструменты вызывает только человек из клиента.
/// </summary>
public sealed class BoardTools
{
    [AgentTool("board_detect", "Что подключено к компьютеру: последовательные порты с описанием и VID:PID USB (Raspberry Pi Pico — 2E8A), диск загрузчика " +
        "RP2040 (режим BOOTSEL) и порты, с которыми владелец разрешил работать (allowedPorts в settings.json).")]
    public string Detect() => ToolJson.Run(BoardRunner.Detect);

    internal const string Port = "Порт платы (например COM8); должен быть в allowedPorts settings.json. Не задан — запись копированием UF2 на диск загрузчика " +
        "и чтение с первого разрешенного порта";
    internal const string Passes = "Проходов замера по 0,5 с (первый отбрасывается); по умолчанию 4";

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

}
