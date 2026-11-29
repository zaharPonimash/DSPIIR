using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AI.Charts.Avalonia;

namespace DSPIIR.Desktop;

/// <summary>Вкладки «Тракт ПЧД» и «Код для платы».</summary>
public sealed partial class MainWindow
{
    // Тракт ПЧД
    private readonly TextBox _fs = Field("384000"), _ft = Field("44100"), _band = Field("20000");
    private readonly ComboBox _scheme = Choice(("cic_corrector_farrow", "ИГФ + корректор + Фэрроу"), ("polyphase", "Полифазный КИХ P/Q (стандартная)"));
    private readonly TextBox _k = Field("4"), _o = Field("31"), _p = Field("3"), _dur = Field("1");
    private readonly ComboBox _signal = Choice(("wide", "Широкополосный (Ш), 5 тонов"), ("narrow", "Узкополосный (У), 5 тонов"));
    private readonly TextBox _resOut = Output();
    private readonly SchemeView _resScheme = new();
    private readonly ChartViewControl[] _resCharts = [Plots.Control(), Plots.Control(), Plots.Control(), Plots.Control()];

    // Код для платы
    private readonly ComboBox _what = Choice(("resampler", "Тракт ПЧД с вкладки «Тракт ПЧД»"), ("filter", "Фильтр проекта с вкладки «Фильтр»"));
    private readonly ComboBox _board = Choice(("rp2040", "Raspberry Pi Pico (RP2040)"), ("esp32", "ESP32"), ("esp32s3", "ESP32-S3"),
        ("stm32f4", "STM32F4 (Cortex-M4F)"), ("atmega328p", "Arduino Uno (ATmega328P)"));
    private readonly ComboBox _lang = Choice(("c_pico_sdk", "C, Pico SDK (CMake)"), ("c_arduino", "C, Arduino (скетч .ino)"), ("c_esp_idf", "C, ESP-IDF"),
        ("c_generic", "C, переносимый (любой компилятор)"), ("micropython", "MicroPython"));
    private readonly TextBox _modName = new() { Text = "syn384_441", Width = 230 };
    private readonly TextBox _port = new() { Text = "COM8", Width = 230 };
    private readonly SchemeView _fwScheme = new() { MinHeight = 140 };
    private readonly SpecView _fwSpec = new();
    private readonly CodeView _fwCode = new();
    private readonly TextBox _fwOut = Output();
    private readonly TabControl _fwTabs = new();
    private string? _projectDir;

    #region Тракт ПЧД

    private Control ResamplingTab()
    {
        var form = Form(
            ("Исходная частота F_S, Гц", _fs, "Частота отсчетов на входе тракта (например АЦП 384 кГц)."),
            ("Целевая частота F_T, Гц", _ft, "Частота отсчетов на выходе (например 44 100 Гц)."),
            ("Полоса сигнала B, Гц", _band, "Полоса полезного сигнала, которую тракт должен сохранить."),
            ("Схема", _scheme, "Структура тракта: ИГФ + корректор + Фэрроу (методология диссертации) или стандартный полифазный КИХ."),
            ("K, каскадов ИГФ", _k, "Порядок интегрально-гребенчатого фильтра (только для схемы с ИГФ)."),
            ("O, коэффициентов корректора", _o, "Длина КИХ-корректора спада АЧХ ИГФ, нечетное."),
            ("p, степень Фэрроу", _p, "Степень полинома Лагранжа в фильтре Фэрроу: 1, 3 или 5."),
            ("Тестовый сигнал", _signal, "Сигнал для моделирования: тоны в полосе B, как в главе 2 диссертации."),
            ("Длительность, с", _dur, "Длина тестового сигнала."));
        form.Children.Add(new TextBlock { Text = "Действия", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        form.Children.Add(Button("Построить схему", async () => await RunResampler("resampler_design"),
            "Звенья тракта, частоты между ними, число операций и задержка; схема рисуется справа."));
        form.Children.Add(Button("Смоделировать (double и Q16)", async () => await RunResampler("resampler_simulate"),
            "Прогнать тестовый сигнал: ОСШ относительно стандартной схемы и идеального сигнала, шум квантования Q16."));
        form.Children.Add(Button("Спектры входа и выхода", RunResamplerSpectra, "Спектры сигнала до и после тракта в double и Q16."));

        var plots = new Grid { RowDefinitions = new RowDefinitions("*,*"), ColumnDefinitions = new ColumnDefinitions("*,*") };
        for (int i = 0; i < _resCharts.Length; i++)
        {
            Grid.SetRow(_resCharts[i], i / 2);
            Grid.SetColumn(_resCharts[i], i % 2);
            plots.Children.Add(_resCharts[i]);
        }

        var right = new Grid { RowDefinitions = new RowDefinitions("170,190,*"), Margin = new Thickness(8) };
        Grid.SetRow(_resOut, 1);
        Grid.SetRow(plots, 2);
        right.Children.Add(Framed(_resScheme));
        right.Children.Add(_resOut);
        right.Children.Add(plots);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(form);
        grid.Children.Add(right);
        return grid;
    }

    private static Control Framed(Control c) => new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = c, Margin = new Thickness(0, 0, 0, 6) };

    private Dictionary<string, object?> ResamplerArgs() => new()
    {
        ["scheme"] = Text(_scheme), ["sourceRate"] = Int(_fs), ["targetRate"] = Int(_ft), ["band"] = Num(_band),
        ["cicStages"] = Int(_k), ["correctorTaps"] = Int(_o), ["farrowOrder"] = Int(_p),
    };

    private string ResamplerSpecLine() =>
        $"ТЗ: F_S = {SchemeView.Hz(Num(_fs))}, F_T = {SchemeView.Hz(Num(_ft))}, полоса сигнала B = {SchemeView.Hz(Num(_band))}; схема {Text(_scheme)}" +
        (Text(_scheme) == "cic_corrector_farrow" ? $", K = {_k.Text}, O = {_o.Text}, p = {_p.Text}" : string.Empty);

    private async Task RunResampler(string tool)
    {
        Dictionary<string, object?> args = ResamplerArgs();
        if (tool == "resampler_simulate")
        {
            args["signal"] = Text(_signal);
            args["duration"] = Num(_dur);
        }

        JsonElement? r = await Show(_resOut, tool, args, FormatResampler);
        if (r is JsonElement e)
        {
            JsonElement sys = e.TryGetProperty("system", out JsonElement s) ? s : e;
            _resScheme.Show(SchemeView.FromJson(sys.GetProperty("blocks")), ResamplerSpecLine());
        }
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

    #endregion

    #region Код для платы

    private Control FirmwareTab()
    {
        var form = Form(
            ("Что переводить в код", _what, "Схема берется с другой вкладки как есть: тракт передискретизации или рассчитанный фильтр."),
            ("Плата", _board, "Микроконтроллер, под который оценивается нагрузка и собирается программа."),
            ("Язык и среда", _lang, "В каком виде получить программу. Pico SDK и Arduino собираются здесь же кнопкой «Собрать»."),
            ("Имя кода", _modName, "Латиница, цифры и «_». Из него получатся файлы <имя>.c и <имя>.h и функции <имя>_init(), <имя>_process()."),
            ("COM-порт платы", _port, "Нужен только для «Запустить на плате»; порт должен быть разрешен в settings.json."));
        form.Children.Add(new TextBlock { Text = "Действия по порядку", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        form.Children.Add(Button("1. Оценить на плате", async () => await RunFirmware("firmware_estimate"),
            "Без генерации: сколько тактов и памяти займет схема и успевает ли плата в реальном времени."));
        form.Children.Add(Button("2. Сгенерировать код", async () => await RunFirmware("firmware_generate"),
            "Сформировать файлы программы; код откроется на вкладке «Код» с подсветкой."));
        form.Children.Add(Button("3. Собрать", RunBuild,
            "Скомпилировать сгенерированный проект на этом компьютере (сервер сам находит компилятор, SDK, CMake)."));
        form.Children.Add(Button("4. Сверить C с моделью (побитно)", async () => await RunFirmware("firmware_verify_host"),
            "Собрать код C для компьютера, прогнать тестовый сигнал и сравнить с моделью DSPIIR отсчет в отсчет."));
        form.Children.Add(Button("5. Запустить на плате", async () => await RunFirmware("board_run"),
            "Записать программу замера на подключенную плату, получить такты и проверить выход платы по контрольной сумме."));

        _fwOut.Margin = new Thickness(0);
        _fwTabs.ItemsSource = new[]
        {
            new TabItem { Header = "Спецификация", Content = _fwSpec },
            new TabItem { Header = "Код", Content = _fwCode },
            new TabItem { Header = "Сборка и проверка", Content = _fwOut },
        };
        _fwSpec.Message("Нажмите «Оценить на плате» или «Сгенерировать код»: здесь появится спецификация схемы — ТЗ, звенья, оценка на плате и память.");

        var right = new Grid { RowDefinitions = new RowDefinitions("160,*"), Margin = new Thickness(8) };
        Grid.SetRow(_fwTabs, 1);
        right.Children.Add(Framed(_fwScheme));
        right.Children.Add(_fwTabs);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(form);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>Схема для кода: тракт с вкладки «Тракт ПЧД» или звенья фильтра проекта.</summary>
    private Dictionary<string, object?>? DesignArgs()
    {
        if (_what.SelectedIndex == 0)
        {
            return ResamplerArgs();
        }


        if (_project == null || _filter is not JsonElement f)
        {
            _fwSpec.Message("Нет фильтра проекта: создайте проект и рассчитайте фильтр на вкладке «Фильтр».", true);
            return null;
        }

        return f.TryGetProperty("h", out JsonElement h)
            ? new Dictionary<string, object?> { ["sampleRate"] = (double)_project.Fd, ["firTaps"] = h }
            : new Dictionary<string, object?> { ["sampleRate"] = (double)_project.Fd, ["sos"] = f.GetProperty("sos") };
    }

    private string SpecLine() => _what.SelectedIndex == 0
        ? ResamplerSpecLine()
        : _spec is FilterSpec s
            ? $"ТЗ: {_filterTitle}, Fd = {_project?.Fd} Гц, пропускание {Ui.Join(s.PassEdges)} Гц, задерживание {Ui.Join(s.StopEdges)} Гц, {s.RippleDb} дБ / {s.AttenuationDb} дБ"
            : $"Фильтр проекта: {_filterTitle}";

    private async Task RunFirmware(string tool)
    {
        if (DesignArgs() is not { } args)
        {
            return;
        }

        if (tool != "firmware_verify_host")
        {
            args["board"] = Text(_board);
        }

        if (tool is "firmware_generate" or "board_run" or "firmware_verify_host")
        {
            args["name"] = _modName.Text;
        }

        if (tool == "firmware_generate")
        {
            args["language"] = Text(_lang);
        }

        if (tool == "board_run")
        {
            args["port"] = string.IsNullOrWhiteSpace(_port.Text) ? null : _port.Text.Trim();
        }

        if (tool == "firmware_verify_host")
        {
            args["duration"] = _what.SelectedIndex == 0 ? 0.05 : 2.0;
            if (_what.SelectedIndex == 1 && _project != null)
            {
                args["tones"] = new[] { _project.Fd * 0.02, _project.Fd * 0.07, _project.Fd * 0.25 };
            }
        }

        bool toSpec = tool is "firmware_estimate" or "firmware_generate";
        if (!toSpec)
        {
            _fwTabs.SelectedIndex = 2;
        }

        JsonElement? r = await Show(_fwOut, tool, args, FormatFirmware);
        if (r is not JsonElement e)
        {
            if (toSpec)
            {
                _fwSpec.Message(_fwOut.Text ?? string.Empty, true);
            }

            return;
        }

        JsonElement blocks = e.TryGetProperty("blocks", out JsonElement b) ? b : default;
        if (blocks.ValueKind == JsonValueKind.Array)
        {
            _fwScheme.Show(SchemeView.FromJson(blocks), SpecLine());
        }

        if (toSpec)
        {
            _fwSpec.Show(Specification(e));
        }

        if (tool == "firmware_generate")
        {
            _projectDir = e.GetProperty("outputDir").GetString();
            _fwCode.Show(e.GetProperty("sources"), (_modName.Text ?? string.Empty) + ".c");
            _fwTabs.SelectedIndex = 1;
        }
        else if (toSpec)
        {
            _fwTabs.SelectedIndex = 0;
        }
    }

    private async Task RunBuild()
    {
        _fwTabs.SelectedIndex = 2;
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

    /// <summary>Спецификация схемы по ответу сервера: ТЗ, звенья, плата, память, проект.</summary>
    private List<(string, IEnumerable<(string, string)>)> Specification(JsonElement r)
    {
        var spec = new List<(string, IEnumerable<(string, string)>)>();
        var tz = new List<(string, string)>();
        if (_what.SelectedIndex == 0)
        {
            tz.Add(("Исходная частота F_S", SchemeView.Hz(Num(_fs))));
            tz.Add(("Целевая частота F_T", SchemeView.Hz(Num(_ft))));
            tz.Add(("Полоса сигнала B", SchemeView.Hz(Num(_band))));
            tz.Add(("Схема", Text(_scheme) + (Text(_scheme) == "cic_corrector_farrow" ? $" (K = {_k.Text}, O = {_o.Text}, p = {_p.Text})" : string.Empty)));
        }
        else
        {
            tz.Add(("Фильтр", _filterTitle));
            tz.Add(("Частота дискретизации", _project?.Fd + " Гц"));
            if (_spec is FilterSpec s)
            {
                tz.Add(("Граница(ы) пропускания", Ui.Join(s.PassEdges) + " Гц"));
                tz.Add(("Граница(ы) задерживания", Ui.Join(s.StopEdges) + " Гц"));
                tz.Add(("Неравномерность / затухание", $"{s.RippleDb} дБ / {s.AttenuationDb} дБ"));
            }
        }

        spec.Add(("Техническое задание", tz));

        if (r.TryGetProperty("blocks", out JsonElement blocks))
        {
            var rows = new List<(string, string)> { ("Структура", r.GetProperty("design").GetString() ?? string.Empty) };
            int i = 1;
            foreach (SchemeBlock b in SchemeView.FromJson(blocks))
            {
                rows.Add(($"{i++}. {b.Title}", $"{b.Parameters}; {SchemeView.Hz(b.InputRate)} → {SchemeView.Hz(b.OutputRate)}"));
            }

            spec.Add(("Схема (звенья в Q16)", rows));
        }

        if (r.TryGetProperty("estimate", out JsonElement e))
        {
            var rows = new List<(string, string)>
            {
                ("Плата", $"{e.GetProperty("board").GetString()}, {F(e.GetProperty("clockHz").GetDouble() / 1e6, "0")} МГц"),
                ("Частоты отсчетов", $"вход {SchemeView.Hz(e.GetProperty("inputRate").GetDouble())}, выход {SchemeView.Hz(e.GetProperty("outputRate").GetDouble())}"),
                ("Операций за 1 с", string.Join(", ", e.GetProperty("operationsPerSecond").EnumerateObject().Select(p => $"{p.Name} {F(p.Value.GetDouble() / 1e6, "0.###")} млн"))),
            };
            if (e.GetProperty("cyclesPerSecond").ValueKind == JsonValueKind.Number)
            {
                double load = e.GetProperty("load").GetDouble();
                rows.Add(("Тактов на выходной отсчет", F(e.GetProperty("cyclesPerOutput").GetDouble(), "0")));
                rows.Add(("Загрузка ядра", F(load * 100, "0.0") + " %" + (load > 1 ? " — не укладывается в реальное время" : string.Empty)));
                rows.Add(("Предельная частота выхода в реальном времени", SchemeView.Hz(e.GetProperty("maxRealTimeOutputRate").GetDouble())));
            }
            else
            {
                rows.Add(("Такты", "не оцениваются: " + e.GetProperty("weightsNote").GetString()));
            }

            rows.Add(("ОЗУ (состояние и буферы)", G(e, "ramBytes") + " байт"));
            rows.Add(("Флеш (таблицы коэффициентов)", G(e, "flashBytes") + " байт"));
            spec.Add(("Оценка на плате (модель тактов 2.25)", rows));
        }

        if (r.TryGetProperty("files", out JsonElement files))
        {
            spec.Add(("Проект", new List<(string, string)>
            {
                ("Язык и среда", r.GetProperty("language").GetString() ?? string.Empty),
                ("Папка", r.GetProperty("outputDir").GetString() ?? string.Empty),
                ("Файлы", string.Join(", ", files.EnumerateArray().Select(f => f.GetString()))),
            }));
        }

        return spec;
    }

    #endregion
}
