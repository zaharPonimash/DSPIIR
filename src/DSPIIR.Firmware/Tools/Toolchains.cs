using System.Text.RegularExpressions;
using DSPIIR.Core;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Designs;

namespace DSPIIR.Firmware.Tools;

/// <summary>Итог сборки.</summary>
/// <param name="Toolchain">Чем собиралось.</param>
/// <param name="Ok">Сборка прошла.</param>
/// <param name="ProgramBytes">Занято флеш-памяти программой (по отчету компоновщика).</param>
/// <param name="DataBytes">Занято ОЗУ статическими данными.</param>
/// <param name="Hint">Что установить, если тулчейна нет.</param>
public sealed record BuildResult(string Toolchain, bool Ok, long? ProgramBytes, long? DataBytes, string? Artifact, string Command, string Log,
    string? Hint, double Seconds);

/// <summary>Итог побитной сверки кода C с моделью DSPIIR.</summary>
public sealed record HostVerifyResult(bool BitExact, int Compared, int CSamples, int ModelSamples, int? FirstMismatchIndex, long? CValue,
    long? ModelValue, int Mismatches, string Compiler, string Log);

/// <summary>
/// Сборка сгенерированного кода существующими тулчейнами и побитная сверка C с моделью на компьютере.
/// </summary>
public static partial class Toolchains
{
    private static readonly ToolSettings S = ToolSettings.Load();

    /// <summary>Какие утилиты найдены (для подсказок и инструмента списка).</summary>
    public static IReadOnlyDictionary<string, string?> Available() => new Dictionary<string, string?>
    {
        ["arduino-cli"] = ToolRunner.Find(S.ArduinoCli, "arduino-cli"),
        ["msvc (vcvars64.bat)"] = S.Vcvars is { Length: > 0 } v && File.Exists(v) ? v : null,
        ["picotool"] = ToolPaths.Picotool(),
        ["arm-none-eabi-gcc"] = ToolPaths.ArmGccBin(),
        ["pico-sdk"] = ToolPaths.PicoSdk(),
        ["cmake"] = ToolPaths.Cmake(),
        ["ninja"] = ToolPaths.Ninja(),
        ["arduino data"] = ToolPaths.ArduinoData(),
        ["esptool"] = ToolRunner.Find(S.Esptool, "esptool"),
        ["openocd"] = ToolRunner.Find(S.OpenOcd, "openocd"),
        ["avrdude"] = ToolRunner.Find(S.Avrdude, "avrdude"),
        ["mpremote"] = ToolRunner.Find(S.Mpremote, "mpremote"),
        ["idf.py"] = ToolRunner.Find(null, "idf.py"),
        ["python"] = ToolRunner.Find(S.Python, "py") ?? ToolRunner.Find(S.Python, "python"),
    };

    /// <summary>Сборка проекта, сформированного <see cref="FirmwareGenerator"/>, для платы.</summary>
    public static BuildResult Build(string projectDir, string name, string language, BoardProfile board, bool coefficientsInRam = false)
    {
        string lang = language.Trim().ToLowerInvariant();
        return lang switch
        {
            "c_arduino" => Arduino(projectDir, name, board, coefficientsInRam),
            "c_generic" => HostCompile(projectDir, name),
            "c_pico_sdk" => PicoSdk(projectDir, name),
            "c_esp_idf" => Missing("ESP-IDF", "нужен ESP-IDF (idf.py): https://docs.espressif.com/projects/esp-idf. Устанавливается только с разрешения владельца."),
            "micropython" => MicroPythonCheck(projectDir, name),
            _ => throw new SpecificationException($"Язык «{language}»: допустимо {string.Join(", ", FirmwareGenerator.Languages)}."),
        };
    }

    private static BuildResult Missing(string what, string hint) => new(what, false, null, null, null, string.Empty, string.Empty, hint, 0);

    private static BuildResult Arduino(string projectDir, string name, BoardProfile board, bool ram)
    {
        string? cli = ToolRunner.Find(S.ArduinoCli, "arduino-cli");
        if (cli == null)
        {
            return Missing("arduino-cli", "arduino-cli не найден: https://arduino.github.io/arduino-cli (путь задается в settings.json, arduinoCli).");
        }

        if (string.IsNullOrEmpty(board.ArduinoFqbn))
        {
            return Missing("arduino-cli", $"в профиле {board.Id} не задан arduino_fqbn.");
        }

        string core = string.Join(":", board.ArduinoFqbn.Split(':').Take(2));
        ToolRun cores = ToolRunner.Run(cli, ["core", "list"], timeoutSeconds: 60, env: ToolPaths.ArduinoEnv());
        if (!cores.Ok)
        {
            return Missing("arduino-cli", $"arduino-cli core list завершился с кодом {cores.ExitCode}: {cores.Tail(5)}");
        }

        if (!cores.Output.Contains(core + " ", StringComparison.Ordinal))
        {
            return Missing("arduino-cli " + core, $"ядро {core} для arduino-cli не установлено (arduino-cli core install {core}); " +
                "установка загружает компилятор и библиотеки платы, делается только с разрешения владельца.");
        }

        // Папка скетча должна называться как .ino: копия исходников в рабочую папку
        string sketch = Path.Combine(S.Work, "build", $"{name}_bench");
        if (Directory.Exists(sketch))
        {
            Directory.Delete(sketch, true);
        }

        Directory.CreateDirectory(sketch);
        foreach (string f in Directory.GetFiles(projectDir).Where(f => Path.GetExtension(f) is ".c" or ".h" or ".ino"))
        {
            File.Copy(f, Path.Combine(sketch, Path.GetFileName(f)));
        }

        string fqbn = board.ArduinoFqbn + (board.Id == "rp2040" ? ":opt=Optimize2" : string.Empty);
        string buildPath = Path.Combine(sketch, "_out");
        var args = new List<string> { "compile", "--fqbn", fqbn, "--build-path", buildPath, "--warnings", "default" };
        if (ram)
        {
            args.AddRange(["--build-property", "compiler.c.extra_flags=-DRS_COEF_STORAGE=", "--build-property", "compiler.cpp.extra_flags=-DRS_COEF_STORAGE="]);
        }

        args.Add(sketch);
        ToolRun run = ToolRunner.Run(cli, args, timeoutSeconds: 900, env: ToolPaths.ArduinoEnv());
        long? prog = Number(ProgramRegex().Match(run.Output));
        long? data = Number(DataRegex().Match(run.Output));
        string? artifact = Directory.Exists(buildPath)
            ? Directory.GetFiles(buildPath).FirstOrDefault(f => f.EndsWith(".uf2", StringComparison.Ordinal) || f.EndsWith(".hex", StringComparison.Ordinal) && !f.Contains("bootloader"))
            : null;
        return new BuildResult($"arduino-cli {fqbn}", run.Ok, prog, data, artifact, run.Command, run.Tail(), null, run.Seconds);
    }

    /// <summary>
    /// Сборка проекта Pico SDK: CMake + Ninja, компилятор и SDK из найденного тулчейна (<see cref="ToolPaths"/>), без загрузок.
    /// picotool внутри SDK отключен (PICO_NO_PICOTOOL): SDK 2.x иначе требует свою версию picotool и скачивает ее;
    /// UF2 делается отдельным вызовом picotool, размеры — arm-none-eabi-size.
    /// </summary>
    private static BuildResult PicoSdk(string projectDir, string name)
    {
        string? sdk = ToolPaths.PicoSdk(), gcc = ToolPaths.ArmGccBin(), cmake = ToolPaths.Cmake(), ninja = ToolPaths.Ninja();
        var missing = new List<string>();
        if (sdk == null)
        {
            missing.Add("Pico SDK (settings.json picoSdk, PICO_SDK_PATH или ядро rp2040:rp2040 arduino-cli)");
        }

        if (gcc == null)
        {
            missing.Add("arm-none-eabi-gcc (в PATH или из ядра rp2040:rp2040)");
        }

        if (cmake == null || ninja == null)
        {
            missing.Add("CMake и Ninja (в PATH, settings.json cmake/ninja или компонент Visual Studio «Инструменты CMake»)");
        }

        if (missing.Count > 0)
        {
            return Missing("Pico SDK", "не найдено: " + string.Join("; ", missing) + ".");
        }

        string root = Path.Combine(S.Work, "build", $"{name}_pico");
        string src = Path.Combine(root, "src"), build = Path.Combine(root, "build");
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }

        Directory.CreateDirectory(src);
        foreach (string f in Directory.GetFiles(projectDir))
        {
            File.Copy(f, Path.Combine(src, Path.GetFileName(f)));
        }

        // Сгенерированный CMakeLists.txt подключает pico_sdk_import.cmake: файл берется из SDK
        string import = Path.Combine(sdk!, "external", "pico_sdk_import.cmake");
        if (File.Exists(import) && !File.Exists(Path.Combine(src, "pico_sdk_import.cmake")))
        {
            File.Copy(import, Path.Combine(src, "pico_sdk_import.cmake"));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        ToolRun cfg = ToolRunner.Run(cmake!, ["-S", src, "-B", build, "-G", "Ninja", "-DCMAKE_MAKE_PROGRAM=" + ninja, "-DPICO_SDK_PATH=" + sdk,
            "-DPICO_TOOLCHAIN_PATH=" + gcc, "-DPICO_BOARD=pico", "-DPICO_NO_PICOTOOL=1", "-DCMAKE_BUILD_TYPE=Release",
            .. (ToolPaths.Python3() is string py ? new[] { "-DPython3_EXECUTABLE=" + py } : [])], root, 600);
        string command = cfg.Command;
        if (!cfg.Ok)
        {
            return new BuildResult("Pico SDK (CMake)", false, null, null, null, command, cfg.Tail(), null, watch.Elapsed.TotalSeconds);
        }

        ToolRun make = ToolRunner.Run(cmake!, ["--build", build], root, 900);
        string elf = Path.Combine(build, $"{name}_bench.elf");
        if (!make.Ok || !File.Exists(elf))
        {
            return new BuildResult("Pico SDK (CMake + Ninja)", false, null, null, null, make.Command, make.Tail(), null, watch.Elapsed.TotalSeconds);
        }

        string log = make.Tail(3);
        string? uf2 = null;
        if (ToolPaths.Picotool() is string picotool)
        {
            string target = Path.ChangeExtension(elf, ".uf2");
            ToolRun conv = ToolRunner.Run(picotool, ["uf2", "convert", elf, target, "--family", "rp2040"], build, 120);
            uf2 = conv.Ok && File.Exists(target) ? target : null;
            log += "\n" + conv.Command + (conv.Ok ? string.Empty : "\n" + conv.Tail(5));
        }

        // text + data — флеш-память; data + bss — статические данные в ОЗУ
        long? prog = null, data = null;
        ToolRun size = ToolRunner.Run(Path.Combine(gcc!, OperatingSystem.IsWindows() ? "arm-none-eabi-size.exe" : "arm-none-eabi-size"), [elf], build, 60);
        Match m = SizeRegex().Match(size.Output);
        if (m.Success)
        {
            long text = long.Parse(m.Groups[1].Value), d = long.Parse(m.Groups[2].Value), bss = long.Parse(m.Groups[3].Value);
            prog = text + d;
            data = d + bss;
            log += "\n" + size.Output.Trim();
        }

        return new BuildResult("Pico SDK (CMake + Ninja, arm-none-eabi-gcc)", true, prog, data, uf2 ?? elf, command + "\n" + make.Command, log, null,
            watch.Elapsed.TotalSeconds);
    }

    [GeneratedRegex(@"^\s*(\d+)\s+(\d+)\s+(\d+)\s+\d+", RegexOptions.Multiline)]
    private static partial Regex SizeRegex();

    private static long? Number(Match m) => m.Success ? long.Parse(m.Groups[1].Value) : null;

    // arduino-cli пишет отчет на языке системы
    [GeneratedRegex(@"(?:Sketch uses|Скетч использует) (\d+)")]
    private static partial Regex ProgramRegex();

    [GeneratedRegex(@"(?:Global variables use|Глобальные переменные используют) (\d+)")]
    private static partial Regex DataRegex();

    /// <summary>Сборка C на компьютере (MSVC): проверка, что код компилируется как переносимый C.</summary>
    private static BuildResult HostCompile(string projectDir, string name)
    {
        if (S.Vcvars is not { Length: > 0 } vc || !File.Exists(vc))
        {
            return Missing("MSVC", "не задан путь к vcvars64.bat (settings.json, vcvars): нужен Visual Studio Build Tools с компилятором C.");
        }

        string dir = Path.Combine(S.Work, "build", $"{name}_host");
        CopyC(projectDir, dir);
        ToolRun run = Cl(vc, dir, "/c *.c");
        return new BuildResult("MSVC cl", run.Ok, null, null, null, run.Command, run.Tail(), null, run.Seconds);
    }

    private static BuildResult MicroPythonCheck(string projectDir, string name)
    {
        string? py = ToolRunner.Find(S.Python, "py") ?? ToolRunner.Find(S.Python, "python");
        if (py == null)
        {
            return Missing("python", "для проверки модуля MicroPython на компьютере нужен CPython (py или python в PATH).");
        }

        ToolRun run = ToolRunner.Run(py, ["-I", "-m", "py_compile", "resampler_mpy.py", $"{name}_design.py", "main.py"], projectDir, 60);
        return new BuildResult("CPython py_compile", run.Ok, null, null, null, run.Command, run.Tail(), null, run.Seconds);
    }

    private static void CopyC(string from, string to)
    {
        if (Directory.Exists(to))
        {
            Directory.Delete(to, true);
        }

        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from).Where(f => Path.GetExtension(f) is ".c" or ".h"))
        {
            string n = Path.GetFileName(f);
            if (n != "main.c")
            {
                File.Copy(f, Path.Combine(to, n));
            }
        }
    }

    /// <summary>MSVC через командный файл: окружение vcvars64.bat, затем cl (кавычки в аргументах cmd иначе ломаются).</summary>
    private static ToolRun Cl(string vcvars, string dir, string args)
    {
        string bat = Path.Combine(dir, "build_msvc.bat");
        File.WriteAllText(bat, $"@echo off\r\nchcp 65001 >nul\r\ncall \"{Path.GetFullPath(vcvars)}\" >nul\r\ncl /nologo /O2 /W3 {args}\r\n");
        return ToolRunner.Run("cmd.exe", ["/d", "/c", bat], dir, 300);
    }

    /// <summary>
    /// Побитная сверка: код C схемы (ядро и таблицы) собирается MSVC с обвязкой, обрабатывает целочисленный вход
    /// блоками; выход сравнивается с моделью AIF той же схемы.
    /// </summary>
    public static HostVerifyResult VerifyOnHost(FirmwareDesign design, string name, IReadOnlyList<int> input)
    {
        if (S.Vcvars is not { Length: > 0 } vc || !File.Exists(vc))
        {
            throw new SpecificationException("Для сверки на компьютере нужен MSVC: задайте путь к vcvars64.bat в settings.json (vcvars).");
        }

        string root = Path.Combine(S.Work, "verify", name);
        string gen = Path.Combine(root, "src"), dir = Path.Combine(root, "build");
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }

        FirmwareGenerator.Generate(design, name, "c_generic", gen);
        CopyC(gen, dir);
        string up = name.ToUpperInvariant();
        File.WriteAllText(Path.Combine(dir, "harness.c"),
            "#include <stdio.h>\n#include <stdint.h>\n#include \"" + name + ".h\"\n" +
            "static int32_t in[" + up + "_BLOCK], out[" + up + "_OUT_MAX];\n" +
            "int main(int argc, char **argv) {\n    FILE *f = fopen(argv[1], \"rb\"), *g = fopen(argv[2], \"wb\");\n    size_t n;\n" +
            "    if (!f || !g) return 2;\n    " + name + "_init();\n" +
            "    while ((n = fread(in, 4, " + up + "_BLOCK, f)) > 0) { int m = " + name + "_process(in, (int)n, out); fwrite(out, 4, (size_t)m, g); }\n" +
            "    fclose(f); fclose(g);\n    return 0;\n}\n");
        string[] sources = [.. Directory.GetFiles(dir, "*.c").Select(Path.GetFileName).Where(f => !f!.EndsWith("_f.c", StringComparison.Ordinal) && f != "resampler_f.c")!];
        ToolRun build = Cl(vc, dir, "/Fe:harness.exe " + string.Join(" ", sources));
        if (!build.Ok)
        {
            return new HostVerifyResult(false, 0, 0, 0, null, null, null, 0, "MSVC cl", build.Tail());
        }

        string inPath = Path.Combine(dir, "in.bin"), outPath = Path.Combine(dir, "out.bin");
        using (var w = new BinaryWriter(File.Create(inPath)))
        {
            foreach (int v in input)
            {
                w.Write(v);
            }
        }

        ToolRun run = ToolRunner.Run(Path.Combine(dir, "harness.exe"), [inPath, outPath], dir, 300);
        if (!run.Ok)
        {
            return new HostVerifyResult(false, 0, 0, 0, null, null, null, 0, "MSVC cl", build.Tail() + "\n" + run.Tail());
        }

        byte[] bytes = File.ReadAllBytes(outPath);
        int[] c = new int[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, c, 0, c.Length * 4);
        long[] model = DesignModel.RunQ16(design, input);
        int n = Math.Min(c.Length, model.Length);
        int? first = null;
        int mism = 0;
        for (int i = 0; i < n; i++)
        {
            if (c[i] != model[i])
            {
                first ??= i;
                mism++;
            }
        }

        return new HostVerifyResult(first == null && n > 0, n, c.Length, model.Length, first, first is int f1 ? c[f1] : null,
            first is int f2 ? model[f2] : null, mism, "MSVC cl /O2", build.Tail(10));
    }
}
