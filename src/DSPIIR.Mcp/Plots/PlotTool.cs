using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DSPIIR.Mcp.Plots;

/// <summary>
/// Инструмент с графиками: тот же инструмент DSPIIR, но после текстового ответа (JSON, как раньше) добавляются стандартные блоки
/// MCP ImageContentBlock (PNG, base64) — графики, нарисованные на сервере по этому же ответу. Параметр plots (по умолчанию true)
/// добавлен в схему; plots = false — только текст. Клиенты без картинок получают прежний текст первым блоком.
/// </summary>
public sealed class PlotTool : DelegatingMcpServerTool
{
    private readonly Tool _protocolTool;

    public PlotTool(McpServerTool inner) : base(inner)
    {
        Tool t = inner.ProtocolTool;
        JsonObject schema = JsonNode.Parse(t.InputSchema.GetRawText())!.AsObject();
        if (schema["properties"] is not JsonObject props)
        {
            props = [];
            schema["properties"] = props;
        }

        props["plots"] = new JsonObject
        {
            ["type"] = "boolean",
            ["description"] = "Добавить к ответу графики PNG (блоки image MCP): характеристики, спектры, схему тракта; по умолчанию true",
        };
        _protocolTool = new Tool
        {
            Name = t.Name, Title = t.Title, Description = t.Description + " К ответу добавляются графики PNG (параметр plots).",
            InputSchema = JsonSerializer.SerializeToElement(schema), OutputSchema = t.OutputSchema, Annotations = t.Annotations,
        };
    }

    public override Tool ProtocolTool => _protocolTool;

    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        bool plots = true;
        if (request.Params?.Arguments is { } args && args.TryGetValue("plots", out JsonElement p))
        {
            plots = p.ValueKind != JsonValueKind.False;
            var rest = new Dictionary<string, JsonElement>(args);
            rest.Remove("plots");
            request.Params.Arguments = rest;
        }

        CallToolResult result = await base.InvokeAsync(request, cancellationToken);
        if (!plots || result.IsError == true)
        {
            return result;
        }

        string text = string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        JsonElement json;
        try
        {
            json = JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            return result;
        }

        DSPIIR.Core.ToolStatus.Report("Рисуются графики");
        foreach (PlotImage img in ServerPlots.For(_protocolTool.Name, json))
        {
            result.Content.Add(ImageContentBlock.FromBytes(img.Png, "image/png"));
        }

        return result;
    }
}
