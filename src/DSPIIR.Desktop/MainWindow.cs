using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AI.Charts.Avalonia;

namespace DSPIIR.Desktop;

/// <summary>
/// Главное окно: ввод ТЗ, вызов инструментов сервера DSPIIR по MCP, показ ответа. Расчетов в окне нет.
/// </summary>
public sealed class MainWindow : Window
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly McpConnection _mcp = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 4) };
    private readonly TextBox _log = Output(110);

    // Передискретизация
    private readonly TextBox _fs = Field("384000"), _ft = Field("44100"), _band = Field("20000");
    private readonly ComboBox _scheme = Combo("cic_corrector_farrow", "polyphase");
    private readonly TextBox _k = Field("4"), _o = Field("31"), _p = Field("3"), _dur = Field("1");
    private readonly ComboBox _signal = Combo("wide", "narrow");
    private readonly TextBox _resOut = Output();
    private readonly ChartViewControl[] _resCharts = [Plots.Control(), Plots.Control(), Plots.Control(), Plots.Control()];

    // БИХ
    private readonly ComboBox _bandType = Combo("lowpass", "highpass", "bandpass", "bandstop");
    private readonly ComboBox _family = Combo("elliptic", "chebyshev1", "chebyshev2", "butterworth", "bessel");
    private readonly TextBox _iirFs = Field("600"), _pass = Field("45"), _stop = Field("55"), _ripple = Field("1"), _atten = Field("40");
    private readonly TextBox _iirOut = Output();
    private readonly ChartViewControl[] _iirCharts = [Plots.Control(), Plots.Control(), Plots.Control(), Plots.Control()];

    // Код для платы
    private readonly ComboBox _what = Combo("передискретизация (вкладка 1)", "БИХ-фильтр (вкладка 2)");
    private readonly ComboBox _board = Combo("rp2040", "esp32", "esp32s3", "stm32f4", "atmega328p");
    private readonly ComboBox _lang = Combo("c_arduino", "c_pico_sdk", "c_esp_idf", "c_generic", "micropython");
    private readonly TextBox _modName = Field("syn384_441");
    private readonly TextBox _port = Field("COM8");
    private readonly TextBox _fwOut = Output();
    private string? _projectDir;

    public MainWindow()
    {
        Title = "DSPIIR: синтез фильтров и передискретизации (клиент MCP)";
        Width = 1280;
        Height = 1000;

        var tabs = new TabControl
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "Передискретизация", Content = ResamplingTab() },
                new TabItem { Header = "БИХ-фильтр", Content = IirTab() },
                new TabItem { Header = "Код для платы", Content = FirmwareTab() },
            },
        };

        var root = new DockPanel();
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);
        var logPanel = new StackPanel { Margin = new Thickness(8) };
        logPanel.Children.Add(new TextBlock { Text = "Журнал MCP (что клиент отправил серверу и что получил)", FontWeight = FontWeight.SemiBold });
        logPanel.Children.Add(_log);
        DockPanel.SetDock(logPanel, Dock.Bottom);
        root.Children.Add(logPanel);
        root.Children.Add(tabs);
        Content = root;

        _mcp.Log += line => Dispatcher.UIThread.Post(() => _log.Text += line + Environment.NewLine);
        Opened += async (_, _) => await Connect();
        Closed += async (_, _) => await _mcp.DisposeAsync();
    }

    private async Task Connect()
    {
        _status.Text = "Подключение к серверу DSPIIR...";
        try
        {
            await _mcp.ConnectAsync();
            _status.Text = "Сервер: " + _mcp.ServerDescription + ". Инструменты: " + string.Join(", ", _mcp.Tools.Select(t => t.Name));
        }
        catch (Exception ex)
        {
            _status.Text = "Нет подключения: " + ex.Message;
            _status.Foreground = Brushes.Firebrick;
        }
    }

    private Control ResamplingTab()
    {
        var form = Form(
            ("Исходная частота F_S, Гц", _fs), ("Целевая частота F_T, Гц", _ft), ("Полоса сигнала B, Гц", _band), ("Схема", _scheme),
            ("K, каскадов ИГФ", _k), ("O, коэффициентов корректора", _o), ("Степень Фэрроу", _p), ("Тестовый сигнал", _signal),
            ("Длительность, с", _dur));
        form.Children.Add(Button("Построить схему", async () => await RunResampler("resampler_design")));
        form.Children.Add(Button("Смоделировать (double и Q16)", async () => await RunResampler("resampler_simulate")));
        form.Children.Add(Button("Спектры входа и выхода", RunResamplerSpectra));
        return Split(form, _resOut, _resCharts);
    }

    private Control IirTab()
    {
        var form = Form(
            ("Вид полосы", _bandType), ("Частота дискретизации, Гц", _iirFs), ("Граница(ы) пропускания, Гц", _pass),
            ("Граница(ы) задерживания, Гц", _stop), ("Неравномерность, дБ", _ripple), ("Затухание, дБ", _atten), ("Тип для расчета", _family));
        form.Children.Add(Button("Сравнить порядки всех типов", RunIirOrder));
        form.Children.Add(Button("Рассчитать фильтр", RunIirDesign));
        form.Children.Add(Button("Анализ: АЧХ, ГВЗ, нули и полюсы", RunIirAnalyze));
        form.Children.Add(Button("Квантование Q16", RunIirQuantize));
        return Split(form, _iirOut, _iirCharts);
    }

    private async Task RunResampler(string tool)
    {
        var args = new Dictionary<string, object?>
        {
            ["scheme"] = Text(_scheme), ["sourceRate"] = Int(_fs), ["targetRate"] = Int(_ft), ["band"] = Num(_band),
            ["cicStages"] = Int(_k), ["correctorTaps"] = Int(_o), ["farrowOrder"] = Int(_p),
        };
        if (tool == "resampler_simulate")
        {
            args["signal"] = Text(_signal);
            args["duration"] = Num(_dur);
        }

        await Show(_resOut, tool, args, FormatResampler);
    }

    private Dictionary<string, object?> IirArgs() => new()
    {
        ["bandType"] = Text(_bandType), ["sampleRate"] = Num(_iirFs), ["passEdges"] = Nums(_pass), ["stopEdges"] = Nums(_stop),
        ["rippleDb"] = Num(_ripple), ["attenuationDb"] = Num(_atten),
    };

    private async Task RunIirOrder() => await Show(_iirOut, "iir_order", IirArgs(), FormatOrders);

    private async Task RunIirDesign()
    {
        Dictionary<string, object?> args = IirArgs();
        args["family"] = Text(_family);
        await Show(_iirOut, "iir_design", args, FormatIir);
    }

    private async Task RunResamplerSpectra()
    {
        var args = new Dictionary<string, object?>
        {
            ["scheme"] = Text(_scheme), ["sourceRate"] = Int(_fs), ["targetRate"] = Int(_ft), ["band"] = Num(_band),
            ["signal"] = Text(_signal), ["duration"] = Num(_dur),
        };
        JsonElement? r = await Show(_resOut, "signal_simulate", args, FormatSimulation);
        if (r is not JsonElement e)
        {
            return;
        }

        JsonElement si = e.GetProperty("inputSpectrum"), so = e.GetProperty("outputSpectrum"), sq = e.GetProperty("outputSpectrumQ16");
        Plots.Lines(_resCharts[0], "Спектр входа", "f, Гц", "дБ", ("вход", Plots.D(si.GetProperty("frequencies")), Plots.D(si.GetProperty("levelDb")), Plots.Blue));
        Plots.Lines(_resCharts[1], "Спектр выхода, double", "f, Гц", "дБ", ("double", Plots.D(so.GetProperty("frequencies")), Plots.D(so.GetProperty("levelDb")), Plots.Green));
        Plots.Lines(_resCharts[2], "Спектр выхода, Q16", "f, Гц", "дБ", ("Q16", Plots.D(sq.GetProperty("frequencies")), Plots.D(sq.GetProperty("levelDb")), Plots.Red));
        double[] h = Plots.D(e.GetProperty("outputHead")), hq = Plots.D(e.GetProperty("outputHeadQ16"));
        double[] n = [.. Enumerable.Range(0, h.Length).Select(i => (double)i)];
        Plots.Lines(_resCharts[3], "Первые отсчеты выхода", "отсчет", "", ("double", n, h, Plots.Green), ("Q16", n, hq, Plots.Red));
    }

    private async Task RunIirAnalyze()
    {
        Dictionary<string, object?> args = IirArgs();
        args["family"] = Text(_family);
        args["points"] = 1024;
        args["responseLength"] = 200;
        JsonElement? r = await Show(_iirOut, "filter_analyze", args, FormatAnalysis);
        if (r is not JsonElement e)
        {
            return;
        }

        double[] f = Plots.D(e.GetProperty("frequencies"));
        double[] mag = [.. Plots.D(e.GetProperty("magnitudeDb")).Select(v => Math.Max(v, -120))];
        Plots.Lines(_iirCharts[0], "АЧХ", "f, Гц", "дБ", ("АЧХ", f, mag, Plots.Blue));
        Plots.Lines(_iirCharts[1], "Групповая задержка", "f, Гц", "отсчетов", ("ГВЗ", f, Plots.D(e.GetProperty("groupDelaySamples")), Plots.Green));
        Plots.ZeroPole(_iirCharts[2], e.GetProperty("zeros"), e.GetProperty("poles"));
        double[] imp = Plots.D(e.GetProperty("impulse"));
        double[] k = [.. Enumerable.Range(0, imp.Length).Select(i => (double)i)];
        Plots.Lines(_iirCharts[3], "Импульсная и переходная характеристики", "отсчет", "",
            ("импульсная", k, imp, Plots.Blue), ("переходная", k, Plots.D(e.GetProperty("step")), Plots.Red));
    }

    private async Task RunIirQuantize()
    {
        Dictionary<string, object?> args = IirArgs();
        args["family"] = Text(_family);
        args["points"] = 1024;
        JsonElement? r = await Show(_iirOut, "filter_quantize", args, FormatQuantization);
        if (r is not JsonElement e)
        {
            return;
        }

        double[] f = Plots.D(e.GetProperty("frequencies"));
        Plots.Lines(_iirCharts[0], "АЧХ: double и коэффициенты Q16", "f, Гц", "дБ",
            ("double", f, [.. Plots.D(e.GetProperty("magnitudeDb")).Select(v => Math.Max(v, -120))], Plots.Blue),
            ("Q16", f, [.. Plots.D(e.GetProperty("magnitudeDbQuantized")).Select(v => Math.Max(v, -120))], Plots.Red));
    }

    private static string FormatSimulation(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("system").GetString()}; сигнал {r.GetProperty("signal").GetString()}");
        sb.AppendLine($"{F(r.GetProperty("inputRate").GetDouble(), "0.##")} Гц в {F(r.GetProperty("outputRate").GetDouble(), "0.##")} Гц, {G(r, "inputSamples")} в {G(r, "outputSamples")} отсчетов");
        sb.AppendLine($"ОСШ квантования Q16: {Db(r, "quantizationSnrDb")}; D_N = {r.GetProperty("quantizationNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine("Пики спектра выхода (Q16), Гц и дБ: " + string.Join("; ", r.GetProperty("outputSpectrumQ16").GetProperty("peaks").EnumerateArray()
            .Select(p => $"{F(p[0].GetDouble(), "0")} ({F(p[1].GetDouble(), "0.0")})")));
        sb.AppendLine($"Время расчета на сервере: {F(r.GetProperty("elapsedMilliseconds").GetDouble(), "0")} мс");
        return sb.ToString();
    }

    private static string FormatAnalysis(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("origin").GetString()}, звеньев {G(r, "sectionCount")}, Fs = {G(r, "sampleRate")} Гц");
        sb.AppendLine($"Устойчив: {(r.GetProperty("stable").GetBoolean() ? "да" : "нет")}, наибольший радиус полюса {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}");
        sb.AppendLine($"Наибольшее усиление {F(r.GetProperty("maxMagnitudeDb").GetDouble(), "0.000")} дБ, на нулевой частоте {F(r.GetProperty("dcGainDb").GetDouble(), "0.000")} дБ");
        if (r.GetProperty("check").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("check");
            sb.AppendLine($"ТЗ: неравномерность {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ, затухание {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ, выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Нулей {r.GetProperty("zeros").GetArrayLength()}, полюсов {r.GetProperty("poles").GetArrayLength()}; точек АЧХ {r.GetProperty("frequencies").GetArrayLength()}");
        return sb.ToString();
    }

    private static string FormatQuantization(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Арифметика {r.GetProperty("arithmetic").GetString()}, правила {r.GetProperty("rules").GetString()}, дробных разрядов {G(r, "fractionBits")}");
        sb.AppendLine($"Наибольшая ошибка коэффициента: {r.GetProperty("maxCoefficientError").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine($"Радиус полюса: double {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}, Q16 {F(r.GetProperty("maxPoleRadiusQuantized").GetDouble(), "0.000000")}; устойчив после квантования: {(r.GetProperty("stableQuantized").GetBoolean() ? "да" : "нет")}");
        sb.AppendLine($"Наибольшее отклонение АЧХ: {F(r.GetProperty("maxResponseDeviationDb").GetDouble(), "0.0000")} дБ");
        if (r.GetProperty("checkQuantized").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("checkQuantized");
            sb.AppendLine($"ТЗ после квантования: неравномерность {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ, затухание {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ, выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Выход на сигнале «{r.GetProperty("signal").GetString()}»: ОСШ квантования {Db(r, "outputSnrDb")}, D_N {r.GetProperty("outputNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine("Коэффициенты Q16 (целые):");
        foreach (JsonElement row in r.GetProperty("quantizedSos").EnumerateArray())
        {
            sb.AppendLine("  " + string.Join("  ", row.EnumerateArray().Select(v => v.GetInt64().ToString(CultureInfo.InvariantCulture).PadLeft(8))));
        }

        sb.AppendLine("Не проверено: " + string.Join("; ", r.GetProperty("notImplemented").EnumerateArray().Select(v => v.GetString())));
        return sb.ToString();
    }

    private Control FirmwareTab()
    {
        var form = Form(("Что генерировать", _what), ("Плата", _board), ("Язык и среда", _lang), ("Имя модуля", _modName), ("Порт платы", _port));
        form.Children.Add(Button("Оценить на плате", async () => await RunFirmware("firmware_estimate")));
        form.Children.Add(Button("Сгенерировать код", async () => await RunFirmware("firmware_generate")));
        form.Children.Add(Button("Собрать", RunBuild));
        form.Children.Add(Button("Сверить C с моделью (побитно)", async () => await RunFirmware("firmware_verify_host")));
        form.Children.Add(Button("Запустить на плате", async () => await RunFirmware("board_run")));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(_fwOut, 1);
        _fwOut.Margin = new Thickness(8);
        grid.Children.Add(form);
        grid.Children.Add(_fwOut);
        return grid;
    }

    /// <summary>Параметры схемы берутся из полей вкладок 1 и 2 (без пересчета).</summary>
    private Dictionary<string, object?> DesignArgs()
    {
        if (_what.SelectedIndex == 0)
        {
            return new Dictionary<string, object?>
            {
                ["scheme"] = Text(_scheme), ["sourceRate"] = Int(_fs), ["targetRate"] = Int(_ft), ["band"] = Num(_band),
                ["cicStages"] = Int(_k), ["correctorTaps"] = Int(_o), ["farrowOrder"] = Int(_p),
            };
        }

        return new Dictionary<string, object?>
        {
            ["family"] = Text(_family), ["bandType"] = Text(_bandType), ["sampleRate"] = Num(_iirFs), ["passEdges"] = Nums(_pass),
            ["stopEdges"] = Nums(_stop), ["rippleDb"] = Num(_ripple), ["iirAttenuationDb"] = Num(_atten),
        };
    }

    private async Task RunFirmware(string tool)
    {
        Dictionary<string, object?> args = DesignArgs();
        if (tool != "firmware_verify_host")
        {
            args["board"] = Text(_board);
        }

        if (tool == "firmware_generate")
        {
            args["language"] = Text(_lang);
            args["name"] = _modName.Text;
        }

        if (tool == "board_run")
        {
            args["name"] = _modName.Text;
            args["port"] = string.IsNullOrWhiteSpace(_port.Text) ? null : _port.Text.Trim();
        }

        if (tool == "firmware_verify_host")
        {
            args["name"] = _modName.Text;
            args["duration"] = _what.SelectedIndex == 0 ? 0.05 : 2.0;
            if (_what.SelectedIndex == 1)
            {
                args["tones"] = new[] { Num(_iirFs) * 0.02, Num(_iirFs) * 0.07, Num(_iirFs) * 0.25 };
            }
        }

        JsonElement? r = await Show(_fwOut, tool, args, FormatFirmware);
        if (tool == "firmware_generate" && r is JsonElement e)
        {
            _projectDir = e.GetProperty("outputDir").GetString();
        }
    }

    private async Task RunBuild()
    {
        if (_projectDir == null)
        {
            _fwOut.Text = "Сначала сгенерируйте код.";
            return;
        }

        await Show(_fwOut, "firmware_build", new Dictionary<string, object?>
        {
            ["outputDir"] = _projectDir, ["name"] = _modName.Text, ["language"] = Text(_lang), ["board"] = Text(_board),
        }, FormatFirmware);
    }

    private static string FormatFirmware(JsonElement r)
    {
        var sb = new StringBuilder();
        if (r.TryGetProperty("design", out JsonElement d))
        {
            sb.AppendLine("Схема: " + d.GetString());
        }

        if (r.TryGetProperty("blocks", out JsonElement blocks))
        {
            sb.AppendLine("Звенья: " + string.Join("; ", blocks.EnumerateArray().Select(b => string.Join(", ", b.EnumerateObject().Select(p => $"{p.Name} = {V(p.Value)}")))));
        }

        if (r.TryGetProperty("estimate", out JsonElement e))
        {
            sb.AppendLine($"Плата {e.GetProperty("board").GetString()}, {F(e.GetProperty("clockHz").GetDouble() / 1e6, "0")} МГц; вход {F(e.GetProperty("inputRate").GetDouble(), "0")} Гц, выход {F(e.GetProperty("outputRate").GetDouble(), "0.##")} Гц");
            JsonElement ops = e.GetProperty("operationsPerSecond");
            sb.AppendLine("Операций за 1 с: " + string.Join(", ", ops.EnumerateObject().Select(p => $"{p.Name} {F(p.Value.GetDouble() / 1e6, "0.###")} млн")));
            if (e.GetProperty("cyclesPerSecond").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Тактов: {F(e.GetProperty("cyclesPerSecond").GetDouble() / 1e6, "0.0")} млн за 1 с, {F(e.GetProperty("cyclesPerOutput").GetDouble(), "0")} на выходной отсчет; загрузка ядра {F(e.GetProperty("load").GetDouble() * 100, "0.0")} %");
                sb.AppendLine($"Предельная частота выходных отсчетов в реальном времени: {F(e.GetProperty("maxRealTimeOutputRate").GetDouble(), "0")} Гц");
            }
            else
            {
                sb.AppendLine("Такты не оцениваются: веса модели для этой платы не откалиброваны (" + e.GetProperty("weightsNote").GetString() + ")");
            }

            sb.AppendLine($"Память: ОЗУ {G(e, "ramBytes")} байт, флеш {G(e, "flashBytes")} байт");
        }

        if (r.TryGetProperty("files", out JsonElement files))
        {
            sb.AppendLine($"Папка: {r.GetProperty("outputDir").GetString()}");
            sb.AppendLine("Файлы: " + string.Join(", ", files.EnumerateArray().Select(f => f.GetString())));
        }

        if (r.TryGetProperty("toolchain", out JsonElement tc))
        {
            sb.AppendLine($"Сборка ({tc.GetString()}): {(r.GetProperty("ok").GetBoolean() ? "успешно" : "не выполнена")}, {F(r.GetProperty("seconds").GetDouble(), "0.0")} с");
            if (r.GetProperty("programBytes").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Программа {G(r, "programBytes")} байт флеш-памяти, статические данные {G(r, "dataBytes")} байт ОЗУ");
            }

            if (r.GetProperty("hint").ValueKind == JsonValueKind.String)
            {
                sb.AppendLine("Что нужно: " + r.GetProperty("hint").GetString());
            }

            sb.AppendLine(r.GetProperty("log").GetString());
        }

        if (r.TryGetProperty("result", out JsonElement br) && br.TryGetProperty("flash", out _))
        {
            sb.AppendLine("Запись: " + br.GetProperty("flash").GetString());
            if (!br.GetProperty("ok").GetBoolean())
            {
                sb.AppendLine("Не выполнено: " + br.GetProperty("error").GetString());
                return sb.ToString();
            }

            double c = br.GetProperty("cyclesPerOutput").GetDouble();
            sb.AppendLine($"Порт {br.GetProperty("port").GetString()}; на плате {F(c, "0")} тактов на выходной отсчет (Q16)" +
                (br.GetProperty("floatCyclesPerOutput").ValueKind == JsonValueKind.Number ? $", с плавающей запятой {F(br.GetProperty("floatCyclesPerOutput").GetDouble(), "0")}" : string.Empty));
            if (br.GetProperty("modelCyclesPerOutput").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Модель {F(br.GetProperty("modelCyclesPerOutput").GetDouble(), "0")} тактов, отличие от платы {F(br.GetProperty("modelDifference").GetDouble() * 100, "+0.0;-0.0")} %");
            }

            sb.AppendLine(br.GetProperty("bitExact").GetBoolean()
                ? $"Выход платы побитно совпадает с моделью DSPIIR: да ({G(br, "boardOutputs")} отсчетов, контрольная сумма {br.GetProperty("boardChecksum").GetString()})"
                : $"Выход платы с моделью не совпал: плата {br.GetProperty("boardChecksum").GetString()}, модель {br.GetProperty("modelChecksum").GetString()}");
            return sb.ToString();
        }

        if (r.TryGetProperty("result", out JsonElement v))
        {
            sb.AppendLine($"Входных отсчетов {G(r, "inputSamples")}; C выдал {G(v, "cSamples")}, модель {G(v, "modelSamples")}, сравнено {G(v, "compared")}");
            sb.AppendLine(v.GetProperty("bitExact").GetBoolean()
                ? "Побитное совпадение кода C с моделью DSPIIR: да"
                : $"Расхождение: первая выборка {V(v.GetProperty("firstMismatchIndex"))}, C {V(v.GetProperty("cValue"))}, модель {V(v.GetProperty("modelValue"))}, всего {G(v, "mismatches")}");
            sb.AppendLine("Компилятор: " + v.GetProperty("compiler").GetString());
        }

        return sb.ToString();
    }

    private async Task<JsonElement?> Show(TextBox target, string tool, Dictionary<string, object?> args, Func<JsonElement, string> format)
    {
        target.Text = $"Вызов {tool}...";
        target.Foreground = Brushes.Black;
        (bool isError, string text) = await _mcp.CallAsync(tool, args);
        if (isError)
        {
            target.Foreground = Brushes.Firebrick;
            // Пакет MCP добавляет к тексту ошибки служебную приставку «An error occurred invoking '…': »; человеку она не нужна.
            int cut = text.StartsWith("An error occurred invoking", StringComparison.Ordinal) ? text.IndexOf("': ", StringComparison.Ordinal) : -1;
            target.Text = "Сервер сообщил об ошибке:" + Environment.NewLine + (cut > 0 ? text[(cut + 3)..] : text);
            return null;
        }

        JsonElement root = JsonDocument.Parse(text).RootElement.Clone();
        target.Text = format(root);
        return root;
    }

    private static string FormatResampler(JsonElement r)
    {
        var sb = new StringBuilder();
        JsonElement sys = r.TryGetProperty("system", out JsonElement s) ? s : r;
        sb.AppendLine($"Схема {sys.GetProperty("scheme").GetString()}: {G(sys, "sourceRate")} Гц в {G(sys, "targetRate")} Гц, полоса {G(sys, "band")} Гц");
        sb.AppendLine();
        sb.AppendLine("Звенья:");
        foreach (JsonElement b in sys.GetProperty("blocks").EnumerateArray())
        {
            string prm = string.Join(", ", b.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {V(p.Value)}"));
            sb.AppendLine($"  {b.GetProperty("title").GetString()}: {prm}; {F(b.GetProperty("inputRate").GetDouble(), "0.##")} в {F(b.GetProperty("outputRate").GetDouble(), "0.##")} Гц");
        }

        JsonElement ops = sys.GetProperty("operationsPerSecond");
        JsonElement opq = sys.GetProperty("operationsPerSecondQ16");
        sb.AppendLine();
        sb.AppendLine($"За 1 с (double): умножений {F(ops.GetProperty("multiplications").GetDouble() / 1e6, "0.000")} млн, всего операций {F(ops.GetProperty("total").GetDouble() / 1e6, "0.000")} млн");
        sb.AppendLine($"За 1 с (Q16):    умножений {F(opq.GetProperty("multiplications").GetDouble() / 1e6, "0.000")} млн, сложений {F(opq.GetProperty("additions").GetDouble() / 1e6, "0.000")} млн");
        sb.AppendLine($"Задержка: {F(sys.GetProperty("delayOutputSamples").GetDouble(), "0.###")} выходных отсчетов");
        if (r.TryGetProperty("signal", out JsonElement sig))
        {
            sb.AppendLine();
            sb.AppendLine($"Сигнал {sig.GetString()}: {string.Join("; ", r.GetProperty("tones").EnumerateArray().Select(t => F(t.GetDouble() / 1000, "0.###")))} кГц, {G(r, "inputSamples")} в {G(r, "outputSamples")} отсчетов");
            sb.AppendLine($"ОСШ относительно стандартной схемы: {Db(r, "snrVsStandardDb")}");
            sb.AppendLine($"ОСШ относительно идеального сигнала: {Db(r, "snrVsIdealDb")}");
            sb.AppendLine($"D_N (шум квантования Q16, правила {r.GetProperty("q16Rules").GetString()}): {r.GetProperty("quantizationNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
            sb.AppendLine($"ОСШ квантования Q16: {Db(r, "quantizationSnrDb")}");
            sb.AppendLine($"Время расчета на сервере: {F(r.GetProperty("elapsedMilliseconds").GetDouble(), "0")} мс");
        }

        return sb.ToString();
    }

    private static string FormatOrders(JsonElement r)
    {
        var sb = new StringBuilder("Тип           Порядок  Звеньев  Частоты среза, Гц" + Environment.NewLine);
        foreach (JsonElement row in r.EnumerateArray())
        {
            string name = row.GetProperty("family").GetString()!.PadRight(14);
            if (row.GetProperty("order").ValueKind == JsonValueKind.Null)
            {
                sb.AppendLine($"{name}не подбирается: {row.GetProperty("error").GetString()}");
                continue;
            }

            string cut = string.Join("; ", row.GetProperty("cutoff").EnumerateArray().Select(c => F(c.GetDouble(), "0.###")));
            sb.AppendLine($"{name}{G(row, "filterOrder"),7}  {G(row, "sections"),7}  {cut}");
        }

        return sb.ToString();
    }

    private static string FormatIir(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("family").GetString()}, {r.GetProperty("bandType").GetString()}: порядок {G(r, "filterOrder")}, звеньев {G(r, "sectionCount")}, Fs = {G(r, "sampleRate")} Гц");
        sb.AppendLine($"Частоты среза: {string.Join("; ", r.GetProperty("cutoff").EnumerateArray().Select(c => F(c.GetDouble(), "0.####")))} Гц");
        if (r.GetProperty("check").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("check");
            sb.AppendLine($"Неравномерность в полосе: {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ; затухание: {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ");
            sb.AppendLine($"ТЗ выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Устойчив: {(r.GetProperty("stable").GetBoolean() ? "да" : "нет")}, наибольший радиус полюса {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}");
        JsonElement ops = r.GetProperty("operationsPerSample");
        sb.AppendLine($"На отсчет: умножений {G(ops, "multiplications")}, сложений {G(ops, "additions")}");
        sb.AppendLine();
        sb.AppendLine("Звенья SOS [b0, b1, b2, a0, a1, a2]:");
        foreach (JsonElement row in r.GetProperty("sos").EnumerateArray())
        {
            sb.AppendLine("  " + string.Join("  ", row.EnumerateArray().Select(v => v.GetDouble().ToString("+0.000000000;-0.000000000", Ru))));
        }

        return sb.ToString();
    }

    private static string Db(JsonElement r, string name) =>
        r.GetProperty(name).ValueKind == JsonValueKind.Null ? "точное совпадение (эталон)" : F(r.GetProperty(name).GetDouble(), "0.000") + " дБ";

    private static string F(double v, string fmt) => v.ToString(fmt, Ru);

    private static string G(JsonElement e, string name) => V(e.GetProperty(name));

    private static string V(JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0.######", Ru) : v.ToString();

    private static string Text(ComboBox c) => (string)c.SelectedItem!;

    private static double Num(TextBox t) => double.Parse(t.Text!.Replace(',', '.').Trim(), CultureInfo.InvariantCulture);

    private static int Int(TextBox t) => (int)Num(t);

    private static double[] Nums(TextBox t) => [.. t.Text!.Split(';', ' ').Where(s => s.Length > 0).Select(s => double.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture))];

    private static TextBox Field(string value) => new() { Text = value, Width = 180 };

    private static ComboBox Combo(params string[] items) => new() { ItemsSource = items, SelectedIndex = 0, Width = 180 };

    private static TextBox Output(double height = double.NaN) => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Courier New, monospace"),
        Height = height, MinHeight = 120,
    };

    private static StackPanel Form(params (string Label, Control Input)[] rows)
    {
        var panel = new StackPanel { Margin = new Thickness(8), Spacing = 6, Width = 410 };
        foreach ((string label, Control input) in rows)
        {
            var line = new DockPanel();
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 215 };
            line.Children.Add(l);
            line.Children.Add(input);
            panel.Children.Add(line);
        }

        return panel;
    }

    private static Button Button(string text, Func<Task> action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try
            {
                await action();
            }
            catch (FormatException)
            {
                b.Content = text + " (проверьте числа)";
            }
            finally
            {
                b.IsEnabled = true;
            }
        };
        return b;
    }

    private static Control Split(Control left, TextBox text, ChartViewControl[] charts)
    {
        var plots = new Grid { RowDefinitions = new RowDefinitions("*,*"), ColumnDefinitions = new ColumnDefinitions("*,*") };
        for (int i = 0; i < charts.Length; i++)
        {
            Grid.SetRow(charts[i], i / 2);
            Grid.SetColumn(charts[i], i % 2);
            plots.Children.Add(charts[i]);
        }

        var right = new Grid { RowDefinitions = new RowDefinitions("230,*"), Margin = new Thickness(8) };
        Grid.SetRow(plots, 1);
        right.Children.Add(text);
        right.Children.Add(plots);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }
}
