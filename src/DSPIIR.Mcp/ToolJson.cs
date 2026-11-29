using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using DSPIIR.Core;

namespace DSPIIR.Mcp;

/// <summary>
/// Общая обвязка инструментов: ответ в JSON, ошибка ТЗ — понятным текстом через <see cref="McpException"/>
/// (клиент получает результат с isError и этим текстом).
/// </summary>
internal static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = false,
    };

    public static string Run<T>(Func<T> body)
    {
        try
        {
            return JsonSerializer.Serialize(body(), Options);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            throw new McpException(ex.Message);
        }
        catch (Exception ex) when (ex is not McpException and not OperationCanceledException)
        {
            // Непредвиденная ошибка: тип и текст нужны, чтобы понять причину (пакет MCP иначе скрывает их).
            throw new McpException($"внутренняя ошибка {ex.GetType().Name}: {ex.Message}" + (ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : string.Empty));
        }
    }

    /// <summary>Ответ инструмента, который появится на следующих этапах или ждет AIF.</summary>
    public static McpException NotImplemented(string what) => new($"не реализовано: {what}");

    public static SpecificationException Spec(string message) => new(message);
}
