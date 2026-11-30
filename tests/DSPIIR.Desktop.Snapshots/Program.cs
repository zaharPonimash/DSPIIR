using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DSPIIR.Desktop;

// Живой прогон клиента DSPIIR.Desktop без экрана: окно MainWindow, настоящий сервер dspiir-mcp по stdio,
// те же действия, что у человека (проект, ТЗ фильтра, кнопки вкладок); кадры окон сохраняются в PNG.
// Запуск: dotnet run --project tests/DSPIIR.Desktop.Snapshots -c Release -- [папка для PNG]
string outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Snap.RepoRoot, "docs", "live"));
Directory.CreateDirectory(outDir);
foreach (string old in Directory.GetFiles(outDir, "*.png"))
{
    File.Delete(old);
}

if (Environment.GetEnvironmentVariable("DSPIIR_MCP_DLL") is not { Length: > 0 })
{
    var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
    Environment.SetEnvironmentVariable("DSPIIR_MCP_DLL",
        Path.Combine(Snap.RepoRoot, "src", "DSPIIR.Mcp", "bin", tfm.Parent!.Name, tfm.Name, "dspiir-mcp.dll"));
}

bool withBoard = args.Contains("--board");
using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(Snap));
await session.Dispatch(async () =>
{
    var w = new MainWindow { Width = 1320, Height = 1000 };
    w.Show();
    await Snap.Until(() => w.ServerStatus.StartsWith("Сервер", StringComparison.Ordinal) || w.ServerStatus.StartsWith("Нет", StringComparison.Ordinal));
    Console.WriteLine(w.ServerStatus);
    Snap.Save(w, outDir, "01-start-no-project.png");

    // Проект, как в DSPIIR 1.0: окно «Создать проект»
    var pd = new ProjectDialog();
    pd.SetSampleRate("600");
    pd.Show();
    Snap.Save(pd, outDir, "02-project-dialog.png");
    pd.Close();
    await w.SetProject(new Project { Name = "ФНЧ 600 Гц", Description = "пример ТЗ главы 3", Fd = 600 });

    // Меню «БИХ фильтр» → «Эллиптический фильтр» → «ФНЧ»: окно ТЗ
    var spec = new FilterSpec { Family = "elliptic", BandType = "lowpass", PassEdges = [45], StopEdges = [55], RippleDb = 1, AttenuationDb = 40 };
    var sd = new FilterSpecDialog(spec, 600);
    sd.Show();
    Snap.Save(sd, outDir, "03-filter-spec-dialog.png");
    sd.Close();
    await w.DesignFilter(spec);
    await Snap.Settle();
    Snap.Save(w, outDir, "04-filter-elliptic-lowpass.png");

    // Квантование Q16: АЧХ, нули и полюсы double и Q16; линейный масштаб АЧХ
    await w.QuantizeFilter();
    await Snap.Settle();
    Snap.Save(w, outDir, "04b-filter-quantized-q16.png");
    w.SetLinearAmplitude(true);
    await Snap.Settle();
    Snap.Save(w, outDir, "04c-filter-linear-scale.png");
    w.SetLinearAmplitude(false);

    // КИХ: равноволновый ФНЧ и окно Кайзера ПФ по ТЗ
    await w.DesignFilter(new FilterSpec { Family = "fir:equiripple", BandType = "lowpass", PassEdges = [45], StopEdges = [55], RippleDb = 1, AttenuationDb = 40 });
    await Snap.Settle();
    Snap.Save(w, outDir, "04d-fir-equiripple-lowpass.png");
    await w.DesignFilter(new FilterSpec { Family = "fir:kaiser", BandType = "bandpass", PassEdges = [100, 150], StopEdges = [80, 170], RippleDb = 0.5, AttenuationDb = 60 });
    await Snap.Settle();
    Snap.Save(w, outDir, "04e-fir-kaiser-bandpass.png");
    await w.DesignFilter(spec);

    // Сохранение и загрузка фильтра в формате DSPIIR 1.0
    string file = Path.Combine(Path.GetTempPath(), "dspiir-snap-lp600.ai_fr_filter");
    await w.SaveFilterTo(file);
    await w.LoadFilterFrom(file);
    await Snap.Settle();
    Snap.Save(w, outDir, "05-filter-loaded-ai_fr_filter.png");

    // Тракт ПЧД: ручная схема 384 в 44,1 кГц, полоса 20 кГц
    w.SelectTab(1);
    Dispatcher.UIThread.RunJobs();
    await Snap.Click(w, "Построить схему");
    await Snap.Click(w, "Спектры входа и выхода");
    Snap.Save(w, outDir, "06-resampler-scheme-spectra.png");

    // Нажатие на звено схемы: окна характеристик ИГФ, корректора и фильтра Фэрроу
    await Snap.Block(w, 1, outDir, "06d-block-cic.png");
    await Snap.Block(w, 2, outDir, "06e-block-corrector-fir.png");
    await Snap.Block(w, 3, outDir, "06f-block-farrow.png");

    // Синтез по ТЗ 1 диссертации: 384 в 44,1 кГц, B = 4 кГц, ОСШ 60 дБ, RP2040
    w.GetLogicalDescendants().OfType<TextBox>().First(t => t.Text == "20000").Text = "4000";
    Dispatcher.UIThread.RunJobs();
    // Статусы сервера (notifications/progress) во время синтеза: кадр в середине моделирования
    Button synth = w.GetLogicalDescendants().OfType<Button>().First(x => (x.Content as string)?.StartsWith("Сгенерировать оптимальный тракт", StringComparison.Ordinal) == true);
    synth.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await Snap.Until(() => w.ServerStatus.Contains("Моделирование", StringComparison.Ordinal), 60);
    Snap.Save(w, outDir, "06a0-synthesis-status.png");
    Console.WriteLine($"статус: {w.ServerStatus}");
    await Snap.Until(() => synth.IsEnabled);
    await Snap.Settle();
    Snap.Save(w, outDir, "06a-synthesis-384-44100-b4k-60db.png");

    // Нажатие на полифазное звено синтезированного тракта: фазы и положения ключа
    await Snap.Block(w, w.TractScheme.BlockCount, outDir, "06g-block-polyphase.png");

    // Ассистент: окно провайдера и вопрос на естественном языке (случай 1 оценки агента диссертации), модель по настройкам
    // DSPIIR_LLM_SETTINGS (в прогоне — локальная qwen3:8b в Ollama)
    var pd2 = w.CreateProviderDialog();
    pd2.Show();
    await Snap.Until(() => pd2.Content is ScrollViewer, 30);
    await Snap.Settle();
    Snap.Save(pd2, outDir, "06b-provider-dialog.png");
    pd2.Close();
    w.ToggleAssistant();
    await Snap.Settle();
    await w.AskAssistant("Нужно перевести поток с АЦП 384 кГц на 44,1 кГц для передачи на компьютер. Полезная полоса до 4 кГц, шум не хуже -60 дБ. " +
        "Плата Raspberry Pi Pico, прошивка на C через Pico SDK.");
    await Snap.Settle();
    Snap.Save(w, outDir, "06c-assistant-answer.png");
    w.ToggleAssistant();

    // Код для платы: синтезированный тракт, Raspberry Pi Pico, C Pico SDK
    w.SelectTab(2);
    Dispatcher.UIThread.RunJobs();
    await Snap.Click(w, "1. Оценить на плате");
    Snap.Save(w, outDir, "07-firmware-spec.png");
    await Snap.Click(w, "2. Сгенерировать код");
    Snap.Save(w, outDir, "08-firmware-code.png");
    await Snap.Click(w, "3. Собрать");
    Snap.Save(w, outDir, "09-firmware-build-pico-sdk.png");
    await Snap.Click(w, "4. Сверить C с моделью");
    Snap.Save(w, outDir, "10-firmware-verify.png");
    if (withBoard)
    {
        await Snap.Click(w, "5. Запустить на плате");
        Snap.Save(w, outDir, "11-board-run-pico.png");
    }

    // Фильтр проекта в код C
    Snap.Choose(w, "tract", "filter");
    w.GetLogicalDescendants().OfType<TextBox>().First(t => t.Text == "syn384_441").Text = "lp600";
    Snap.Choose(w, "c_pico_sdk", "c_generic");
    await Snap.Click(w, "2. Сгенерировать код");
    Snap.Save(w, outDir, "12-firmware-code-iir.png");

    // Ошибка ТЗ: границы перепутаны
    w.SelectTab(0);
    await w.DesignFilter(new FilterSpec { Family = "elliptic", BandType = "lowpass", PassEdges = [55], StopEdges = [45] });
    await Snap.Settle();
    Snap.Save(w, outDir, "13-filter-wrong-spec.png");

    w.Close();
    return 0;
}, CancellationToken.None);

internal static class Snap
{
    public static string RepoRoot
    {
        get
        {
            string? d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "DSPIIR.slnx")))
            {
                d = Path.GetDirectoryName(d);
            }

            return d ?? Path.GetFullPath(Path.Combine(Environment.CurrentDirectory));
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();

    public static async Task Until(Func<bool> done, int seconds = 300)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < limit)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }
    }

    public static async Task Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
    }

    /// <summary>Выбор пункта списка по идентификатору (Tag): в списке, где сейчас выбран пункт from.</summary>
    public static void Choose(Window w, string from, string to)
    {
        ComboBox c = w.GetLogicalDescendants().OfType<ComboBox>().First(x => (x.SelectedItem as ComboBoxItem)?.Tag as string == from);
        c.SelectedItem = c.Items.OfType<ComboBoxItem>().First(i => i.Tag as string == to);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Нажатие кнопки по надписи и ожидание ответа сервера (кнопка снова доступна).</summary>
    public static async Task Click(Window w, string caption)
    {
        Button b = w.GetLogicalDescendants().OfType<Button>().First(x => (x.Content as string)?.StartsWith(caption, StringComparison.Ordinal) == true);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(100);
        await Until(() => b.IsEnabled);
        await Settle();
        Console.WriteLine($"--- {caption}");
    }

    /// <summary>Нажать звено схемы тракта, дождаться ответа сервера, снять окно звена и закрыть его.</summary>
    public static async Task Block(MainWindow w, int block, string dir, string name)
    {
        w.TractScheme.Click(block);
        Dispatcher.UIThread.RunJobs();
        BlockWindow b = w.BlockWindows[^1];
        await Until(() => b.Loaded, 60);
        await Settle();
        Save(b, dir, name);
        b.Close();
        Console.WriteLine($"--- звено {block}");
    }

    public static void Save(Window w, string dir, string name)
    {
        for (int i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        string path = Path.Combine(dir, name);
        w.CaptureRenderedFrame()?.Save(path);
        Console.WriteLine($"кадр: {path}");
    }
}
