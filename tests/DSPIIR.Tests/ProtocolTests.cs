using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ModelContextProtocol.Client;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>Описания инструментов, понятные ошибки и транспорт HTTP.</summary>
[Collection(McpCollection.Name)]
public sealed class ProtocolTests(McpServer server)
{
    [Fact]
    public async Task EveryToolAndParameter_HasDescription()
    {
        IList<McpClientTool> tools = await server.Client.ListToolsAsync();
        Assert.Contains(tools, t => t.Name == "resampler_simulate");
        Assert.Contains(tools, t => t.Name == "iir_design");
        foreach (McpClientTool t in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description), $"{t.Name}: нет описания");
            if (t.JsonSchema.TryGetProperty("properties", out JsonElement props))
            {
                foreach (JsonProperty p in props.EnumerateObject())
                {
                    Assert.True(p.Value.TryGetProperty("description", out JsonElement d) && d.GetString()!.Length > 5,
                        $"{t.Name}.{p.Name}: нет описания параметра");
                }
            }
        }
    }

    [Theory]
    [InlineData("resampler_design", "Неизвестная схема «fast»")]
    [InlineData("resampler_simulate", "Полоса сигнала 30000 Гц должна быть больше нуля и меньше половины меньшей частоты")]
    public async Task WrongResamplerSpec_ReturnsReadableError(string tool, string expected)
    {
        object args = expected.StartsWith("Неизвестная")
            ? new { scheme = "fast", sourceRate = 48000, targetRate = 44100, band = 20000 }
            : new { scheme = "polyphase", sourceRate = 48000, targetRate = 44100, band = 30000 };
        (bool isError, string text) = await server.Call(tool, args);
        Assert.True(isError);
        Assert.Contains(expected, text);
    }

    [Fact]
    public async Task HttpTransport_ServesSameTools()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            port = ((IPEndPoint)l.LocalEndpoint).Port;
        }

        string url = $"http://127.0.0.1:{port}";
        using var process = Process.Start(new ProcessStartInfo("dotnet", $"\"{McpServer.ServerDll}\" --http {url}")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        })!;
        try
        {
            McpClient? client = null;
            for (int attempt = 0; attempt < 50 && client == null; attempt++)
            {
                try
                {
                    client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(url + "/mcp") }));
                }
                catch (Exception) when (attempt < 49)
                {
                    await Task.Delay(200);
                }
            }

            await using (client!)
            {
                (bool isError, string text) = await McpServer.Call(client!, "iir_order", new
                {
                    bandType = "lowpass", sampleRate = 600.0, passEdges = new[] { 45.0 }, stopEdges = new[] { 55.0 }, rippleDb = 1.0, attenuationDb = 40.0,
                });
                Assert.False(isError, text);
                Assert.Contains("\"elliptic\"", text);
            }
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }
}
