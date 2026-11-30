using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace DSPIIR.Desktop;

/// <summary>
/// Подключение клиента к серверу DSPIIR по MCP (stdio). Все расчеты выполняет сервер; клиент только
/// передает параметры инструмента и показывает ответ.
/// </summary>
public sealed class McpConnection : IAsyncDisposable
{
    private McpClient? _client;

    /// <summary>Событие журнала: имя инструмента, аргументы и итог вызова.</summary>
    public event Action<string>? Log;

    /// <summary>Статус долгого вызова от сервера (notifications/progress): имя инструмента и текст шага.</summary>
    public event Action<string, string>? Status;

    /// <summary>Вызов окончен (для возврата строки состояния).</summary>
    public event Action<string>? Done;

    public IReadOnlyList<McpClientTool> Tools { get; private set; } = [];

    public string ServerDescription { get; private set; } = string.Empty;

    /// <summary>
    /// Путь к серверу: переменная DSPIIR_MCP_DLL; иначе папка mcp рядом с клиентом (туда сервер кладет сборка);
    /// иначе сборка dspiir-mcp той же конфигурации в решении.
    /// </summary>
    public static string ServerDll()
    {
        string? env = Environment.GetEnvironmentVariable("DSPIIR_MCP_DLL");
        if (!string.IsNullOrEmpty(env))
        {
            return env;
        }

        string near = Path.Combine(AppContext.BaseDirectory, "mcp", "dspiir-mcp.dll");
        if (File.Exists(near))
        {
            return near;
        }

        var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string config = tfm.Parent!.Name;
        string src = tfm.Parent!.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(src, "DSPIIR.Mcp", "bin", config, tfm.Name, "dspiir-mcp.dll");
    }

    public async Task ConnectAsync()
    {
        string dll = ServerDll();
        if (!File.Exists(dll))
        {
            throw new FileNotFoundException($"Сервер DSPIIR не найден: {dll}. Соберите решение или задайте DSPIIR_MCP_DLL.");
        }

        // dspiir-mcp.exe рядом со сборкой запускается напрямую; иначе через dotnet
        string exe = Path.ChangeExtension(dll, ".exe");
        bool direct = OperatingSystem.IsWindows() && File.Exists(exe);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "dspiir", Command = direct ? exe : "dotnet", Arguments = direct ? [] : [dll], WorkingDirectory = Path.GetDirectoryName(dll),
        });
        _client = await McpClient.CreateAsync(transport);
        Tools = [.. await _client.ListToolsAsync()];
        ServerDescription = $"{_client.ServerInfo.Name} {_client.ServerInfo.Version}, stdio, инструментов: {Tools.Count}";
        Log?.Invoke($"подключено: {ServerDescription}");
    }

    /// <summary>
    /// Вызов инструмента MCP. Ошибка ТЗ приходит текстом с признаком isError. Клиент передает progressToken, и сервер присылает
    /// шаги долгой операции (синтез, сборка, запись на плату, замер, ассистент) — событие <see cref="Status"/> и onStatus.
    /// </summary>
    public async Task<(bool IsError, string Text)> CallAsync(string tool, Dictionary<string, object?> args, Action<string>? onStatus = null)
    {
        if (_client == null)
        {
            return (true, "Нет подключения к серверу.");
        }

        // Ключ модели в журнал не пишется
        var shown = args.ToDictionary(a => a.Key, a => a.Key.Contains("key", StringComparison.OrdinalIgnoreCase) && a.Key != "keyVariable" && a.Value is string { Length: > 0 } ? "•••" : a.Value);
        Log?.Invoke($"tools/call {tool} {JsonSerializer.Serialize(shown)}");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var progress = new StatusProgress(m =>
        {
            Log?.Invoke($"  статус: {m}");
            Status?.Invoke(tool, m);
            onStatus?.Invoke(m);
        });
        CallToolResult r;
        try
        {
            r = await _client.CallToolAsync(tool, args, progress);
        }
        finally
        {
            Done?.Invoke(tool);
        }

        string text = string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Log?.Invoke($"  ответ за {watch.ElapsedMilliseconds} мс, {(r.IsError == true ? "ошибка: " + text : text.Length + " символов JSON")}");
        return (r.IsError == true, text);
    }

    /// <summary>
    /// Статусы по номеру шага: клиент MCP обрабатывает уведомления параллельно, и шаг 3 может прийти раньше шага 2. Показывается
    /// только шаг новее уже показанного — строка состояния не откатывается назад.
    /// </summary>
    private sealed class StatusProgress(Action<string> report) : IProgress<ProgressNotificationValue>
    {
        private readonly object _gate = new();
        private float _shown;

        public void Report(ProgressNotificationValue value)
        {
            lock (_gate)
            {
                if (value.Progress <= _shown || string.IsNullOrEmpty(value.Message))
                {
                    return;
                }

                _shown = value.Progress;
                report(value.Message);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client != null)
        {
            await _client.DisposeAsync();
        }
    }
}
