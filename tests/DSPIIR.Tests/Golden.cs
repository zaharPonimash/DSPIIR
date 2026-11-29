using System.Text.Json;

namespace DSPIIR.Tests;

/// <summary>Эталоны из tools/export_golden.py: compare.json, motion.json диссертации и scipy.signal.</summary>
internal static class Golden
{
    private static readonly Lazy<JsonElement> Data = new(() =>
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Golden", "golden.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    });

    public static JsonElement Root => Data.Value;

    public static double[] Doubles(this JsonElement e) => [.. e.EnumerateArray().Select(v => v.GetDouble())];

    public static double[][] Matrix(this JsonElement e) => [.. e.EnumerateArray().Select(r => r.Doubles())];

    public static double Num(this JsonElement e, string name) => e.GetProperty(name).GetDouble();
}
