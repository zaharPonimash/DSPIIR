using System.Globalization;
using System.Text;
using DSPIIR.Core;
using DSPIIR.Core.Designs;

namespace DSPIIR.Firmware;

/// <summary>
/// Детерминированная генерация программ по описанию схемы (перенос tools/srcsynth/codegen.py). Для схем
/// передискретизации файлы совпадают с Python-версией побайтно: тот же текст, repr чисел, переводы строк.
/// Для БИХ (звено sos) — свой шаблон rs_sos.c, побитно совпадающий с моделью AIF.
/// </summary>
public static class FirmwareGenerator
{
    /// <summary>Языки и среды генерации.</summary>
    public static readonly string[] Languages = ["c_pico_sdk", "c_arduino", "c_esp_idf", "c_generic", "micropython"];

    public const int Block = 64;

    /// <summary>
    /// Перевод строки в текстовых файлах. Python-версия пишет в текстовом режиме, на Windows это CRLF;
    /// по умолчанию так же, чтобы файлы совпадали побайтно.
    /// </summary>
    public static string NewLine { get; set; } = "\r\n";

    /// <summary>Генерация в папку; возвращает список файлов относительно нее.</summary>
    public static IReadOnlyList<string> Generate(FirmwareDesign design, string name, string language, string outDir)
    {
        ValidateName(name);
        string lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (!Languages.Contains(lang))
        {
            throw new SpecificationException($"Язык «{language}» не поддерживается. Допустимо: {string.Join(", ", Languages)}.");
        }

        bool iir = design.Blocks.Any(b => b.Type == "sos");
        if (iir && design.Blocks.Count != 1)
        {
            throw new SpecificationException("Звено БИХ (sos) пока генерируется только отдельно, без звеньев передискретизации.");
        }

        Directory.CreateDirectory(outDir);
        if (lang == "micropython")
        {
            if (iir)
            {
                throw new SpecificationException("не реализовано: модуль MicroPython для БИХ-фильтра (есть код на C: c_pico_sdk, c_arduino, c_esp_idf, c_generic).");
            }

            CopyTemplate("resampler_mpy.py", outDir);
            WriteText(Path.Combine(outDir, $"{name}_design.py"), "# Описание схемы, сформированное srcsynth\nDESIGN = " + PyText.DesignJson(design) + "\n");
            WriteText(Path.Combine(outDir, "main.py"), PyText.Format(Template("mpy_main.pyfmt"), name));
            return ["resampler_mpy.py", $"{name}_design.py", "main.py"];
        }

        string sub = outDir;
        if (lang == "c_esp_idf")
        {
            sub = Path.Combine(outDir, "main");
            WriteText(Path.Combine(outDir, "CMakeLists.txt"),
                "cmake_minimum_required(VERSION 3.16)\ninclude($ENV{IDF_PATH}/tools/cmake/project.cmake)\nproject(" + name + "_bench)\n");
            Directory.CreateDirectory(sub);
            WriteText(Path.Combine(sub, "CMakeLists.txt"), iir
                ? $"idf_component_register(SRCS \"main.c\" \"{name}.c\" \"rs_sos.c\" INCLUDE_DIRS \".\")\n"
                : PyText.Format(Template("cmake_idf.pyfmt"), name));
        }

        if (iir)
        {
            GenerateSos(design, name, lang, outDir, sub);
        }
        else
        {
            GenCore(design, name, sub);
            GenCoreF(design, name, sub);
            string? bench = lang switch
            {
                "c_pico_sdk" => "main.c",
                "c_arduino" => $"{name}_bench.ino",
                "c_esp_idf" => "main.c",
                _ => null,
            };
            if (bench != null)
            {
                WriteText(Path.Combine(sub, bench), PyText.Format(Template($"bench_{lang}.pyfmt"), name));
            }

            if (lang == "c_pico_sdk")
            {
                WriteText(Path.Combine(outDir, "CMakeLists.txt"), PyText.Format(Template("cmake_pico.pyfmt"), name));
            }
        }

        return [.. Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(outDir, f)).Order(StringComparer.Ordinal)];
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetter(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new SpecificationException($"Имя модуля «{name}»: латинские буквы, цифры и подчеркивание, первая — буква.");
        }
    }

    // ------------------------------------------------------------------ передискретизация, Q16 (gen_c_core)

    private static void GenCore(FirmwareDesign design, string name, string dir)
    {
        CopyTemplate("resampler.h", dir);
        CopyTemplate("resampler.c", dir);
        List<FirmwareBlock> blocks = design.Blocks;
        Rational[] rates = DesignModel.StageRates(design);
        int cap = rates.Max(r => (int)Math.Ceiling(Block * r.Value) + 16);
        int outCap = (int)Math.Ceiling(Block * rates[^1].Value) + 16;
        string up = name.ToUpperInvariant();
        string[] h =
        [
            $"/* Схема передискретизации «{name}», сформирована srcsynth. */", $"#ifndef {up}_H", $"#define {up}_H", "#ifdef __cplusplus",
            "extern \"C\" {", "#endif", "#include \"resampler.h\"",
            $"#define {up}_BLOCK {Block}        /* максимальное число входных отсчетов за вызов */",
            $"#define {up}_OUT_MAX {outCap}    /* максимальное число выходных отсчетов за вызов */",
            $"void {name}_init(void);", $"int {name}_process(const int32_t *in, int n, int32_t *out);", "#ifdef __cplusplus", "}", "#endif",
            "#endif", string.Empty,
        ];
        var c = new List<string> { $"#include \"{name}.h\"", string.Empty };
        var init = new List<string>();
        var blk = new List<string>();
        for (int i = 0; i < blocks.Count; i++)
        {
            FirmwareBlock b = blocks[i];
            switch (b.Type)
            {
                case "cic_dec":
                    c.Add($"static rs_cic_dec st{i};");
                    init.Add($"    rs_cic_dec_init(&st{i}, {b.R}, {b.K});");
                    blk.Add($"{{RS_CIC_DEC, &st{i}}}");
                    break;
                case "cic_int":
                    c.Add($"static rs_cic_int st{i};");
                    init.Add($"    rs_cic_int_init(&st{i}, {b.R}, {b.K});");
                    blk.Add($"{{RS_CIC_INT, &st{i}}}");
                    break;
                case "fir":
                {
                    int p = b.P!.Value;
                    int j = (b.H!.Length + p - 1) / p;
                    long[] hp = [.. b.H, .. new long[(j * p) - b.H.Length]];
                    c.Add(CArr($"h{i}", hp));
                    c.Add($"static int32_t hist{i}[{j}];");
                    c.Add($"static rs_fir st{i};");
                    init.Add($"    rs_fir_init(&st{i}, {p}, {b.Q}, {j}, h{i}, hist{i});");
                    blk.Add($"{{RS_FIR, &st{i}}}");
                    break;
                }

                case "farrow":
                    c.Add(CArr($"n{i}", b.Nodes!.Select(v => (long)v), "int8_t"));
                    c.Add(CArr($"C{i}", b.C!.SelectMany(r => r)));
                    c.Add($"static rs_farrow st{i};");
                    init.Add($"    rs_farrow_init(&st{i}, {b.Order}, n{i}, C{i}, {b.Inc}LL, {b.D2 ?? 0}LL, {b.D3 ?? 0}LL);");
                    blk.Add($"{{RS_FARROW, &st{i}}}");
                    break;
            }
        }

        c.Add($"static rs_block blocks[{blocks.Count}] = {{{string.Join(", ", blk)}}};");
        c.Add($"static int32_t buf_a[{cap}], buf_b[{cap}];");
        c.Add($"static rs_chain chain = {{{blocks.Count}, blocks, buf_a, buf_b, {cap}}};");
        c.AddRange([string.Empty, $"void {name}_init(void)", "{", .. init, "}", string.Empty,
            $"int {name}_process(const int32_t *in, int n, int32_t *out)", "{", "    return rs_chain_process(&chain, in, n, out);", "}", string.Empty]);
        WriteText(Path.Combine(dir, $"{name}.h"), string.Join("\n", h));
        WriteText(Path.Combine(dir, $"{name}.c"), string.Join("\n", c));
    }

    // ------------------------------------------------------------------ вариант с плавающей запятой (gen_c_core_f)

    private static void GenCoreF(FirmwareDesign design, string name, string dir)
    {
        CopyTemplate("resampler_f.h", dir);
        CopyTemplate("resampler_f.c", dir);
        Rational[] rates = DesignModel.StageRates(design);
        int cap = rates.Max(r => (int)Math.Ceiling(Block * r.Value) + 16);
        int outCap = (int)Math.Ceiling(Block * rates[^1].Value) + 16;
        string n = name.ToUpperInvariant() + "_F";
        string[] h =
        [
            $"/* Схема «{name}» в формате с плавающей запятой, сформирована srcsynth для сравнения затрат. */", $"#ifndef {n}_H", $"#define {n}_H",
            "#ifdef __cplusplus", "extern \"C\" {", "#endif", "#include \"resampler_f.h\"", $"#define {n}_BLOCK {Block}", $"#define {n}_OUT_MAX {outCap}",
            $"void {name}_f_init(void);", $"int {name}_f_process(const rs_real *in, int n, rs_real *out);", "#ifdef __cplusplus", "}", "#endif",
            "#endif", string.Empty,
        ];
        var c = new List<string> { $"#include \"{name}_f.h\"", string.Empty };
        var init = new List<string>();
        var blk = new List<string>();
        int i = 0;
        foreach (FirmwareBlock b in design.Blocks)
        {
            if (b.Type == "farrow")
            {
                c.Add(CArr($"n{i}", b.Nodes!.Select(v => (long)v), "int8_t"));
                c.Add(RArr($"C{i}", b.C!.SelectMany(r => r).Select(v => v / 65536.0)));
                c.Add($"static rsf_farrow st{i};");
                init.Add($"    rsf_farrow_init(&st{i}, {b.Order}, n{i}, C{i}, {b.Inc}LL, {b.D2 ?? 0}LL, {b.D3 ?? 0}LL);");
                blk.Add($"{{RSF_FARROW, &st{i}}}");
            }
            else
            {
                // ИГФ заменяются эквивалентными КИХ: K-кратная свертка прямоугольного окна, деленная на усиление
                (int p, int q, double[] hh, int off) = b.Type switch
                {
                    "cic_dec" => (1, b.R!.Value, Boxcar(b.R.Value, b.K!.Value, b.K.Value), b.R.Value - 1),
                    "cic_int" => (b.R!.Value, 1, Boxcar(b.R.Value, b.K!.Value, b.K.Value - 1), 0),
                    _ => (b.P!.Value, b.Q!.Value, b.H!.Select(v => v / 65536.0).ToArray(), 0),
                };
                int j = (hh.Length + p - 1) / p;
                double[] hp = [.. hh, .. new double[(j * p) - hh.Length]];
                c.Add(RArr($"h{i}", hp));
                c.Add($"static rs_real hist{i}[{j}];");
                c.Add($"static rsf_fir st{i};");
                init.Add($"    rsf_fir_init(&st{i}, {p}, {q}, {j}, h{i}, hist{i}, {off});");
                blk.Add($"{{RSF_FIR, &st{i}}}");
            }

            i++;
        }

        c.Add($"static rsf_block blocks[{blk.Count}] = {{{string.Join(", ", blk)}}};");
        c.Add($"static rs_real buf_a[{cap}], buf_b[{cap}];");
        c.Add($"static rsf_chain chain = {{{blk.Count}, blocks, buf_a, buf_b, {cap}}};");
        c.AddRange([string.Empty, $"void {name}_f_init(void)", "{", .. init, "}", string.Empty,
            $"int {name}_f_process(const rs_real *in, int n, rs_real *out)", "{", "    return rsf_chain_process(&chain, in, n, out);", "}", string.Empty]);
        WriteText(Path.Combine(dir, $"{name}_f.h"), string.Join("\n", h));
        WriteText(Path.Combine(dir, $"{name}_f.c"), string.Join("\n", c));
    }

    /// <summary>Импульсная характеристика K каскадов ИГФ длины R (целые), деленная на R^gainPower.</summary>
    private static double[] Boxcar(int r, int k, int gainPower)
    {
        long[] h = [1];
        for (int s = 0; s < k; s++)
        {
            var o = new long[h.Length + r - 1];
            for (int i = 0; i < h.Length; i++)
            {
                for (int j = 0; j < r; j++)
                {
                    o[i + j] += h[i];
                }
            }

            h = o;
        }

        long g = 1;
        for (int i = 0; i < gainPower; i++)
        {
            g *= r;
        }

        return [.. h.Select(v => v / (double)g)];
    }

    // ------------------------------------------------------------------ БИХ (звенья sos)

    private static void GenerateSos(FirmwareDesign design, string name, string lang, string outDir, string sub)
    {
        CopyTemplate("rs_sos.h", sub);
        CopyTemplate("rs_sos.c", sub);
        long[][] sos = design.Blocks[0].Sos!;
        string up = name.ToUpperInvariant();
        string[] h =
        [
            $"/* БИХ-фильтр «{name}» в Q16, сформирован DSPIIR ({design.Origin}). */", $"#ifndef {up}_H", $"#define {up}_H",
            "#ifdef __cplusplus", "extern \"C\" {", "#endif", "#include \"rs_sos.h\"", $"#define {up}_SECTIONS {sos.Length}",
            $"#define {up}_BLOCK {Block}", $"#define {up}_OUT_MAX {Block}",
            $"void {name}_init(void);", $"int {name}_process(const int32_t *in, int n, int32_t *out);", "#ifdef __cplusplus", "}", "#endif",
            "#endif", string.Empty,
        ];
        string[] c =
        [
            $"#include \"{name}.h\"", string.Empty,
            "/* b0, b1, b2, a1, a2 по звеньям, Q16 (a0 = 1) */",
            CArr("coef", sos.SelectMany(r => r)),
            $"static int64_t state[{4 * sos.Length}];", "static rs_sos filt;", string.Empty,
            $"void {name}_init(void)", "{", $"    rs_sos_init(&filt, {sos.Length}, coef, state);", "}", string.Empty,
            $"int {name}_process(const int32_t *in, int n, int32_t *out)", "{", "    return rs_sos_process(&filt, in, n, out);", "}", string.Empty,
        ];
        WriteText(Path.Combine(sub, $"{name}.h"), string.Join("\n", h));
        WriteText(Path.Combine(sub, $"{name}.c"), string.Join("\n", c));

        // Программа замера: тот же тестовый блок, что у схем передискретизации
        string body = lang switch
        {
            "c_pico_sdk" => "#include <stdio.h>\n#include \"pico/stdlib.h\"\n#include \"hardware/clocks.h\"\n#include \"{name}.h\"\n" +
                "static int32_t in[{NAME}_BLOCK], out[{NAME}_OUT_MAX];\nint main(void) {\n    stdio_init_all();\n    sleep_ms(2000);\n" +
                "    double mhz = clock_get_hz(clk_sys) / 1e6;\n    for (int i = 0; i < {NAME}_BLOCK; i++) in[i] = (i * 2731) % 65536 - 32768;\n" +
                "    {name}_init();\n    long long n_out = 0;\n    uint64_t t0 = time_us_64();\n" +
                "    for (int rep = 0; rep < 1000; rep++) n_out += {name}_process(in, {NAME}_BLOCK, out);\n" +
                "    printf(\"{name}: %.1f тактов на отсчет\\n\", (double)(time_us_64() - t0) * mhz / (double)n_out);\n" +
                "    while (1) tight_loop_contents();\n}\n",
            "c_arduino" => "#include \"{name}.h\"\nstatic int32_t in_buf[{NAME}_BLOCK], out_buf[{NAME}_OUT_MAX];\nvoid setup() {\n  Serial.begin(115200);\n  delay(2000);\n" +
                "  for (int i = 0; i < {NAME}_BLOCK; i++) in_buf[i] = (int32_t)((long)i * 2731L % 65536L) - 32768L;\n  {name}_init();\n" +
                "  long n_out = 0;\n  unsigned long t0 = micros();\n  for (int rep = 0; rep < 200; rep++) n_out += {name}_process(in_buf, {NAME}_BLOCK, out_buf);\n" +
                "  Serial.print(\"{name}: cycles/sample = \");\n  Serial.println((double)(micros() - t0) * (F_CPU / 1e6) / (double)n_out);\n}\nvoid loop() {}\n",
            "c_esp_idf" => "#include <stdio.h>\n#include \"esp_cpu.h\"\n#include \"{name}.h\"\nstatic int32_t in[{NAME}_BLOCK], out[{NAME}_OUT_MAX];\nvoid app_main(void) {\n" +
                "    for (int i = 0; i < {NAME}_BLOCK; i++) in[i] = (i * 2731) % 65536 - 32768;\n    {name}_init();\n    long long n_out = 0;\n" +
                "    uint32_t c0 = esp_cpu_get_cycle_count();\n    for (int rep = 0; rep < 100; rep++) n_out += {name}_process(in, {NAME}_BLOCK, out);\n" +
                "    printf(\"{name}: %.1f тактов на отсчет\\n\", (double)(esp_cpu_get_cycle_count() - c0) / (double)n_out);\n}\n",
            _ => string.Empty,
        };
        string? file = lang switch { "c_pico_sdk" or "c_esp_idf" => "main.c", "c_arduino" => $"{name}_bench.ino", _ => null };
        if (file != null)
        {
            WriteText(Path.Combine(sub, file), body.Replace("{name}", name).Replace("{NAME}", up));
        }

        if (lang == "c_pico_sdk")
        {
            WriteText(Path.Combine(outDir, "CMakeLists.txt"),
                $"cmake_minimum_required(VERSION 3.13)\ninclude(pico_sdk_import.cmake)\nproject({name}_bench C CXX ASM)\npico_sdk_init()\n" +
                $"add_executable({name}_bench main.c {name}.c rs_sos.c)\ntarget_compile_options({name}_bench PRIVATE -O2)\n" +
                $"target_link_libraries({name}_bench pico_stdlib)\npico_enable_stdio_usb({name}_bench 1)\npico_add_extra_outputs({name}_bench)\n");
        }
    }

    // ------------------------------------------------------------------ общие

    private static string CArr(string name, IEnumerable<long> vals, string ctype = "int32_t")
    {
        long[] v = [.. vals];
        return $"static RS_COEF_STORAGE {ctype} {name}[{v.Length}] = {{{string.Join(", ", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))}}};";
    }

    private static string RArr(string name, IEnumerable<double> vals)
    {
        double[] v = [.. vals];
        return $"static RS_COEF_STORAGE rs_real {name}[{v.Length}] = {{{string.Join(", ", v.Select(PyText.Repr))}}};";
    }

    private static void WriteText(string path, string text) =>
        File.WriteAllText(path, text.Replace("\n", NewLine), new UTF8Encoding(false));

    private static void CopyTemplate(string file, string dir)
    {
        using Stream s = Resource(file);
        using FileStream f = File.Create(Path.Combine(dir, file));
        s.CopyTo(f);
    }

    private static string Template(string file)
    {
        using var r = new StreamReader(Resource(file), new UTF8Encoding(false));
        return r.ReadToEnd();
    }

    private static Stream Resource(string file) =>
        typeof(FirmwareGenerator).Assembly.GetManifestResourceStream("Templates/" + file)
        ?? throw new InvalidOperationException($"Нет шаблона {file}.");
}
