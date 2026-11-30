using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using DSPIIR.Core;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Designs;

namespace DSPIIR.Firmware.Tools;

/// <summary>Последовательный порт или диск загрузчика, видимые на компьютере.</summary>
public sealed record PortInfo(string Port, string? Description, string? VidPid, bool Allowed);

/// <summary>Что подключено: порты, диск загрузчика RP2040 (UF2) и разрешенные порты из settings.json.</summary>
public sealed record BoardConnection(IReadOnlyList<PortInfo> Ports, string? Uf2Drive, IReadOnlyList<string> AllowedPorts, string SettingsPath);

/// <summary>Один проход замера на плате.</summary>
public sealed record BoardPass(string Variant, long Microseconds, long Outputs, long Repetitions, long CpuHz, double CyclesPerOutput);

/// <summary>Итог запуска на плате.</summary>
/// <param name="CyclesPerOutput">Такты на выходной отсчет (медиана проходов без первого), целочисленный вариант.</param>
/// <param name="FloatCyclesPerOutput">То же для варианта с плавающей запятой (если сформирован).</param>
/// <param name="BitExact">Контрольная сумма выхода платы совпала с моделью DSPIIR на том же входе.</param>
public sealed record BoardRunResult(bool Ok, string Board, string? Port, string Flash, BuildResult Build, double? CyclesPerOutput, double? FloatCyclesPerOutput,
    double? ModelCyclesPerOutput, double? ModelDifference, bool? BitExact, long? BoardOutputs, string? BoardChecksum, string? ModelChecksum,
    IReadOnlyList<BoardPass> Passes, string? Error, string Log);

/// <summary>
/// Отладка на плате (этап 3а): программа замера собирается arduino-cli, записывается на плату через разрешенный порт
/// или копированием UF2 на диск загрузчика, читаются строки результата. Плата считает контрольную сумму выхода на
/// известном входе, компьютер считает ту же сумму по модели: так проверяется побитное совпадение на самой плате.
/// </summary>
public static partial class BoardRunner
{
    /// <summary>Блоков входа для контрольной суммы.</summary>
    public const int ChecksumBlocks = 64;

    private static ToolSettings S => ToolSettings.Load();

    public static BoardConnection Detect()
    {
        ToolSettings s = S;
        Dictionary<string, (string Name, string? Vid)> pnp = PnpPorts();
        var ports = SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)
            .Select(p => pnp.TryGetValue(p, out var d) ? new PortInfo(p, d.Name, d.Vid, Allowed(s, p)) : new PortInfo(p, null, null, Allowed(s, p)))
            .ToList();
        return new BoardConnection(ports, Uf2Drive(), s.AllowedPorts, ToolSettings.Path);
    }

    private static bool Allowed(ToolSettings s, string port) => s.AllowedPorts.Any(a => string.Equals(a, port, StringComparison.OrdinalIgnoreCase));

    /// <summary>Диск загрузчика RP2040 (режим BOOTSEL): съемный диск с файлом INFO_UF2.TXT.</summary>
    public static string? Uf2Drive()
    {
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && d.DriveType == DriveType.Removable && File.Exists(Path.Combine(d.RootDirectory.FullName, "INFO_UF2.TXT")))
                {
                    return d.RootDirectory.FullName;
                }
            }
            catch (IOException)
            {
            }
        }

        return null;
    }

    /// <summary>Имена и VID:PID портов из диспетчера устройств (Windows); без него только имена портов.</summary>
    private static Dictionary<string, (string, string?)> PnpPorts()
    {
        var map = new Dictionary<string, (string, string?)>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
        {
            return map;
        }

        ToolRun r = ToolRunner.Run("powershell", ["-NoProfile", "-Command",
            "[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-CimInstance Win32_PnPEntity | Where-Object { $_.Name -match '\\(COM\\d+\\)' } | " +
            "ForEach-Object { $_.Name + '|' + $_.DeviceID }"], timeoutSeconds: 30);
        foreach (string line in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split('|');
            Match port = ComRegex().Match(parts[0]);
            if (port.Success)
            {
                Match vid = VidRegex().Match(parts.Length > 1 ? parts[1] : string.Empty);
                map[port.Groups[1].Value] = (parts[0], vid.Success ? $"{vid.Groups[1].Value}:{vid.Groups[2].Value}".ToUpperInvariant() : null);
            }
        }

        return map;
    }

    [GeneratedRegex(@"\((COM\d+)\)")]
    private static partial Regex ComRegex();

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})")]
    private static partial Regex VidRegex();

    /// <summary>Вход замера: повтор блока <c>(i·2731 mod 65536) − 32768</c>, как в программах замера Python-версии.</summary>
    public static int[] BenchInput(int block, int blocks)
    {
        int[] x = new int[block * blocks];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = (int)((long)(i % block) * 2731L % 65536L) - 32768;
        }

        return x;
    }

    /// <summary>FNV-1a по 32-битным словам выхода (так же считает программа на плате).</summary>
    public static uint Checksum(IEnumerable<long> values)
    {
        uint h = 2166136261u;
        foreach (long v in values)
        {
            h ^= unchecked((uint)v);
            h = unchecked(h * 16777619u);
        }

        return h;
    }

    /// <summary>Программа замера: контрольная сумма выхода на известном входе, затем замер времени не меньше 0,5 с.</summary>
    public static string Sketch(string name, bool withFloat)
    {
        string up = name.ToUpperInvariant();
        var sb = new StringBuilder();
        sb.Append("/* Замер на плате, сформирован DSPIIR: контрольная сумма выхода (FNV-1a) и такты на выходной отсчет. */\n");
        sb.Append($"#include \"{name}.h\"\n");
        if (withFloat)
        {
            sb.Append($"#include \"{name}_f.h\"\n");
        }

        sb.Append($"#define NB {up}_BLOCK\n#define NCHK {ChecksumBlocks}\n");
        sb.Append($"static int32_t in_b[NB], out_b[{up}_OUT_MAX + 8];\n");
        if (withFloat)
        {
            sb.Append($"static rs_real in_f[NB], out_f[{up}_F_OUT_MAX + 8];\n");
        }

        sb.Append("static uint32_t chk = 2166136261u;\nstatic long chk_n = 0;\n");
        sb.Append("void setup() {\n  Serial.begin(115200);\n  for (int i = 0; i < NB; i++) {\n    in_b[i] = (int32_t)((long)i * 2731L % 65536L) - 32768L;\n");
        if (withFloat)
        {
            sb.Append("    in_f[i] = in_b[i] / 65536.0f;\n");
        }

        sb.Append($"  }}\n  {name}_init();\n  for (int b = 0; b < NCHK; b++) {{\n    int m = {name}_process(in_b, NB, out_b);\n" +
                  "    for (int j = 0; j < m; j++) { chk ^= (uint32_t)out_b[j]; chk *= 16777619u; }\n    chk_n += m;\n  }\n}\n");
        sb.Append("static void report(const char *tag, unsigned long dt, long n_out, long reps) {\n" +
                  $"  Serial.print(\"RES {name} \"); Serial.print(tag); Serial.print(\" us=\"); Serial.print(dt);\n" +
                  "  Serial.print(\" n_out=\"); Serial.print(n_out); Serial.print(\" reps=\"); Serial.print(reps);\n" +
                  "  Serial.print(\" f_cpu=\"); Serial.print((unsigned long)F_CPU);\n" +
                  "  Serial.print(\" chk=\"); Serial.print((unsigned long)chk, HEX); Serial.print(\" chk_n=\"); Serial.println(chk_n);\n}\n");
        sb.Append($"void loop() {{\n  long n_out = 0, reps = 0;\n  unsigned long t0, dt;\n  {name}_init();\n  t0 = micros();\n" +
                  $"  do {{ n_out += {name}_process(in_b, NB, out_b); reps++; dt = micros() - t0; }} while (dt < 500000UL);\n  report(\"i\", dt, n_out, reps);\n");
        if (withFloat)
        {
            sb.Append($"  n_out = 0; reps = 0;\n  {name}_f_init();\n  t0 = micros();\n" +
                      $"  do {{ n_out += {name}_f_process(in_f, NB, out_f); reps++; dt = micros() - t0; }} while (dt < 500000UL);\n  report(\"f\", dt, n_out, reps);\n");
        }

        sb.Append("  delay(300);\n}\n");
        return sb.ToString();
    }

    /// <summary>Сформировать, собрать, записать на плату, прочитать замер и сверить контрольную сумму с моделью.</summary>
    public static BoardRunResult Run(FirmwareDesign design, string name, BoardProfile board, string? port, int passes = 4, int timeoutSeconds = 90)
    {
        ToolSettings s = S;
        if (port != null && !Allowed(s, port))
        {
            throw new SpecificationException($"Порт {port} не разрешен: работа с портами платы требует согласия владельца (allowedPorts в {ToolSettings.Path}).");
        }

        if (string.IsNullOrEmpty(board.ArduinoFqbn))
        {
            throw new SpecificationException($"Для платы {board.Id} не задан arduino_fqbn: запуск на плате идет через arduino-cli.");
        }

        // Проект: сгенерированный код c_arduino, программа замера DSPIIR вместо программы замера генератора
        string dir = Path.Combine(s.Work, "board", name);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, true);
        }

        ToolStatus.Report("Генерация программы замера");
        FirmwareGenerator.Generate(design, name, "c_arduino", dir);
        foreach (string ino in Directory.GetFiles(dir, "*.ino"))
        {
            File.Delete(ino);
        }

        bool withFloat = File.Exists(Path.Combine(dir, $"{name}_f.h"));
        File.WriteAllText(Path.Combine(dir, $"{name}_bench.ino"), Sketch(name, withFloat), new UTF8Encoding(false));
        ToolStatus.Report($"Сборка для {board.Name}");
        BuildResult build = Toolchains.Build(dir, name, "c_arduino", board);
        double? model = DesignModel.Estimate(design, board).CyclesPerOutput;
        BoardRunResult Fail(string flash, string error, string log = "") =>
            new(false, board.Id, port, flash, build, null, null, model, null, null, null, null, null, [], error, log);

        if (!build.Ok || build.Artifact == null)
        {
            return Fail("не выполнялась", build.Hint ?? "сборка не прошла");
        }

        // Запись: через порт (arduino-cli сам переводит RP2040 в загрузчик) или копированием UF2 на диск загрузчика
        string? cli = ToolRunner.Find(s.ArduinoCli, "arduino-cli");
        string fqbn = board.ArduinoFqbn + (board.Id == "rp2040" ? ":opt=Optimize2" : string.Empty);
        string flash;
        string? drive = Uf2Drive();
        if (port != null && SerialPort.GetPortNames().Contains(port, StringComparer.OrdinalIgnoreCase))
        {
            ToolStatus.Report($"Запись на плату через {port}");
            ToolRun up = ToolRunner.Run(cli!, ["upload", "-p", port, "--fqbn", fqbn, "--input-dir", Path.Combine(Path.Combine(s.Work, "build", $"{name}_bench"), "_out")], timeoutSeconds: 180, env: ToolPaths.ArduinoEnv());
            flash = up.Command;
            if (!up.Ok)
            {
                return Fail(flash, "запись на плату не прошла", up.Tail());
            }
        }
        else if (drive != null && build.Artifact.EndsWith(".uf2", StringComparison.Ordinal))
        {
            ToolStatus.Report($"Запись UF2 на диск загрузчика {drive}");
            File.Copy(build.Artifact, Path.Combine(drive, Path.GetFileName(build.Artifact)), true);
            flash = $"копирование {Path.GetFileName(build.Artifact)} на диск загрузчика {drive}";
        }
        else
        {
            return Fail("не выполнялась", port == null
                ? "плата не найдена: подключите ее к разрешенному порту или (RP2040) зажмите BOOTSEL при подключении, чтобы появился диск загрузчика"
                : $"порт {port} не найден и диска загрузчика нет: проверьте кабель (нужен кабель с линиями данных) или зажмите BOOTSEL при подключении");
        }

        // После записи плата перезапускается: ждем разрешенный порт
        ToolStatus.Report("Ожидание порта платы после записи");
        string? runPort = WaitPort(s, port, 40);
        if (runPort == null)
        {
            return Fail(flash, "после записи разрешенный порт не появился" + (port == null ? " (allowedPorts пуст или плата на другом порту)" : $" ({port})"));
        }

        ToolStatus.Report($"Замер на плате (проходов: {passes}), порт {runPort}");
        List<string> lines = ReadResults(runPort, name, passes * (withFloat ? 2 : 1), timeoutSeconds);
        var all = new List<BoardPass>();
        string? chk = null;
        long? chkN = null;
        foreach (string line in lines)
        {
            Match m = ResRegex().Match(line);
            if (!m.Success || m.Groups[1].Value != name)
            {
                continue;
            }

            long us = long.Parse(m.Groups[3].Value), n = long.Parse(m.Groups[4].Value), reps = long.Parse(m.Groups[5].Value), hz = long.Parse(m.Groups[6].Value);
            all.Add(new BoardPass(m.Groups[2].Value, us, n, reps, hz, us * (hz / 1e6) / n));
            chk = m.Groups[7].Value.ToUpperInvariant();
            chkN = long.Parse(m.Groups[8].Value);
        }

        if (all.Count == 0)
        {
            return Fail(flash, $"плата на {runPort} не прислала строк результата", string.Join("\n", lines.TakeLast(10)));
        }

        // Модель на том же входе, та же контрольная сумма
        long[] y = DesignModel.RunQ16(design, BenchInput(FirmwareGenerator.Block, ChecksumBlocks));
        string modelChk = Checksum(y.Take((int)Math.Min(chkN ?? 0, y.Length))).ToString("X", CultureInfo.InvariantCulture);
        bool exact = chkN == y.Length && chk == modelChk;
        double? ci = Median(all, "i"), cf = Median(all, "f");
        return new BoardRunResult(true, board.Id, runPort, flash, build, ci, cf, model, ci is double c && model is double md ? (md - c) / c : null, exact, chkN, chk,
            modelChk, all, null, string.Join("\n", lines.TakeLast(10)));
    }

    /// <summary>Медиана тактов по проходам варианта без первого (в первом переходный процесс после записи).</summary>
    private static double? Median(List<BoardPass> all, string variant)
    {
        double[] v = [.. all.Where(p => p.Variant == variant).Select(p => p.CyclesPerOutput)];
        if (v.Length == 0)
        {
            return null;
        }

        double[] use = [.. (v.Length > 1 ? v.Skip(1) : v).Order()];
        return use.Length % 2 == 1 ? use[use.Length / 2] : (use[use.Length / 2 - 1] + use[use.Length / 2]) / 2;
    }

    [GeneratedRegex(@"RES (\S+) (\S) us=(\d+) n_out=(\d+) reps=(\d+) f_cpu=(\d+) chk=([0-9A-Fa-f]+) chk_n=(\d+)")]
    private static partial Regex ResRegex();

    private static string? WaitPort(ToolSettings s, string? preferred, int seconds)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        Thread.Sleep(2000);
        while (DateTime.UtcNow < end)
        {
            string[] names = SerialPort.GetPortNames();
            string? p = preferred != null && names.Contains(preferred, StringComparer.OrdinalIgnoreCase)
                ? preferred
                : names.FirstOrDefault(n => Allowed(s, n));
            if (p != null)
            {
                Thread.Sleep(1500);
                return p;
            }

            Thread.Sleep(500);
        }

        return null;
    }

    private static List<string> ReadResults(string port, string name, int count, int timeoutSeconds)
    {
        var lines = new List<string>();
        using var sp = new SerialPort(port, 115200) { DtrEnable = true, RtsEnable = true, ReadTimeout = 1000, NewLine = "\n" };
        DateTime end = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < end && !sp.IsOpen)
        {
            try
            {
                sp.Open();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }

        if (!sp.IsOpen)
        {
            return [$"порт {port} не открылся"];
        }

        int got = 0;
        while (got < count && DateTime.UtcNow < end)
        {
            try
            {
                string line = sp.ReadLine().Trim();
                lines.Add(line);
                if (line.StartsWith("RES " + name + " ", StringComparison.Ordinal))
                {
                    got++;
                }
            }
            catch (TimeoutException)
            {
            }
        }

        return lines;
    }
}
