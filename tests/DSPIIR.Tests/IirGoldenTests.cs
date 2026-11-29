using System.Text.Json;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>БИХ через вызовы MCP против scipy.signal (buttord … ellipord, butter … bessel, output='sos').</summary>
[Collection(McpCollection.Name)]
public sealed class IirGoldenTests(McpServer server)
{
    public static TheoryData<int> SpecIndices() => Indices("iir_spec");

    public static TheoryData<int> OrderIndices() => Indices("iir_order");

    private static TheoryData<int> Indices(string key)
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Golden.Root.GetProperty(key).GetArrayLength(); i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SpecIndices))]
    public async Task DesignBySpec_MatchesScipy(int index)
    {
        JsonElement g = Golden.Root.GetProperty("iir_spec")[index];
        JsonElement s = g.GetProperty("spec");
        JsonElement r = await server.Ok("iir_design", new
        {
            family = g.GetProperty("family").GetString(), bandType = s.GetProperty("btype").GetString(), sampleRate = s.Num("fs"),
            passEdges = s.GetProperty("wp").Doubles(), stopEdges = s.GetProperty("ws").Doubles(), rippleDb = s.Num("rp"), attenuationDb = s.Num("rs"),
        });

        Assert.Equal(g.GetProperty("order").GetInt32(), r.GetProperty("order").GetInt32());
        AssertSos(g.GetProperty("sos").Matrix(), r.GetProperty("sos").Matrix(), 1e-9);
        Assert.True(r.GetProperty("stable").GetBoolean());
        Assert.True(r.GetProperty("check").GetProperty("satisfied").GetBoolean());
    }

    [Theory]
    [MemberData(nameof(OrderIndices))]
    public async Task DesignByOrder_MatchesScipy(int index)
    {
        JsonElement g = Golden.Root.GetProperty("iir_order")[index];
        JsonElement r = await server.Ok("iir_design", new
        {
            family = g.GetProperty("family").GetString(), bandType = g.GetProperty("btype").GetString(), sampleRate = g.Num("fs"),
            order = g.GetProperty("order").GetInt32(), cutoff = g.GetProperty("wn").Doubles(),
            rippleDb = g.TryGetProperty("rp", out JsonElement rp) ? rp.GetDouble() : 1.0,
            attenuationDb = g.TryGetProperty("rs", out JsonElement rs) ? rs.GetDouble() : 40.0,
        });
        AssertSos(g.GetProperty("sos").Matrix(), r.GetProperty("sos").Matrix(), 1e-9);
    }

    [Fact]
    public async Task Order_ForLiveCheckSpec_MatchesScipy()
    {
        JsonElement r = await server.Ok("iir_order", new
        {
            bandType = "lowpass", sampleRate = 600.0, passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 }, rippleDb = 1.0, attenuationDb = 40.0,
        });
        var rows = r.EnumerateArray().ToDictionary(x => x.GetProperty("family").GetString()!);
        Assert.Equal(26, rows["butterworth"].GetProperty("order").GetInt32());
        Assert.Equal(9, rows["chebyshev1"].GetProperty("order").GetInt32());
        Assert.Equal(9, rows["chebyshev2"].GetProperty("order").GetInt32());
        Assert.Equal(5, rows["elliptic"].GetProperty("order").GetInt32());

        // Переход 45–55 Гц для Бесселя слишком крутой: строка содержит причину, а не порядок.
        Assert.Equal(JsonValueKind.Null, rows["bessel"].GetProperty("order").ValueKind);
        Assert.Contains("Бессел", rows["bessel"].GetProperty("error").GetString());
    }

    [Fact]
    public async Task WrongSpec_ReturnsReadableError()
    {
        (bool isError, string text) = await server.Call("iir_design", new
        {
            family = "elliptic", bandType = "lowpass", sampleRate = 600.0, passEdges = new[] { 55.0 }, stopEdges = new[] { 45.0 }, rippleDb = 1.0, attenuationDb = 40.0,
        });
        Assert.True(isError);
        Assert.Contains("граница пропускания 55 Гц должна быть ниже границы задерживания 45 Гц", text);
    }

    [Fact]
    public async Task Biquad_IsStableSingleSection()
    {
        JsonElement r = await server.Ok("biquad_design", new { kind = "lowpass", sampleRate = 48000.0, frequency = 1000.0 });
        Assert.Equal(1, r.GetProperty("sectionCount").GetInt32());
        Assert.True(r.GetProperty("stable").GetBoolean());
    }

    private static void AssertSos(double[][] expected, double[][] actual, double tol)
    {
        Assert.Equal(expected.Length, actual.Length);
        double worst = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            for (int j = 0; j < 6; j++)
            {
                worst = Math.Max(worst, Math.Abs(expected[i][j] - actual[i][j]) / Math.Max(1, Math.Abs(expected[i][j])));
            }
        }

        Assert.True(worst < tol, $"наибольшее отклонение {worst:E2}");
    }
}
