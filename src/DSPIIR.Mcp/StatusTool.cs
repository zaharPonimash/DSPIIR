using DSPIIR.Core;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DSPIIR.Mcp;

/// <summary>
/// Статусы вызова для клиента: если клиент передал progressToken, шаги, сообщенные через <see cref="ToolStatus"/> (синтез, сборка,
/// запись на плату, замер, ассистент), уходят уведомлениями notifications/progress с текстом в message. Уведомления идут по порядку
/// и все доходят до клиента раньше ответа. Без progressToken инструмент работает как прежде.
/// </summary>
public sealed class StatusTool(McpServerTool inner) : DelegatingMcpServerTool(inner)
{
    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
    {
        if (request.Params?.ProgressToken is not { } token)
        {
            return await base.InvokeAsync(request, cancellationToken);
        }

        McpServer server = request.Server;
        var gate = new object();
        Task chain = Task.CompletedTask;
        int step = 0;

        void Send(string text)
        {
            lock (gate)
            {
                int n = ++step;
                chain = chain.ContinueWith(
                    _ => server.NotifyProgressAsync(token, new ProgressNotificationValue { Progress = n, Message = text }, cancellationToken: cancellationToken),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            }
        }

        CallToolResult result;
        using (ToolStatus.Use(Send))
        {
            result = await base.InvokeAsync(request, cancellationToken);
        }

        Task last;
        lock (gate)
        {
            last = chain;
        }

        try
        {
            await last;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Уведомление не дошло (клиент отключился) — ответ важнее статусов
        }

        return result;
    }
}
