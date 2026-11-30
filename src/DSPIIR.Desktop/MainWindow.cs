using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AI.Charts.Avalonia;

namespace DSPIIR.Desktop;

/// <summary>
/// Главное окно DSPIIR 2.0 (сценарий DSPIIR 1.0): проект с частотой дискретизации, меню фильтров по типам, окно ТЗ,
/// графики АЧХ, ФЧХ и полюсов; вкладки тракта ПЧД и кода для платы. Все расчеты выполняет сервер по MCP.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly McpConnection _mcp = new();
    private readonly TextBlock _projectStatus = new() { Margin = new Thickness(8, 4), Text = "Проект не создан", Foreground = Brushes.Firebrick };
    private readonly TextBlock _status = new() { Margin = new Thickness(8, 4), HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _log = Output(110);
    private readonly TabControl _tabs = new();
    private readonly List<MenuItem> _needProject = [];
    private AssistantPanel _assistant = null!;

    // Фильтр проекта
    private readonly ChartViewControl[] _filterCharts = [Plots.Control(), Plots.Control(), Plots.Control(), Plots.Control()];
    private readonly TextBox _filterOut = Output();
    private Project? _project;
    private FilterSpec? _spec;
    private JsonElement? _filter;
    private string _filterTitle = string.Empty;
    private readonly Avalonia.Controls.Primitives.ToggleButton _linear = new()
    {
        Content = "Линейный масштаб АЧХ", Margin = new Thickness(4, 4, 4, 0), HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>Кривые АЧХ, как пришли от сервера: в дБ и в разах; переключатель меняет только показ.</summary>
    private List<(string Name, double[] F, double[] Db, double[] Lin, SkiaSharp.SKColor Color)> _amp = [];

    public MainWindow()
    {
        Title = "DSPIIR 2.0 — разработка цифровых фильтров и трактов ПЧД";
        Width = 1320;
        Height = 1000;

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Фильтр", Content = FilterTab() },
            new TabItem { Header = "Тракт ПЧД", Content = ResamplingTab() },
            new TabItem { Header = "Код для платы", Content = FirmwareTab() },
        };

        var statusBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Background = new SolidColorBrush(Color.Parse("#F2F2F2")) };
        Grid.SetColumn(_status, 1);
        statusBar.Children.Add(_projectStatus);
        statusBar.Children.Add(_status);

        var log = new Expander { Header = "Журнал MCP (что клиент отправил серверу и что получил)", Content = _log, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(4, 0) };

        var root = new DockPanel();
        Control menu = Menu();
        DockPanel.SetDock(menu, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        DockPanel.SetDock(log, Dock.Bottom);
        root.Children.Add(menu);
        root.Children.Add(statusBar);
        root.Children.Add(log);
        _assistant = new AssistantPanel(_mcp, ApplyAssistantSynthesis) { IsVisible = false };
        DockPanel.SetDock(_assistant, Dock.Right);
        root.Children.Add(_assistant);
        root.Children.Add(_tabs);
        Content = root;

        Lock(true);
        _mcp.Log += line => Dispatcher.UIThread.Post(() => _log.Text += line + Environment.NewLine);
        // Статусы сервера во время долгого вызова — в строке состояния; по окончании — снова описание сервера
        _mcp.Status += (tool, m) => Dispatcher.UIThread.Post(() => _status.Text = $"{tool}: {m}");
        _mcp.Done += _ => Dispatcher.UIThread.Post(() => _status.Text = "Сервер: " + _mcp.ServerDescription);
        Opened += async (_, _) => await Connect();
        Closed += async (_, _) => await _mcp.DisposeAsync();
    }

    /// <summary>Панель ассистента справа: показать или скрыть.</summary>
    public void ToggleAssistant()
    {
        _assistant.IsVisible = !_assistant.IsVisible;
        if (_assistant.IsVisible)
        {
            _ = _assistant.RefreshModel();
        }
    }

    /// <summary>Окно «Модель и провайдер» (для прогона без экрана).</summary>
    public ProviderDialog CreateProviderDialog() => new(_mcp);

    /// <summary>Вопрос ассистенту (для прогона без экрана).</summary>
    public Task AskAssistant(string text) => _assistant.Send(text);

    /// <summary>ТЗ, с которым ассистент синтезировал тракт, — на вкладку «Тракт ПЧД» и тот же синтез там.</summary>
    private async Task ApplyAssistantSynthesis(JsonElement args)
    {
        _fs.Text = args.GetProperty("sourceRate").ToString();
        _ft.Text = args.GetProperty("targetRate").ToString();
        _band.Text = args.GetProperty("band").ToString();
        _snr.Text = args.GetProperty("snrDb").ToString();
        if (args.TryGetProperty("board", out JsonElement b))
        {
            _synBoard.SelectedItem = _synBoard.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == b.GetString()) ?? _synBoard.SelectedItem;
        }

        _tabs.SelectedIndex = 1;
        await RunSynthesis();
    }

    /// <summary>Строка состояния сервера (для прогона без экрана).</summary>
    public string ServerStatus => _status.Text ?? string.Empty;

    public void SelectTab(int index) => _tabs.SelectedIndex = index;

    /// <summary>Пункт меню «Тестирование → Квантование коэффициентов Q16» (для прогона без экрана).</summary>
    public Task QuantizeFilter() => Quantize();

    /// <summary>Переключатель «Линейный масштаб АЧХ».</summary>
    public void SetLinearAmplitude(bool on) => _linear.IsChecked = on;

    private async Task Connect()
    {
        _status.Text = "Подключение к серверу DSPIIR...";
        try
        {
            await _mcp.ConnectAsync();
            _status.Text = "Сервер: " + _mcp.ServerDescription;
            ToolTip.SetTip(_status, "Инструменты: " + string.Join(", ", _mcp.Tools.Select(t => t.Name)));
        }
        catch (Exception ex)
        {
            _status.Text = "Нет подключения к серверу: " + ex.Message;
            _status.Foreground = Brushes.Firebrick;
        }
    }

    #region Меню

    private Control Menu()
    {
        var menu = new Menu();
        menu.Items.Add(Item("Файл",
            Item("Создать проект", CreateProject),
            Item("Открыть проект", OpenProject),
            Need(Item("Сохранить проект", () => SaveProject(false))),
            Need(Item("Сохранить как", () => SaveProject(true))),
            new Separator(),
            Need(Item("Сохранить фильтр", SaveFilter)),
            Need(Item("Загрузить фильтр", LoadFilter)),
            new Separator(),
            Item("Выход", () => { Close(); return Task.CompletedTask; })));

        menu.Items.Add(Need(Item("Тестирование",
            Item("АЧХ и ФЧХ", Analyze),
            Item("Групповая задержка", () => Analyze("gd")),
            Item("Импульсная и переходная характеристики", () => Analyze("impulse")),
            Item("Квантование коэффициентов Q16", Quantize),
            Item("Порядки всех типов по ТЗ", Orders))));

        string[] bands = ["lowpass", "highpass", "bandpass", "bandstop"];
        var iir = Need(Item("БИХ фильтр"));
        foreach (string family in new[] { "butterworth", "bessel", "chebyshev1", "chebyshev2", "elliptic" })
        {
            var f = Item(Ui.FamilyTitle(family));
            foreach (string band in bands)
            {
                f.Items.Add(Item(Ui.BandTitle(band), () => Design(family, band)));
            }

            iir.Items.Add(f);
        }

        var bq = Item(Ui.FamilyTitle("biquad"));
        bq.Items.Add(Item("ФНЧ", () => Design("biquad", "lowpass")));
        bq.Items.Add(Item("ФВЧ", () => Design("biquad", "highpass")));
        bq.Items.Add(Item("ПФ", () => Design("biquad", "bandpass")));
        iir.Items.Add(bq);
        menu.Items.Add(iir);

        var fir = Need(Item("КИХ фильтр"));
        foreach (string method in new[] { "kaiser", "equiripple", "hamming", "hann", "blackman", "rectangular" })
        {
            var f = Item(Ui.FamilyTitle("fir:" + method));
            foreach (string band in bands)
            {
                f.Items.Add(Item(Ui.BandTitle(band), () => Design("fir:" + method, band)));
            }

            fir.Items.Add(f);
        }

        menu.Items.Add(fir);

        menu.Items.Add(Item("Тракт ПЧД", Item("Синтез и моделирование", () => { _tabs.SelectedIndex = 1; return Task.CompletedTask; })));
        menu.Items.Add(Item("Код для платы", Item("Генерация, сборка, запуск на плате", () => { _tabs.SelectedIndex = 2; return Task.CompletedTask; })));
        menu.Items.Add(Item("Ассистент",
            Item("Показать или скрыть панель", () => { ToggleAssistant(); return Task.CompletedTask; }),
            Item("Модель и провайдер…", async () => { if (await new ProviderDialog(_mcp).ShowDialog<bool>(this)) { await _assistant.RefreshModel(); } })));
        menu.Items.Add(Item("Справка", Item("О программе", About)));
        return menu;
    }

    private static MenuItem Item(string header, params object[] children)
    {
        var m = new MenuItem { Header = header };
        foreach (object c in children)
        {
            m.Items.Add(c);
        }

        return m;
    }

    private static MenuItem Item(string header, Func<Task> action)
    {
        var m = new MenuItem { Header = header };
        m.Click += async (_, e) =>
        {
            e.Handled = true;
            await action();
        };
        return m;
    }

    private MenuItem Need(MenuItem m)
    {
        _needProject.Add(m);
        return m;
    }

    /// <summary>Меню, которым нужен проект, закрыто до его создания (как в DSPIIR 1.0).</summary>
    private void Lock(bool locked)
    {
        foreach (MenuItem m in _needProject)
        {
            m.IsEnabled = !locked;
        }
    }

    #endregion

    #region Проект

    private async Task CreateProject()
    {
        if (await new ProjectDialog().ShowDialog<Project?>(this) is Project p)
        {
            await SetProject(p);
        }
    }

    /// <summary>Проект создан или открыт: строка состояния, разблокировка меню; ТЗ фильтра из файла рассчитывается заново.</summary>
    public async Task SetProject(Project p)
    {
        _project = p;
        _projectStatus.Text = $"Проект: «{p.Name}», частота дискретизации проекта: {p.Fd} [Гц]";
        _projectStatus.Foreground = Brushes.SeaGreen;
        Lock(false);
        _filter = null;
        _filterOut.Text = "Выберите фильтр в меню «БИХ фильтр».";
        if (p.Filter is FilterSpec spec)
        {
            await DesignFilter(spec);
        }
    }

    private async Task OpenProject()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Открыть проект", FileTypeFilter = [new FilePickerFileType("Проект DSPIIR") { Patterns = ["*.dspiir", "*.json"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not string path)
        {
            return;
        }

        try
        {
            await SetProject(Project.Open(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            _filterOut.Text = "Проект не открыт: " + ex.Message;
        }
    }

    private async Task SaveProject(bool saveAs)
    {
        if (_project == null)
        {
            return;
        }

        _project.Filter = _spec;
        string? path = _project.Path;
        if (saveAs || path == null)
        {
            IStorageFile? f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить проект", SuggestedFileName = _project.Name + ".dspiir", DefaultExtension = "dspiir",
                FileTypeChoices = [new FilePickerFileType("Проект DSPIIR") { Patterns = ["*.dspiir"] }],
            });
            path = f?.TryGetLocalPath();
        }

        if (path != null)
        {
            _project.Save(path);
            _projectStatus.Text = $"Проект: «{_project.Name}», частота дискретизации проекта: {_project.Fd} [Гц]; сохранен в {path}";
        }
    }

    private async Task About()
    {
        var w = new Window
        {
            Title = "О программе", Width = 520, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = Ui.Dialog(
                new TextBlock { Text = "DSPIIR 2.0", FontSize = 22, FontWeight = FontWeight.SemiBold },
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    "Разработка цифровых фильтров и трактов преобразования частоты дискретизации с целочисленной арифметикой. " +
                    "Расчеты выполняет сервер MCP на AIFramework3; окно — тонкий клиент. " + _mcp.ServerDescription }),
        };
        await w.ShowDialog(this);
    }

    #endregion

    #region Фильтр

    private Control FilterTab()
    {
        ToolTip.SetTip(_linear, "АЧХ в разах (коэффициент передачи) вместо децибел");
        _linear.IsCheckedChanged += (_, _) => DrawAmplitude();
        var amp = new DockPanel();
        DockPanel.SetDock(_linear, Dock.Top);
        amp.Children.Add(_linear);
        amp.Children.Add(_filterCharts[0]);
        var left = new Grid { RowDefinitions = new RowDefinitions("*,*") };
        Grid.SetRow(_filterCharts[1], 1);
        left.Children.Add(amp);
        left.Children.Add(_filterCharts[1]);

        var right = new Grid { RowDefinitions = new RowDefinitions("320,*,*") };
        Grid.SetRow(_filterCharts[3], 1);
        Grid.SetRow(_filterOut, 2);
        _filterOut.Margin = new Thickness(4);
        right.Children.Add(_filterCharts[2]);
        right.Children.Add(_filterCharts[3]);
        right.Children.Add(_filterOut);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,420") };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        _filterOut.Text = "Создайте или откройте проект (меню «Файл»), затем выберите фильтр в меню «БИХ фильтр».";
        return grid;
    }

    /// <summary>Пункт меню фильтра: окно ТЗ, затем расчет.</summary>
    private async Task Design(string family, string band)
    {
        if (_project == null)
        {
            return;
        }

        var spec = new FilterSpec { Family = family, BandType = band };
        if (_spec != null && _spec.BandType == band)
        {
            spec.PassEdges = _spec.PassEdges;
            spec.StopEdges = _spec.StopEdges;
            spec.RippleDb = _spec.RippleDb;
            spec.AttenuationDb = _spec.AttenuationDb;
        }

        if (await new FilterSpecDialog(spec, _project.Fd).ShowDialog<FilterSpec?>(this) is FilterSpec s)
        {
            await DesignFilter(s);
        }
    }

    /// <summary>Расчет фильтра по ТЗ на сервере и показ АЧХ, ФЧХ, нулей и полюсов.</summary>
    public async Task DesignFilter(FilterSpec spec)
    {
        if (_project == null)
        {
            return;
        }

        _spec = spec;
        if (spec.IsFir)
        {
            Dictionary<string, object?> fa = SpecArgs(spec);
            fa.Remove("family");
            fa["method"] = spec.Method;
            fa["taps"] = spec.Taps;
            JsonElement? fr = await Show(_filterOut, "fir_design", fa, FormatFir);
            if (fr is JsonElement fe)
            {
                _filter = fe;
                _filterTitle = $"{Ui.FamilyTitle(spec.Family)}, {Ui.BandTitle(spec.BandType)}, N = {fe.GetProperty("taps").GetInt32()}";
                DrawFir(fe, "phase");
            }

            return;
        }

        string kind = spec.BandType == "bandpass" ? "bandpass" : spec.BandType;
        JsonElement? r = spec.IsBiquad
            ? await Show(_filterOut, "biquad_design", new Dictionary<string, object?>
            {
                ["kind"] = kind, ["sampleRate"] = (double)_project.Fd, ["frequency"] = spec.PassEdges[0], ["q"] = spec.Q,
            }, FormatIir)
            : await Show(_filterOut, "iir_design", SpecArgs(spec), FormatIir);
        if (r is not JsonElement e)
        {
            return;
        }

        _filter = e;
        _filterTitle = $"{Ui.FamilyTitle(spec.Family)}, {Ui.BandTitle(spec.BandType)}";
        await Analyze();
    }

    private Dictionary<string, object?> SpecArgs(FilterSpec spec) => new()
    {
        ["family"] = spec.Family, ["bandType"] = spec.BandType, ["sampleRate"] = (double)_project!.Fd, ["passEdges"] = spec.PassEdges,
        ["stopEdges"] = spec.StopEdges, ["rippleDb"] = spec.RippleDb, ["attenuationDb"] = spec.AttenuationDb,
    };

    /// <summary>Аргументы анализа: звенья текущего фильтра и (если есть) ТЗ для проверки.</summary>
    private Dictionary<string, object?>? FilterArgs()
    {
        if (_project == null || _filter is not JsonElement f)
        {
            _filterOut.Text = "Сначала рассчитайте или загрузите фильтр.";
            return null;
        }

        var args = new Dictionary<string, object?> { ["sampleRate"] = (double)_project.Fd, ["sos"] = f.GetProperty("sos") };
        if (_spec is { IsBiquad: false } s)
        {
            args["bandType"] = s.BandType;
            args["passEdges"] = s.PassEdges;
            args["stopEdges"] = s.StopEdges;
            args["rippleDb"] = s.RippleDb;
            args["attenuationDb"] = s.AttenuationDb;
        }

        return args;
    }

    private Task Analyze() => Analyze("phase");

    /// <summary>АЧХ, ФЧХ и полюсы; четвертый график — по пункту меню (ГВЗ или импульсная характеристика).</summary>
    private async Task Analyze(string fourth)
    {
        if (_filter is JsonElement fir && fir.TryGetProperty("h", out _))
        {
            DrawFir(fir, fourth); // КИХ: характеристики уже в ответе fir_design (по БПФ), повторный анализ не нужен
            return;
        }

        if (FilterArgs() is not { } args)
        {
            return;
        }

        args["points"] = 1024;
        args["responseLength"] = 200;
        string before = _filterOut.Text ?? string.Empty;
        JsonElement? r = await Show(_filterOut, "filter_analyze", args, a => before + Environment.NewLine + FormatAnalysis(a));
        if (r is not JsonElement e)
        {
            return;
        }

        double[] f = Plots.D(e.GetProperty("frequencies"));
        _amp = [("АЧХ", f, Plots.D(e.GetProperty("magnitudeDb")), Plots.D(e.GetProperty("magnitude")), Plots.Blue)];
        DrawAmplitude();
        Plots.Lines(_filterCharts[1], "ФЧХ (развернутая): " + _filterTitle, "Частота [Гц]", "Фаза [Град]",
            ("ФЧХ", f, Plots.D(e.GetProperty("phaseUnwrappedDeg")), Plots.Red));
        Plots.ZeroPole(_filterCharts[2], e.GetProperty("zeros"), e.GetProperty("poles"));
        if (fourth == "impulse")
        {
            double[] imp = Plots.D(e.GetProperty("impulse"));
            double[] k = [.. Enumerable.Range(0, imp.Length).Select(i => (double)i)];
            Plots.Lines(_filterCharts[3], "Импульсная и переходная характеристики", "отсчет", "",
                ("импульсная", k, imp, Plots.Blue), ("переходная", k, Plots.D(e.GetProperty("step")), Plots.Red));
        }
        else
        {
            Plots.Lines(_filterCharts[3], "Групповая задержка", "Частота [Гц]", "отсчетов", ("ГВЗ", f, Plots.D(e.GetProperty("groupDelaySamples")), Plots.Green));
        }
    }

    /// <summary>КИХ из ответа fir_design: АЧХ, развернутая ФЧХ (линейная), нули (полюсы КИХ все в нуле), импульсная характеристика или ГВЗ.</summary>
    private void DrawFir(JsonElement e, string fourth)
    {
        double[] f = Plots.D(e.GetProperty("frequencies"));
        _amp = [("АЧХ", f, Plots.D(e.GetProperty("magnitudeDb")), Plots.D(e.GetProperty("magnitude")), Plots.Blue)];
        DrawAmplitude();
        Plots.Lines(_filterCharts[1], "ФЧХ (развернутая, линейная): " + _filterTitle, "Частота [Гц]", "Фаза [Град]",
            ("ФЧХ", f, Plots.D(e.GetProperty("phaseUnwrappedDeg")), Plots.Red));
        // Все полюсы КИХ — в нуле (кратности N − 1); пустой набор точек график AIF не масштабирует
        using (var origin = JsonDocument.Parse("[[0,0]]"))
        {
            Plots.ZeroPole(_filterCharts[2], e.GetProperty("zeros"), origin.RootElement.Clone());
        }

        double[] h = Plots.D(e.GetProperty("h"));
        if (fourth == "gd")
        {
            double d = e.GetProperty("delaySamples").GetDouble();
            Plots.Lines(_filterCharts[3], "Групповая задержка (постоянная)", "Частота [Гц]", "отсчетов", ("ГВЗ", [f[0], f[^1]], [d, d], Plots.Green));
        }
        else
        {
            double[] k = [.. Enumerable.Range(0, h.Length).Select(i => (double)i)];
            Plots.Lines(_filterCharts[3], "Импульсная характеристика (коэффициенты h)", "отсчет", "", ("h", k, h, Plots.Blue));
        }
    }

    /// <summary>АЧХ в дБ (с отсечкой −120 дБ) или в разах — по переключателю.</summary>
    private void DrawAmplitude()
    {
        if (_amp.Count == 0)
        {
            return;
        }

        bool lin = _linear.IsChecked == true;
        Plots.Lines(_filterCharts[0], (_amp.Count > 1 ? "АЧХ: double и Q16, " : "АЧХ: ") + _filterTitle, "Частота [Гц]",
            lin ? "Коэф. передачи [раз]" : "Коэф. передачи [дБ]",
            [.. _amp.Select(a => (a.Name, a.F, lin ? a.Lin : a.Db.Select(v => Math.Max(v, -120)).ToArray(), a.Color))]);
    }

    private async Task Quantize()
    {
        if (_spec is { IsFir: true })
        {
            _filterOut.Text = "Для КИХ-фильтра квантование Q16 проверяется на вкладке «Код для платы» → «Что переводить в код: фильтр проекта» → " +
                "«4. Сверить C с моделью»: коэффициенты в Q16, сверка отсчет в отсчет.";
            return;
        }

        if (FilterArgs() is not { } args)
        {
            return;
        }

        args["points"] = 1024;
        JsonElement? r = await Show(_filterOut, "filter_quantize", args, FormatQuantization);
        if (r is JsonElement e)
        {
            double[] f = Plots.D(e.GetProperty("frequencies"));
            _amp =
            [
                ("double", f, Plots.D(e.GetProperty("magnitudeDb")), Plots.D(e.GetProperty("magnitude")), Plots.Blue),
                ("коэффициенты Q16", f, Plots.D(e.GetProperty("magnitudeDbQuantized")), Plots.D(e.GetProperty("magnitudeQuantized")), Plots.Red),
            ];
            DrawAmplitude();
            Plots.ZeroPole(_filterCharts[2], e.GetProperty("zeros"), e.GetProperty("poles"), e.GetProperty("zerosQuantized"), e.GetProperty("polesQuantized"));
        }
    }

    private async Task Orders()
    {
        if (_spec is not { IsBiquad: false } s)
        {
            _filterOut.Text = "Порядки сравниваются по ТЗ: сначала рассчитайте фильтр по ТЗ в меню «БИХ фильтр» или «КИХ фильтр».";
            return;
        }

        Dictionary<string, object?> args = SpecArgs(s);
        args.Remove("family");
        if (s.IsFir)
        {
            await Show(_filterOut, "fir_order", args, FormatFirOrders);
            return;
        }

        await Show(_filterOut, "iir_order", args, FormatOrders);
    }

    private async Task SaveFilter()
    {
        if (_project == null || _filter is not JsonElement f || !f.TryGetProperty("b", out JsonElement b))
        {
            _filterOut.Text = "Нет рассчитанного фильтра для сохранения.";
            return;
        }

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить фильтр", SuggestedFileName = _project.Name,
            FileTypeChoices = [new FilePickerFileType("AI Framework (*.ai_fr_filter)") { Patterns = ["*.ai_fr_filter"] }, new FilePickerFileType("Json (*.json)") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is string path)
        {
            await SaveFilterTo(path);
        }
    }

    /// <summary>Сохранение текущего фильтра через сервер (имя как в DSPIIR 1.0).</summary>
    public async Task SaveFilterTo(string path)
    {
        if (_project == null || _filter is not JsonElement f)
        {
            return;
        }

        string cut = _spec is FilterSpec s && s.PassEdges.Length > 0 ? Ui.Join(s.PassEdges) : "-";
        await Show(_filterOut, "filter_save", new Dictionary<string, object?>
        {
            ["path"] = path, ["b"] = f.GetProperty("b"), ["a"] = f.GetProperty("a"), ["name"] = $"filter {_filterTitle}, freq cut {cut}, project {_project.Name}",
        }, r => $"Фильтр сохранен: {r.GetProperty("path").GetString()} ({r.GetProperty("format").GetString()})");
    }

    private async Task LoadFilter()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Загрузить фильтр",
            FileTypeFilter = [new FilePickerFileType("AI Framework (*.ai_fr_filter)") { Patterns = ["*.ai_fr_filter"] }, new FilePickerFileType("Json (*.json)") { Patterns = ["*.json"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string path)
        {
            await LoadFilterFrom(path);
        }
    }

    /// <summary>Загрузка фильтра (b/a) через сервер и анализ; звенья для дальнейшей работы берутся из ответа анализа.</summary>
    public async Task LoadFilterFrom(string path)
    {
        if (_project == null)
        {
            return;
        }

        JsonElement? r = await Show(_filterOut, "filter_load", new Dictionary<string, object?> { ["path"] = path },
            x => $"Загружен фильтр «{x.GetProperty("name").GetString()}» ({x.GetProperty("format").GetString()}), b: {x.GetProperty("b").GetArrayLength()}, a: {x.GetProperty("a").GetArrayLength()} коэффициентов");
        if (r is not JsonElement l)
        {
            return;
        }

        string before = _filterOut.Text ?? string.Empty;
        JsonElement? a = await Show(_filterOut, "filter_analyze", new Dictionary<string, object?>
        {
            ["sampleRate"] = (double)_project.Fd, ["b"] = l.GetProperty("b"), ["a"] = l.GetProperty("a"), ["points"] = 1024, ["responseLength"] = 200,
        }, x => before + Environment.NewLine + FormatAnalysis(x));
        if (a is not JsonElement e)
        {
            return;
        }

        // Текущий фильтр: звенья из анализа и исходные b/a (для повторного сохранения)
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { sos = e.GetProperty("sos"), b = l.GetProperty("b"), a = l.GetProperty("a") }));
        _filter = doc.RootElement.Clone();
        _spec = null;
        _filterTitle = l.GetProperty("name").GetString() ?? "фильтр из файла";
        await Analyze();
    }

    #endregion

    /// <summary>Вызов инструмента и показ ответа в поле; ошибка ТЗ — красным текстом.</summary>
    private async Task<JsonElement?> Show(TextBox target, string tool, Dictionary<string, object?> args, Func<JsonElement, string> format)
    {
        string calling = $"Вызов {tool}...";
        target.Text = calling;
        target.Foreground = Brushes.Black;
        (bool isError, string text) = await _mcp.CallAsync(tool, args, m => Dispatcher.UIThread.Post(() => target.Text = calling + Environment.NewLine + m));
        if (isError)
        {
            target.Foreground = Brushes.Firebrick;
            target.Text = "Сервер сообщил об ошибке:" + Environment.NewLine + ErrorText(text);
            return null;
        }

        JsonElement root = JsonDocument.Parse(text).RootElement.Clone();
        target.Text = format(root);
        return root;
    }

    /// <summary>Пакет MCP добавляет к тексту ошибки служебную приставку «An error occurred invoking '…': »; человеку она не нужна.</summary>
    private static string ErrorText(string text)
    {
        int cut = text.StartsWith("An error occurred invoking", StringComparison.Ordinal) ? text.IndexOf("': ", StringComparison.Ordinal) : -1;
        return cut > 0 ? text[(cut + 3)..] : text;
    }
}
