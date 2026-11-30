using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace DSPIIR.Tests;

/// <summary>
/// Сервер DSPIIR как отдельный процесс (stdio): тесты идут через протокол MCP, как у настоящего клиента.
/// </summary>
public sealed class McpServer : IAsyncLifetime
{
    public McpClient Client { get; private set; } = null!;

    /// <summary>Путь к dspiir-mcp.dll той же конфигурации, что и тесты.</summary>
    public static string ServerDll
    {
        get
        {
            var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            string config = tfm.Parent!.Name;
            string root = tfm.Parent!.Parent!.Parent!.Parent!.Parent!.FullName;
            string dll = Path.Combine(root, "src", "DSPIIR.Mcp", "bin", config, tfm.Name, "dspiir-mcp.dll");
            return File.Exists(dll) ? dll : throw new FileNotFoundException("Сервер не собран", dll);
        }
    }

    /// <summary>Файл настроек ассистента тестового сервера (настройки пользователя не трогаются).</summary>
    public static string LlmSettingsPath { get; } = Path.Combine(Path.GetTempPath(), "dspiir-test", "llm-settings.json");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LlmSettingsPath)!);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "dspiir",
            Command = "dotnet",
            Arguments = [ServerDll],
            EnvironmentVariables = new Dictionary<string, string?> { ["DSPIIR_LLM_SETTINGS"] = LlmSettingsPath },
        });
        Client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync() => await Client.DisposeAsync();

    /// <summary>Вызов инструмента: признак ошибки и текст ответа.</summary>
    public static async Task<(bool IsError, string Text)> Call(McpClient client, string tool, object args)
    {
        Dictionary<string, object?> map = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        CallToolResult r = await client.CallToolAsync(tool, map);
        string text = string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return (r.IsError == true, text);
    }

    public Task<(bool IsError, string Text)> Call(string tool, object args) => Call(Client, tool, args);

    /// <summary>Полный ответ инструмента со всеми блоками (текст, изображения).</summary>
    public async Task<CallToolResult> Raw(string tool, object args)
    {
        Dictionary<string, object?> map = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        return await Client.CallToolAsync(tool, map);
    }

    /// <summary>Вызов, который должен быть успешным; ответ разбирается как JSON.</summary>
    public async Task<JsonElement> Ok(string tool, object args)
    {
        (bool isError, string text) = await Call(tool, args);
        Assert.False(isError, $"{tool}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}

[CollectionDefinition(Name)]
public sealed class McpCollection : ICollectionFixture<McpServer>
{
    public const string Name = "mcp";
}
