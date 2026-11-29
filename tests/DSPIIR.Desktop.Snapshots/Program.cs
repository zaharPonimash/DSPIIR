using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DSPIIR.Desktop;

// Живой прогон клиента DSPIIR.Desktop без экрана: окно MainWindow, настоящий сервер dspiir-mcp по stdio,
// нажатия тех же кнопок, что у человека; кадры окна сохраняются в PNG, текст ответов печатается.
// Запуск: dotnet run --project tests/DSPIIR.Desktop.Snapshots -c Release -- [папка для PNG]
string outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Snap.RepoRoot, "docs", "live"));
Directory.CreateDirectory(outDir);
var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
Environment.SetEnvironmentVariable("DSPIIR_MCP_DLL",
    Path.Combine(Snap.RepoRoot, "src", "DSPIIR.Mcp", "bin", tfm.Parent!.Name, tfm.Name, "dspiir-mcp.dll"));

using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(Snap));
await session.Dispatch(async () =>
{
    var w = new MainWindow { Width = 1280, Height = 1000 };
    w.Show();
    await Snap.Until(() => Snap.Status(w).StartsWith("Сервер", StringComparison.Ordinal) || Snap.Status(w).StartsWith("Нет", StringComparison.Ordinal));
    Console.WriteLine(Snap.Status(w));

    // ТЗ 1: 384 кГц в 44,1 кГц, полоса 20 кГц (значения по умолчанию в форме)
    await Snap.Click(w, "Смоделировать (double и Q16)");
    Snap.Save(w, outDir, "1-resampler-384-44100.png");
    await Snap.Click(w, "Спектры входа и выхода");
    Snap.Save(w, outDir, "5-resampler-spectra.png");

    // ТЗ 2: ФНЧ Fs 600 Гц, 45/55 Гц, 1/40 дБ
    w.GetLogicalDescendants().OfType<TabControl>().First().SelectedIndex = 1;
    Dispatcher.UIThread.RunJobs();
    await Snap.Click(w, "Сравнить порядки всех типов");
    Snap.Save(w, outDir, "2-iir-orders.png");
    await Snap.Click(w, "Рассчитать фильтр");
    Snap.Save(w, outDir, "3-iir-elliptic.png");
    await Snap.Click(w, "Анализ: АЧХ, ГВЗ, нули и полюсы");
    Snap.Save(w, outDir, "6-iir-analysis.png");
    await Snap.Click(w, "Квантование Q16");
    Snap.Save(w, outDir, "7-iir-quantization.png");

    // Код для платы: схема 384 в 44,1 кГц с вкладки 1, RP2040, Arduino
    w.GetLogicalDescendants().OfType<TabControl>().First().SelectedIndex = 2;
    Dispatcher.UIThread.RunJobs();
    await Snap.Click(w, "Оценить на плате");
    Snap.Save(w, outDir, "8-firmware-estimate.png");
    await Snap.Click(w, "Сгенерировать код");
    await Snap.Click(w, "Собрать");
    Snap.Save(w, outDir, "9-firmware-build-rp2040.png");
    await Snap.Click(w, "Сверить C с моделью");
    Snap.Save(w, outDir, "10-firmware-verify.png");
    await Snap.Click(w, "Запустить на плате");
    Snap.Save(w, outDir, "12-board-run-pico.png");

    // БИХ-фильтр с вкладки 2: сверка кода C с моделью
    w.GetLogicalDescendants().OfType<ComboBox>().First(c => (c.SelectedItem as string)?.StartsWith("передискретизация", StringComparison.Ordinal) == true).SelectedIndex = 1;
    w.GetLogicalDescendants().OfType<TextBox>().First(t => t.Text == "syn384_441").Text = "lp600";
    Dispatcher.UIThread.RunJobs();
    await Snap.Click(w, "Сверить C с моделью");
    Snap.Save(w, outDir, "11-firmware-verify-iir.png");
    w.GetLogicalDescendants().OfType<TabControl>().First().SelectedIndex = 1;
    Dispatcher.UIThread.RunJobs();

    // Ошибка ТЗ: границы перепутаны
    TextBox[] boxes = [.. w.GetLogicalDescendants().OfType<TextBox>()];
    boxes.First(b => b.Text == "45").Text = "55";
    boxes.First(b => b.Text == "55" && b.IsVisible && !ReferenceEquals(b, boxes.First(x => x.Text == "55"))).Text = "45";
    await Snap.Click(w, "Рассчитать фильтр");
    Snap.Save(w, outDir, "4-iir-wrong-spec.png");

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

            return d ?? throw new DirectoryNotFoundException("Не найден корень DSPIIR.");
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont();

    public static string Status(Window w) => w.GetLogicalDescendants().OfType<TextBlock>().First().Text ?? string.Empty;

    public static async Task Until(Func<bool> done, int seconds = 120)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < limit)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }
    }

    /// <summary>Нажатие кнопки по надписи и ожидание ответа сервера (кнопка снова доступна).</summary>
    public static async Task Click(Window w, string caption)
    {
        Button b = w.GetLogicalDescendants().OfType<Button>().First(x => (x.Content as string)?.StartsWith(caption, StringComparison.Ordinal) == true);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(100);
        await Until(() => b.IsEnabled);
        Console.WriteLine($"--- {caption}");
        foreach (TextBox t in w.GetLogicalDescendants().OfType<TextBox>().Where(t => t.IsReadOnly && t.IsEffectivelyVisible && (t.Text?.Length ?? 0) > 0).Take(1))
        {
            Console.WriteLine(t.Text);
        }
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
