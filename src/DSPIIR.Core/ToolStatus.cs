namespace DSPIIR.Core;

/// <summary>
/// Ход долгой операции для клиента: синтез, сборка, запись на плату и замер, ассистент сообщают шаги сюда, а сервер MCP передает
/// их клиенту уведомлениями notifications/progress. Канал задается на время вызова инструмента (AsyncLocal), поэтому код
/// расчета не зависит от MCP; вне вызова (тесты, прямые вызовы) сообщения никуда не идут.
/// </summary>
public static class ToolStatus
{
    private static readonly AsyncLocal<Action<string>?> Sink = new();

    /// <summary>Сообщить шаг (короткая строка, как в строке состояния).</summary>
    public static void Report(string text) => Sink.Value?.Invoke(text);

    /// <summary>Задать получателя на время вызова; Dispose возвращает прежнего.</summary>
    public static IDisposable Use(Action<string> sink)
    {
        Action<string>? previous = Sink.Value;
        Sink.Value = sink;
        return new Restore(previous);
    }

    private sealed class Restore(Action<string>? previous) : IDisposable
    {
        public void Dispose() => Sink.Value = previous;
    }
}
