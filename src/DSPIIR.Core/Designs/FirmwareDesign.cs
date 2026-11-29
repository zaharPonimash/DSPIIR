using System.Text.Json.Serialization;

namespace DSPIIR.Core.Designs;

/// <summary>
/// Звено схемы для генератора кода, в формате design.json Python-версии srcsynth (целые Q16).
/// type: cic_dec (R, K), cic_int (R, K), fir (P, Q, h), farrow (p, nodes, C, inc, hist, d2, d3), sos (sos: строки b0 b1 b2 a1 a2).
/// </summary>
public sealed class FirmwareBlock
{
    [JsonPropertyName("type")] public string Type { get; init; } = string.Empty;
    [JsonPropertyName("R")] public int? R { get; init; }
    [JsonPropertyName("K")] public int? K { get; init; }
    [JsonPropertyName("P")] public int? P { get; init; }
    [JsonPropertyName("Q")] public int? Q { get; init; }
    [JsonPropertyName("h")] public long[]? H { get; init; }
    [JsonPropertyName("p")] public int? Order { get; init; }
    [JsonPropertyName("nodes")] public int[]? Nodes { get; init; }
    [JsonPropertyName("C")] public long[][]? C { get; init; }
    [JsonPropertyName("inc")] public long? Inc { get; init; }
    [JsonPropertyName("hist")] public int? Hist { get; init; }
    [JsonPropertyName("d2")] public long? D2 { get; init; }
    [JsonPropertyName("d3")] public long? D3 { get; init; }

    /// <summary>Звенья БИХ в Q16: [b0, b1, b2, a1, a2] (a0 = 1).</summary>
    [JsonPropertyName("sos")] public long[][]? Sos { get; init; }
}

/// <summary>Схема для генератора кода: звенья и частота входа.</summary>
public sealed class FirmwareDesign
{
    [JsonPropertyName("blocks")] public List<FirmwareBlock> Blocks { get; init; } = [];

    /// <summary>Частота на входе, Гц (в design.json Python-версии ее нет; нужна для оценки затрат).</summary>
    [JsonIgnore] public double SourceRate { get; init; }

    /// <summary>Откуда схема: структура и параметры.</summary>
    [JsonIgnore] public string Origin { get; init; } = string.Empty;
}
