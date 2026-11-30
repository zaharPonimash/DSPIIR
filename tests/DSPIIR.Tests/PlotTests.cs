using System.Buffers.Binary;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Графики в ответах MCP: инструменты анализа и моделирования после прежнего текста (JSON) возвращают блоки image (PNG, base64),
/// нарисованные на сервере; plots = false — только текст.
/// </summary>
[Collection(McpCollection.Name)]
public sealed class PlotTests(McpServer server, ITestOutputHelper output)
{
    private static readonly object Lowpass = new
    {
        sampleRate = 600.0, family = "elliptic", bandType = "lowpass", passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 }, rippleDb = 1.0, attenuationDb = 40.0,
    };

    public static TheoryData<string, string, int> Cases() => new()
    {
        { "filter_analyze", JsonSerializer.Serialize(Lowpass), 4 },
        { "filter_quantize", JsonSerializer.Serialize(Lowpass), 2 },
        { "iir_design", JsonSerializer.Serialize(Lowpass), 1 },
        { "fir_design", """{"bandType":"lowpass","sampleRate":48000,"passEdges":[4000],"stopEdges":[6000],"rippleDb":0.1,"attenuationDb":60}""", 2 },
        { "signal_simulate", """{"scheme":"cic_corrector_farrow","sourceRate":384000,"targetRate":44100,"band":20000,"signal":"wide","duration":0.1}""", 3 },
        { "resampler_design", """{"scheme":"cic_corrector_farrow","sourceRate":384000,"targetRate":44100,"band":20000}""", 1 },
        { "resampler_synthesize", """{"sourceRate":384000,"targetRate":44100,"band":4000,"snrDb":60,"board":"rp2040"}""", 2 },
        { "firmware_estimate", """{"board":"rp2040","scheme":"cic_corrector_farrow","sourceRate":384000,"targetRate":44100,"band":20000}""", 1 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Tool_ReturnsTextThenPng(string tool, string args, int images)
    {
        object a = JsonSerializer.Deserialize<Dictionary<string, object?>>(args)!;
        CallToolResult r = await server.Raw(tool, a);
        Assert.NotEqual(true, r.IsError);
        TextContentBlock text = Assert.IsType<TextContentBlock>(r.Content[0]);
        using (JsonDocument.Parse(text.Text))
        {
        }

        ImageContentBlock[] png = [.. r.Content.OfType<ImageContentBlock>()];
        Assert.Equal(images, png.Length);
        foreach (ImageContentBlock img in png)
        {
            Assert.Equal("image/png", img.MimeType);
            byte[] b = img.DecodedData.ToArray();
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, b[..8]);
            int w = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(16, 4)), h = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(20, 4));
            output.WriteLine($"{tool}: PNG {w}x{h}, {b.Length} байт");
            Assert.InRange(w, 400, 1200);
            Assert.InRange(h, 150, 800);
        }
    }

    [Fact]
    public async Task PlotsFalse_OnlyText()
    {
        var a = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(Lowpass))!;
        a["plots"] = false;
        CallToolResult r = await server.Raw("filter_analyze", a);
        Assert.Single(r.Content);
        Assert.IsType<TextContentBlock>(r.Content[0]);
    }

    [Fact]
    public async Task Schema_HasPlotsParameter()
    {
        IList<ModelContextProtocol.Client.McpClientTool> tools = await server.Client.ListToolsAsync();
        Assert.Contains("plots", tools.First(t => t.Name == "filter_analyze").JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain("plots", tools.First(t => t.Name == "iir_order").JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
    }
}
