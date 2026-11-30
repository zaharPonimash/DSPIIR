using AI.LLM.Agents.MCP;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using DSPIIR.Mcp;
using DSPIIR.Mcp.Plots;
using DSPIIR.Mcp.Tools;
using ModelContextProtocol.Server;

// DSPIIR: MCP-сервер синтеза, анализа и генерации кода фильтров.
// Запуск: dspiir-mcp            — транспорт stdio (Claude Desktop, Claude Code);
//         dspiir-mcp --http URL — HTTP (по умолчанию http://127.0.0.1:5310), конечная точка /mcp.
const string Instructions =
    "DSPIIR рассчитывает фильтры и системы передискретизации детерминированными процедурами AIFramework. " +
    "Не рассчитывай коэффициенты и параметры сам: вызывай инструменты и пересказывай их ответ. " +
    "Частоты во всех инструментах в герцах (44,1 кГц = 44100). Если инструмент вернул ошибку ТЗ, объясни ее пользователю " +
    "и спроси, как поступить, не меняя требования самостоятельно. dspiir_capabilities перечисляет, что готово.";

object[] tools = [new InfoTools(), new ResamplingTools(), new SynthesisTools(), new IirTools(), new FirTools(), new AnalysisTools(), new FileTools(), new FirmwareTools(), new BoardTools(), new AssistantTools()];
var serverInfo = new Implementation { Name = "dspiir", Version = "2.0.0" };

// Инструменты AIF; к ответам инструментов анализа и моделирования добавляются графики PNG (блоки image MCP)
McpServerTool[] mcpTools = [.. McpToolBridge.CreateMcpTools(tools).Select(t => ServerPlots.Tools.Contains(t.ProtocolTool.Name) ? new PlotTool(t) : t).Select(t => new StatusTool(t))];

int http = Array.IndexOf(args, "--http");
if (http >= 0)
{
    string url = http + 1 < args.Length ? args[http + 1] : "http://127.0.0.1:5310";
    WebApplicationBuilder web = WebApplication.CreateBuilder();
    web.Logging.SetMinimumLevel(LogLevel.Warning);
    web.Services
        .AddMcpServer(o => { o.ServerInfo = serverInfo; o.ServerInstructions = Instructions; })
        .WithHttpTransport()
        .WithTools(mcpTools);
    WebApplication app = web.Build();
    app.MapMcp("/mcp");
    app.Urls.Add(url);
    await app.RunAsync();
    return;
}

// stdout занят протоколом: журнал только в stderr, appsettings не читается (как в Tools/Atlas AIF).
HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(settings: null);
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services
    .AddMcpServer(o => { o.ServerInfo = serverInfo; o.ServerInstructions = Instructions; })
    .WithStdioServerTransport()
    .WithTools(mcpTools);
await builder.Build().RunAsync();
