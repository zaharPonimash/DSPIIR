namespace DSPIIR.Firmware.Tools;

/// <summary>
/// Поиск установленных тулчейнов без загрузок: ядро arduino-pico (компилятор arm-none-eabi-gcc, Pico SDK, picotool),
/// CMake и Ninja (в PATH или из Visual Studio). Пути из settings.json имеют приоритет.
/// </summary>
public static class ToolPaths
{
    private static ToolSettings S => ToolSettings.Load();

    /// <summary>
    /// Папка данных arduino-cli: из настроек; иначе %LOCALAPPDATA%\Arduino15; иначе ее копия в песочнице приложения
    /// (%LOCALAPPDATA%\Packages\*\LocalCache\Local\Arduino15) — так бывает, если ядра ставились из приложения в песочнице.
    /// </summary>
    public static string? ArduinoData()
    {
        if (S.ArduinoData is { Length: > 0 } d)
        {
            return Directory.Exists(d) ? d : null;
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string direct = Path.Combine(local, "Arduino15");
        if (Directory.Exists(Path.Combine(direct, "packages")))
        {
            return direct;
        }

        string packages = Path.Combine(local, "Packages");
        return Directory.Exists(packages)
            ? Directory.GetDirectories(packages).Select(p => Path.Combine(p, "LocalCache", "Local", "Arduino15"))
                .FirstOrDefault(p => Directory.Exists(Path.Combine(p, "packages")))
            : null;
    }

    /// <summary>Переменные окружения для arduino-cli: папка данных, если она не стандартная.</summary>
    public static IReadOnlyDictionary<string, string> ArduinoEnv() =>
        ArduinoData() is string d ? new Dictionary<string, string> { ["ARDUINO_DIRECTORIES_DATA"] = d } : new Dictionary<string, string>();

    private static string? Rp2040Package() => ArduinoData() is string d && Directory.Exists(Path.Combine(d, "packages", "rp2040"))
        ? Path.Combine(d, "packages", "rp2040")
        : null;

    /// <summary>Последняя версия в папке вида tools/pqt-gcc/&lt;версия&gt;.</summary>
    private static string? Latest(string? dir) => dir != null && Directory.Exists(dir)
        ? Directory.GetDirectories(dir).OrderByDescending(p => p, StringComparer.Ordinal).FirstOrDefault()
        : null;

    public static string? PicoSdk()
    {
        if (S.PicoSdk is { Length: > 0 } p)
        {
            return Directory.Exists(p) ? p : null;
        }

        if (Environment.GetEnvironmentVariable("PICO_SDK_PATH") is { Length: > 0 } env && Directory.Exists(env))
        {
            return env;
        }

        string? core = Latest(Rp2040Package() is string r ? Path.Combine(r, "hardware", "rp2040") : null);
        return core != null && File.Exists(Path.Combine(core, "pico-sdk", "pico_sdk_init.cmake")) ? Path.Combine(core, "pico-sdk") : null;
    }

    /// <summary>Папка bin компилятора arm-none-eabi-gcc.</summary>
    public static string? ArmGccBin()
    {
        string? gcc = ToolRunner.Find(null, "arm-none-eabi-gcc");
        if (gcc != null)
        {
            return Path.GetDirectoryName(gcc);
        }

        string? v = Latest(Rp2040Package() is string r ? Path.Combine(r, "tools", "pqt-gcc") : null);
        return v != null && File.Exists(Path.Combine(v, "bin", OperatingSystem.IsWindows() ? "arm-none-eabi-gcc.exe" : "arm-none-eabi-gcc"))
            ? Path.Combine(v, "bin")
            : null;
    }

    public static string? Picotool()
    {
        if (ToolRunner.Find(S.Picotool, "picotool") is string p)
        {
            return p;
        }

        string? v = Latest(Rp2040Package() is string r ? Path.Combine(r, "tools", "pqt-picotool") : null);
        string? exe = v == null ? null : Path.Combine(v, OperatingSystem.IsWindows() ? "picotool.exe" : "picotool");
        return exe != null && File.Exists(exe) ? exe : null;
    }

    /// <summary>
    /// Python для служебных сценариев Pico SDK: из ядра arduino-pico (pqt-python3). Python из Microsoft Store не годится:
    /// он подменяет пути %LOCALAPPDATA% и не видит папку сборки.
    /// </summary>
    public static string? Python3()
    {
        string? v = Latest(Rp2040Package() is string r ? Path.Combine(r, "tools", "pqt-python3") : null);
        string? exe = v == null ? null : new[] { "python3.exe", "python.exe", "python3" }.Select(n => Path.Combine(v, n)).FirstOrDefault(File.Exists);
        return exe;
    }

    public static string? Cmake() => ToolRunner.Find(S.Cmake, "cmake") ?? FromVisualStudio(Path.Combine("CMake", "bin", "cmake.exe"));

    public static string? Ninja() => ToolRunner.Find(S.Ninja, "ninja") ?? FromVisualStudio(Path.Combine("Ninja", "ninja.exe"));

    /// <summary>CMake и Ninja, которые ставит Visual Studio (компонент «Инструменты CMake»), — самая новая версия.</summary>
    private static string? FromVisualStudio(string relative)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        foreach (string root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            string vs = Path.Combine(root, "Microsoft Visual Studio");
            if (!Directory.Exists(vs))
            {
                continue;
            }

            foreach (string version in Directory.GetDirectories(vs).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                foreach (string edition in Directory.GetDirectories(version))
                {
                    string p = Path.Combine(edition, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake", relative);
                    if (File.Exists(p))
                    {
                        return p;
                    }
                }
            }
        }

        return null;
    }
}
