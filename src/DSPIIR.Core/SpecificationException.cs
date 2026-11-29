namespace DSPIIR.Core;

/// <summary>
/// Ошибка в требованиях пользователя: текст объясняет, что не так, и пригоден для показа модели и человеку.
/// </summary>
public sealed class SpecificationException : ArgumentException
{
    /// <summary>Создает ошибку с понятным текстом.</summary>
    public SpecificationException(string message) : base(message)
    {
    }
}
