using System.ComponentModel;
using AI.LLM.Agents.Tools;
using DSPIIR.Core.Analysis;

namespace DSPIIR.Mcp.Tools;

/// <summary>Файлы фильтров в форматах DSPIIR 1.0 (AI Framework *.ai_fr_filter и JSON).</summary>
public sealed class FileTools
{
    private const string Path = "Путь к файлу фильтра";
    private const string Format = "Формат: ai_fr_filter (двоичный AI Framework) или json; по умолчанию по расширению файла";
    private const string Name = "Имя фильтра, записываемое в файл (как в DSPIIR 1.0: «filter <тип>, freq cut <частота>, project <проект>»)";
    private const string B = "Числитель b передаточной функции (из iir_design)";
    private const string A = "Знаменатель a передаточной функции (из iir_design), a[0] не 0";

    [AgentTool("filter_save", "Сохранить фильтр в файл DSPIIR: двоичный формат AI Framework (*.ai_fr_filter, читается IIRFilter.Load) или JSON " +
        "{Name, A, B} как в DSPIIR 1.0. Полиномы b/a берутся из ответа iir_design. Возвращает полный путь, формат и имя.")]
    public string Save(
        [ToolParameter(Path)][Description(Path)] string path,
        [ToolParameter(B)][Description(B)] double[] b,
        [ToolParameter(A)][Description(A)] double[] a,
        [ToolParameter(Name, Required = false)][Description(Name)] string name = "filter",
        [ToolParameter(Format, Required = false)][Description(Format)] string? format = null) =>
        ToolJson.Run(() => FilterFiles.Save(path, format, name, b, a));

    [AgentTool("filter_load", "Загрузить фильтр из файла DSPIIR (*.ai_fr_filter или JSON версии 1.0 и 2.0): имя и полиномы b (числитель) и a " +
        "(знаменатель). Для АЧХ, ФЧХ, нулей и полюсов передайте b и a в filter_analyze.")]
    public string Load(
        [ToolParameter(Path)][Description(Path)] string path,
        [ToolParameter(Format, Required = false)][Description(Format)] string? format = null) =>
        ToolJson.Run(() => FilterFiles.Load(path, format));
}
