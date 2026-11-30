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
    private readonly ComboBox _signal = Choice(("band", "Пять тонов в полосе B"), ("wide", "Широкополосный (Ш), до 19,5 кГц"), ("narrow", "Узкополосный (У), до 3,9 кГц"));
    private readonly TextBox _resOut = Output();
    private readonly SchemeView _resScheme = new();
    private readonly ChartViewControl[] _resCharts = [Plots.Control(), Plots.Control(), Plots.Control(), Plots.Control()];
    private readonly TextBox _snr = Field("60"), _maxLoad = Field("0.8");
    private readonly ComboBox _synBoard = Choice(("rp2040", "Raspberry Pi Pico (RP2040)"), ("stm32f4", "STM32F4 (Cortex-M4F)"), ("esp32", "ESP32"),
        ("esp32s3", "ESP32-S3"), ("atmega328p", "Arduino Uno (ATmega328P)"));
    private JsonElement? _synth;

    /// <summary>Какой тракт сейчас показан на вкладке «Тракт ПЧД»: synth (синтезированный) или resampler (ручная схема); null — тракта еще нет.</summary>
    private string? _tractSource;

    // Код для платы
    private readonly ComboBox _what = Choice(("tract", "Тракт с вкладки «Тракт ПЧД»"), ("filter", "Фильтр проекта с вкладки «Фильтр»"));

    /// <summary>Что переводится в код: фильтр проекта либо тракт, показанный на вкладке «Тракт ПЧД» (синтезированный или ручной).</summary>
    private string What() => Text(_what) == "filter" ? "filter" : _tractSource ?? "synth";

    private readonly ComboBox _board = Choice(("rp2040", "Raspberry Pi Pico (RP2040)"), ("esp32", "ESP32"), ("esp32s3", "ESP32-S3"),
        ("stm32f4", "STM32F4 (Cortex-M4F)"), ("atmega328p", "Arduino Uno (ATmega328P)"));
    private readonly ComboBox _lang = Choice(("c_pico_sdk", "C, Pico SDK (CMake)"), ("c_arduino", "C, Arduino (скетч .ino)"), ("c_esp_idf", "C, ESP-IDF"),
        ("c_generic", "C, переносимый (любой компилятор)"), ("micropython", "MicroPython"));
    private readonly TextBox _modName = new() { Text = "syn384_441" };
    private readonly TextBox _port = new() { Text = "COM8" };
    private readonly SchemeView _fwScheme = new() { MinHeight = 140 };
    private readonly SpecView _fwSpec = new();
    private readonly CodeView _fwCode = new();
    private readonly TextBox _fwOut = Output();
    private readonly TabControl _fwTabs = new();
    private string? _projectDir;

    #region Тракт ПЧД

    private Control ResamplingTab()
    {
        var tz = Form(
            ("Исходная частота F_S, Гц", _fs, "Частота отсчетов на входе тракта (например АЦП 384 кГц)."),
            ("Целевая частота F_T, Гц", _ft, "Частота отсчетов на выходе (например 44 100 Гц)."),
            ("Полоса сигнала B, Гц", _band, "Полоса полезного сигнала, которую тракт должен сохранить."),
            ("Требуемое ОСШ, дБ", _snr, "Качество тракта: отношение сигнал/шум выхода относительно идеального сигнала."),
            ("Плата", _synBoard, "Вычислитель: по его ОЗУ, флеш-памяти и тактам отсеиваются и ранжируются варианты."),
            ("Допустимая загрузка", _maxLoad, "Доля производительности ядра, которую может занять тракт (0,8 — 80 %)."));
        tz.Children.Insert(0, Look.Title("Синтез тракта по ТЗ"));
        tz.Children.Insert(1, Look.Hint("Программа сама подберет структуру и параметры тракта под требования и плату (методология п. 2.5)."));
        tz.Children.Add(Look.Primary(Button("Сгенерировать оптимальный тракт", RunSynthesis,
            "Перебор структур и параметров, отсев по правилам 1 и 2, моделирование в Q16, отсев по памяти и загрузке, проверка лучших; " +
            "выбирается самый дешевый на плате вариант, выполняющий ТЗ.")));

        var form = Form(
            ("Схема", _scheme, "Структура тракта: ИГФ + корректор + Фэрроу (методология диссертации) или стандартный полифазный КИХ."),
            ("K, каскадов ИГФ", _k, "Порядок интегрально-гребенчатого фильтра (только для схемы с ИГФ)."),
            ("O, коэффициентов корректора", _o, "Длина КИХ-корректора спада АЧХ ИГФ, нечетное."),
            ("p, степень Фэрроу", _p, "Степень полинома Лагранжа в фильтре Фэрроу: 1, 3 или 5."),
            ("Тестовый сигнал", _signal, "Тоны в полосе B показывают сам тракт. Тоны вне полосы (Ш при B = 4 кГц) дают в спектре выхода зеркальные составляющие."),
            ("Длительность, с", _dur, "Длина тестового сигнала."));
        form.Children.Add(Look.Section("Действия"));
        form.Children.Add(Button("Построить схему", async () => await RunResampler("resampler_design"),
            "Звенья тракта, частоты между ними, число операций и задержка; схема рисуется справа."));
        form.Children.Add(Button("Смоделировать (double и Q16)", async () => await RunResampler("resampler_simulate"),
            "Прогнать тестовый сигнал: ОСШ относительно стандартной схемы и идеального сигнала, шум квантования Q16."));
        form.Children.Add(Button("Спектры входа и выхода", RunResamplerSpectra, "Спектры сигнала до и после тракта в double и Q16."));
        form.Children.Insert(0, Look.Title("Ручная схема"));
        form.Children.Insert(1, Look.Hint("Свои структура и параметры; частоты F_S, F_T и полоса B — из формы выше."));
        var left = new ScrollViewer { Content = new StackPanel { Children = { Look.Card(tz, 16), Look.Card(form, 16) } }, Margin = new Thickness(0, 4, 0, 0) };

        // Графики: два на два; в узком окне (открыт ассистент) — один под другим с прокруткой
        var plotGrid = new Grid();
        Border[] cards = [.. _resCharts.Select(c => Look.Card(c, 6))];
        plotGrid.Children.AddRange(cards);
        var plots = new ScrollViewer { Content = plotGrid };
        bool? narrowNow = null;
        void Arrange(bool narrow)
        {
            if (narrowNow == narrow)
            {
                return;
            }

            narrowNow = narrow;
            plotGrid.RowDefinitions = new RowDefinitions(narrow ? "300,300,300,300" : "*,*");
            plotGrid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
            plots.VerticalScrollBarVisibility = narrow ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            for (int i = 0; i < cards.Length; i++)
            {
                Grid.SetRow(cards[i], narrow ? i : i / 2);
                Grid.SetColumn(cards[i], narrow ? 0 : i % 2);
            }
        }

        Arrange(false);
        plots.SizeChanged += (_, e) => Arrange(e.NewSize.Width < 620);

        Border outCard = Look.Card(_resOut, 4);
        var right = new Grid { RowDefinitions = new RowDefinitions("180,190,*"), Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(outCard, 1);
        Grid.SetRow(plots, 2);
        _resScheme.BlockClicked += i => OpenBlock(i, ShownTractArgs(), "тракт ПЧД");
        right.Children.Add(Framed(_resScheme));
        right.Children.Add(outCard);
        right.Children.Add(plots);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>Синтез тракта на сервере: схема выбранного варианта, протокол, график «ОСШ — такты» по всем смоделированным вариантам.</summary>
    public async Task RunSynthesis()
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceRate"] = Int(_fs), ["targetRate"] = Int(_ft), ["band"] = Int(_band), ["snrDb"] = Num(_snr), ["board"] = Text(_synBoard),
            ["language"] = "c_generic", ["maxLoad"] = Num(_maxLoad),
        };
        _resOut.Text = "Синтез: перебор вариантов и моделирование, до минуты...";
        JsonElement? r = await Show(_resOut, "resampler_synthesize", args, FormatSynthesis);
        if (r is not JsonElement e)
        {
            return;
        }

        _synth = e;
        if (e.GetProperty("chosen").ValueKind == JsonValueKind.Object)
        {
            _tractSource = "synth";
        }

        string tzLine = $"ТЗ: F_S = {SchemeView.Hz(Num(_fs))}, F_T = {SchemeView.Hz(Num(_ft))}, B = {SchemeView.Hz(Num(_band))}, ОСШ ≥ {_snr.Text} дБ, плата {Text(_synBoard)}";
        if (e.GetProperty("chosen").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = e.GetProperty("chosen");
            _resScheme.Show(SchemeView.FromJson(e.GetProperty("blocks")), tzLine + $"; выбрана {c.GetProperty("structure").GetString()} " +
                string.Join(", ", c.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {p.Value}")) +
                $", ОСШ {F(c.GetProperty("snrDb").GetDouble(), "0.0")} дБ" +
                (c.GetProperty("load").ValueKind == JsonValueKind.Number ? $", загрузка {F(c.GetProperty("load").GetDouble() * 100, "0")} %" : string.Empty));
        }
        else
        {
            _resScheme.Show([], tzLine + " — " + e.GetProperty("result").GetString());
        }

        DrawSynthesis(e);
    }

    /// <summary>ОСШ и такты (или умножения) всех смоделированных вариантов; требование ОСШ — горизонтальной линией.</summary>
    private void DrawSynthesis(JsonElement e)
    {
        JsonElement[] sim = [.. e.GetProperty("simulated").EnumerateArray()];
        bool cycles = sim.Any(s => s.GetProperty("cyclesPerSecond").ValueKind == JsonValueKind.Number);
        double X(JsonElement s) => cycles ? s.GetProperty("cyclesPerSecond").GetDouble() / 1e6 : s.GetProperty("operationsPerSecond").GetProperty("mul_q16").GetDouble() / 1e6;
        double req = e.GetProperty("spec").GetProperty("snrDb").GetDouble();
        JsonElement[] ok = [.. sim.Where(s => s.GetProperty("meetsSnr").GetBoolean())], bad = [.. sim.Where(s => !s.GetProperty("meetsSnr").GetBoolean())];
        var series = new List<(string, double[], double[], SkiaSharp.SKColor)>
        {
            ("ниже требования", [.. bad.Select(X)], [.. bad.Select(s => s.GetProperty("snrDb").GetDouble())], Plots.Red),
            ("выполняют ТЗ", [.. ok.Select(X)], [.. ok.Select(s => s.GetProperty("snrDb").GetDouble())], Plots.Green),
        };
        if (e.GetProperty("chosen").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = e.GetProperty("chosen");
            series.Add(("выбрана", [X(c)], [c.GetProperty("snrDb").GetDouble()], Plots.Blue));
        }

        double[] xs = [.. sim.Select(X)];
        if (xs.Length > 0)
        {
            series.Add(($"требование {req} дБ", [xs.Min(), xs.Max()], [req, req], Plots.Orange));
        }

        Plots.Scatter(_resCharts[0], "Варианты: ОСШ и затраты", cycles ? "такты, млн/с" : "умножений, млн/с", "ОСШ, дБ", [.. series]);

        // Спектры выбранного тракта на тонах в полосе B (модель Q16 — она же код C)
        if (e.TryGetProperty("spectra", out JsonElement sp) && sp.ValueKind == JsonValueKind.Object)
        {
            JsonElement spec = e.GetProperty("spec");
            double band = spec.GetProperty("band").GetDouble(), ft = spec.GetProperty("targetRate").GetDouble();
            DrawSpectrum(_resCharts[1], "Спектр входа (тоны в полосе B)", "вход", sp.GetProperty("input"), Plots.Blue, band, ft);
            DrawSpectrum(_resCharts[2], "Спектр выхода оптимального тракта, Q16", "Q16", sp.GetProperty("outputQ16"), Plots.Red, band, ft);
            double[] h = Plots.D(sp.GetProperty("outputHeadQ16"));
            Plots.Lines(_resCharts[3], "Первые отсчеты выхода", "отсчет", "", ("Q16", [.. Enumerable.Range(0, h.Length).Select(i => (double)i)], h, Plots.Red));
        }
    }

    /// <summary>
    /// Спектр: частота в кГц до maxHz, уровень в дБ относительно входа не ниже −140 дБ (ниже — шум вычислений, он только растягивает шкалу),
    /// граница полосы B — вертикальной линией.
    /// </summary>
    private static void DrawSpectrum(ChartViewControl chart, string title, string name, JsonElement spectrum, SkiaSharp.SKColor color, double band, double maxHz)
    {
        const double Floor = -140;
        double[] f = Plots.D(spectrum.GetProperty("frequencies")), db = Plots.D(spectrum.GetProperty("levelDb"));
        int n = f.TakeWhile(v => v <= maxHz).Count();
        Plots.Lines(chart, title, "f, кГц", "дБ отн. входа",
            (name, [.. f.Take(n).Select(v => v / 1000)], [.. db.Take(n).Select(v => Math.Max(v, Floor))], color),
            ($"полоса B = {SchemeView.Hz(band)}", [band / 1000, band / 1000], [Floor, 0], Plots.Orange));
    }

    /// <summary>Схема в карточке; если звенья не помещаются по ширине — горизонтальная прокрутка.</summary>
    private static Control Framed(Control c) => Look.Card(new ScrollViewer
    {
        Content = c, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    }, 4);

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
            _tractSource = "resampler";
            JsonElement sys = e.TryGetProperty("system", out JsonElement s) ? s : e;
            _resScheme.Show(SchemeView.FromJson(sys.GetProperty("blocks")), ResamplerSpecLine());
        }
    }

    private async Task RunResamplerSpectra()
    {
        Dictionary<string, object?> args = ResamplerArgs();
        args["signal"] = Text(_signal);
        args["duration"] = Num(_dur);
        JsonElement? r = await Show(_resOut, "signal_simulate", args, FormatSimulation);
        if (r is not JsonElement e)
        {
            return;
        }

        _tractSource = "resampler";
        double band = Num(_band), ft = Num(_ft);
        JsonElement si = e.GetProperty("inputSpectrum"), so = e.GetProperty("outputSpectrum"), sq = e.GetProperty("outputSpectrumQ16");
        DrawSpectrum(_resCharts[0], "Спектр входа", "вход", si, Plots.Blue, band, ft);
        DrawSpectrum(_resCharts[1], "Спектр выхода, double", "double", so, Plots.Green, band, ft);
        DrawSpectrum(_resCharts[2], "Спектр выхода, Q16", "Q16", sq, Plots.Red, band, ft);
        double[] h = Plots.D(e.GetProperty("outputHead")), hq = Plots.D(e.GetProperty("outputHeadQ16"));
        double[] n = [.. Enumerable.Range(0, h.Length).Select(i => (double)i)];
        Plots.Lines(_resCharts[3], "Первые отсчеты выхода", "отсчет", "", ("double", n, h, Plots.Green), ("Q16", n, hq, Plots.Red));
    }

    #endregion

    #region Код для платы

    private Control FirmwareTab()
    {
        var form = Form(
            ("Что переводить в код", _what, "Тракт берется тот, что сейчас показан на вкладке «Тракт ПЧД» (оптимальный или ручной); если его еще нет, оптимальный генерируется по ТЗ этой вкладки."),
            ("Плата", _board, "Микроконтроллер, под который оценивается нагрузка и собирается программа."),
            ("Язык и среда", _lang, "В каком виде получить программу. Pico SDK и Arduino собираются здесь же кнопкой «Собрать»."),
            ("Имя кода", _modName, "Латиница, цифры и «_». Из него получатся файлы <имя>.c и <имя>.h и функции <имя>_init(), <имя>_process()."),
            ("COM-порт платы", _port, "Нужен только для «Запустить на плате»; порт должен быть разрешен в settings.json."));
        form.Children.Insert(0, Look.Title("Код для платы"));
        form.Children.Insert(1, Look.Hint("Схема с другой вкладки переводится в программу для микроконтроллера, собирается и проверяется."));
        form.Children.Add(Look.Primary(Button("Оптимальный тракт и код одной кнопкой", OptimalTractAndCode,
            "Синтезировать оптимальный тракт по ТЗ вкладки «Тракт ПЧД» и сразу сгенерировать для него код.")));
        form.Children.Add(Look.Section("Действия по порядку"));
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

        Border tabsCard = Look.Card(_fwTabs, 8);
        var right = new Grid { RowDefinitions = new RowDefinitions("170,*"), Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(tabsCard, 1);
        _fwScheme.BlockClicked += i => OpenBlock(i, DesignArgs(), "схема для платы");
        right.Children.Add(Framed(_fwScheme));
        right.Children.Add(tabsCard);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(new ScrollViewer { Content = Look.Card(form, 16), Margin = new Thickness(0, 4, 0, 0) });
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>Окна звеньев, открытые нажатием на схему (последнее — в конце).</summary>
    public List<BlockWindow> BlockWindows { get; } = [];

    /// <summary>Схема на вкладке «Тракт ПЧД» (для снимков окна).</summary>
    public SchemeView TractScheme => _resScheme;

    /// <summary>Нажатие на звено схемы: окно с характеристиками звена (инструмент tract_block).</summary>
    private void OpenBlock(int block, Dictionary<string, object?>? tract, string what)
    {
        if (tract == null)
        {
            return;
        }

        var w = new BlockWindow(_mcp, tract, block, $"Звено {block} — {what}");
        BlockWindows.Add(w);
        w.Closed += (_, _) => BlockWindows.Remove(w);
        w.Show(this);
    }

    /// <summary>Тракт, показанный на схеме вкладки «Тракт ПЧД»: синтезированный или заданный вручную.</summary>
    private Dictionary<string, object?>? ShownTractArgs() =>
        _tractSource == "synth" && _synth is JsonElement s && s.GetProperty("chosen").ValueKind == JsonValueKind.Object ? SynthArgs(s) : ResamplerArgs();

    private static Dictionary<string, object?> SynthArgs(JsonElement s)
    {
        JsonElement c = s.GetProperty("chosen"), spec = s.GetProperty("spec");
        var a = new Dictionary<string, object?>
        {
            ["structure"] = c.GetProperty("structure").GetString(), ["sourceRate"] = spec.GetProperty("sourceRate").GetInt32(),
            ["targetRate"] = spec.GetProperty("targetRate").GetInt32(), ["band"] = (double)spec.GetProperty("band").GetInt32(),
        };
        foreach (JsonProperty p in c.GetProperty("parameters").EnumerateObject())
        {
            string key = p.Name switch { "A" => "attenuationDb", "K" => "cicStages", "O" => "correctorTaps", "p" => "farrowOrder", "M" => "m", "L2" => "l2", _ => p.Name };
            a[key] = p.Value.GetInt32();
        }

        return a;
    }

    /// <summary>Схема для кода: тракт с вкладки «Тракт ПЧД» или звенья фильтра проекта.</summary>
    private Dictionary<string, object?>? DesignArgs()
    {
        if (What() == "synth")
        {
            if (_synth is not JsonElement s || s.GetProperty("chosen").ValueKind != JsonValueKind.Object)
            {
                string why = _synth is JsonElement sy0 ? sy0.GetProperty("result").GetString() ?? string.Empty : "синтез не выполнен";
                _fwSpec.Message($"Оптимальный тракт по ТЗ вкладки «Тракт ПЧД» не получен: {why}. Измените ТЗ (полосу, ОСШ, плату) или задайте схему вручную кнопкой «Построить схему».", true);
                return null;
            }

            return SynthArgs(s);
        }

        if (What() == "resampler")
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

    private string SpecLine() => What() == "synth" && _synth is JsonElement sy && sy.GetProperty("chosen").ValueKind == JsonValueKind.Object
        ? $"Синтезированный тракт: {sy.GetProperty("chosen").GetProperty("structure").GetString()}, ТЗ ОСШ ≥ {sy.GetProperty("spec").GetProperty("snrDb").GetDouble()} дБ"
        : What() != "filter"
        ? ResamplerSpecLine()
        : _spec is FilterSpec s
            ? $"ТЗ: {_filterTitle}, Fd = {_project?.Fd} Гц, пропускание {Ui.Join(s.PassEdges)} Гц, задерживание {Ui.Join(s.StopEdges)} Гц, {s.RippleDb} дБ / {s.AttenuationDb} дБ"
            : $"Фильтр проекта: {_filterTitle}";

    /// <summary>Синтез оптимального тракта по ТЗ вкладки «Тракт ПЧД» и код для него.</summary>
    private async Task OptimalTractAndCode()
    {
        _what.SelectedIndex = 0;
        _fwSpec.Message("Синтез оптимального тракта: перебор вариантов и моделирование...");
        _fwTabs.SelectedIndex = 0;
        await RunSynthesis();
        _tractSource = "synth";
        await RunFirmware("firmware_generate");
    }

    private async Task RunFirmware(string tool)
    {
        // Тракта еще нет ни синтезированного, ни ручного — генерируется оптимальный
        if (Text(_what) != "filter" && _tractSource == null)
        {
            _fwSpec.Message("Тракта еще нет: синтез оптимального тракта по ТЗ вкладки «Тракт ПЧД»...");
            await RunSynthesis();
        }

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
            args["duration"] = What() != "filter" ? 0.05 : 2.0;
            if (What() == "filter" && _project != null)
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
        if (What() == "synth" && _synth is JsonElement sy && sy.GetProperty("chosen").ValueKind == JsonValueKind.Object)
        {
            JsonElement sp = sy.GetProperty("spec"), ch = sy.GetProperty("chosen");
            tz.Add(("Исходная частота F_S", SchemeView.Hz(sp.GetProperty("sourceRate").GetInt32())));
            tz.Add(("Целевая частота F_T", SchemeView.Hz(sp.GetProperty("targetRate").GetInt32())));
            tz.Add(("Полоса сигнала B", SchemeView.Hz(sp.GetProperty("band").GetInt32())));
            tz.Add(("Требуемое ОСШ", $"{sp.GetProperty("snrDb").GetDouble()} дБ"));
            tz.Add(("Синтез", $"выбрана {ch.GetProperty("structure").GetString()} ({string.Join(", ", ch.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {p.Value}"))}), " +
                $"ОСШ модели {F(ch.GetProperty("snrDb").GetDouble(), "0.0")} дБ; плата синтеза {sp.GetProperty("board").GetString()}"));
        }
        else if (What() != "filter")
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
