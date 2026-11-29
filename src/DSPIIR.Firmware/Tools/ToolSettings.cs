using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DSPIIR.Firmware.Tools;

/// <summary>
/// Настройки внешних утилит и разрешенных портов: settings.json рядом со сборкой или путь из DSPIIR_SETTINGS.
/// Пути не заданы — утилита ищется в PATH.
/// </summary>
public sealed class ToolSettings
{
    [JsonPropertyName("arduinoCli")] public string? ArduinoCli { get; init; }
    [JsonPropertyName("vcvars")] public string? Vcvars { get; init; }
    [JsonPropertyName("picotool")] public string? Picotool { get; init; }
    [JsonPropertyName("esptool")] public string? Esptool { get; init; }
    [JsonPropertyName("openocd")] public string? OpenOcd { get; init; }
    [JsonPropertyName("avrdude")] public string? Avrdude { get; init; }
    [JsonPropertyName("mpremote")] public string? Mpremote { get; init; }
    [JsonPropertyName("python")] public string? Python { get; init; }

    /// <summary>Порты, с которыми разрешено работать инструментам отладки на платах.</summary>
    [JsonPropertyName("allowedPorts")] public string[] AllowedPorts { get; init; } = [];

    /// <summary>Папка рабочих файлов (сборки, журналы); по умолчанию %LOCALAPPDATA%\DSPIIR.</summary>
    [JsonPropertyName("workDir")] public string? WorkDir { get; init; }

    public static string Path => Environment.GetEnvironmentVariable("DSPIIR_SETTINGS") is { Length: > 0 } p
        ? p
        : System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static ToolSettings Load() => File.Exists(Path)
        ? JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(Path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip }) ?? new ToolSettings()
        : new ToolSettings();

    public string Work => WorkDir is { Length: > 0 } w
        ? w
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPIIR");
}

/// <summary>Результат запуска внешней утилиты.</summary>
public sealed record ToolRun(string Command, int ExitCode, string Output, double Seconds)
{
    public bool Ok => ExitCode == 0;

    /// <summary>Хвост вывода для журнала (не больше n строк).</summary>
    public string Tail(int n = 40) => string.Join("\n", Output.Split('\n').TakeLast(n));
}

/// <summary>Запуск утилит и поиск исполняемых файлов.</summary>
public static class ToolRunner
{
    /// <summary>Полный путь к утилите: из настроек, иначе поиск в PATH; null — не установлена.</summary>
    public static string? Find(string? configured, string exe)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        string[] names = OperatingSystem.IsWindows() ? [exe + ".exe", exe + ".cmd", exe + ".bat", exe] : [exe];
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(System.IO.Path.PathSeparator))
        {
            foreach (string n in names)
            {
                string p = System.IO.Path.Combine(dir.Trim('"'), n);
                if (File.Exists(p))
                {
                    return p;
                }
            }
        }

        return null;
    }

    public static ToolRun Run(string exe, IEnumerable<string> args, string? workDir = null, int timeoutSeconds = 600, string? stdin = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin != null, UseShellExecute = false,
            WorkingDirectory = workDir ?? Environment.CurrentDirectory, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in args)
        {
            psi.ArgumentList.Add(a);
        }

        string command = exe + " " + string.Join(" ", psi.ArgumentList.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
        var watch = Stopwatch.StartNew();
        using Process p = Process.Start(psi)!;
        var output = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (output) { output.AppendLine(e.Data); } } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (output) { output.AppendLine(e.Data); } } };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (stdin != null)
        {
            p.StandardInput.Write(stdin);
            p.StandardInput.Close();
        }

        if (!p.WaitForExit(timeoutSeconds * 1000))
        {
            p.Kill(entireProcessTree: true);
            return new ToolRun(command, -1, output + $"\nпрервано: дольше {timeoutSeconds} с", watch.Elapsed.TotalSeconds);
        }

        p.WaitForExit();
        return new ToolRun(command, p.ExitCode, output.ToString(), watch.Elapsed.TotalSeconds);
    }
}
