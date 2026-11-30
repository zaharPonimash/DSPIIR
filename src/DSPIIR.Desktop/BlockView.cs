using System.Globalization;
using System.Text;
using System.Text.Json;
using AI.Charts.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DSPIIR.Desktop;

/// <summary>
/// Окно звена тракта (открывается нажатием на звено схемы): параметры, АЧХ и развернутая ФЧХ; для КИХ — импульсная
/// характеристика; для полифазной структуры — положения ключа и разбиение на фазы; для фильтра Фэрроу — структурная схема
/// и АЧХ, измеренная прогоном сигналов. Все данные дает инструмент tract_block сервера.
/// </summary>
public sealed class BlockWindow : Window
{
    private const double FloorDb = -140;
    private readonly McpConnection _mcp;
    private readonly Dictionary<string, object?> _args;

    public BlockWindow(McpConnection mcp, Dictionary<string, object?> tract, int block, string caption)
    {
        _mcp = mcp;
        _args = new Dictionary<string, object?>(tract) { ["block"] = block };
        Title = caption;
        Width = 1180;
        Height = 800;
        MinWidth = 720;
        MinHeight = 480;
        Background = Look.Canvas;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new TextBlock { Text = "Сервер считает характеристики звена...", Margin = new Thickness(24), Foreground = Look.Muted };
        Opened += async (_, _) => await Load();
    }

    /// <summary>Готово ли содержимое (ответ сервера получен и показан).</summary>
    public bool Loaded { get; private set; }

    private async Task Load()
    {
        (bool isError, string text) = await _mcp.CallAsync("tract_block", _args);
        Dispatcher.UIThread.Post(() =>
        {
            Content = isError
                ? new SelectableTextBlock { Text = "Сервер сообщил об ошибке: " + text, Margin = new Thickness(24), Foreground = Look.Bad, TextWrapping = TextWrapping.Wrap }
                : Build(JsonDocument.Parse(text).RootElement.Clone());
            Loaded = true;
        });
    }

    private static string F(double v, string format = "0.###") => v.ToString(format, Ui.Ru);

    private static Control Build(JsonElement e)
    {
        string type = e.GetProperty("type").GetString()!;
        JsonElement r = e.GetProperty("response");
        double[] f = [.. Plots.D(r.GetProperty("frequencies")).Select(x => x / 1000)];
        double[] mag = [.. Plots.D(r.GetProperty("magnitudeDb")).Select(x => Math.Max(x, FloorDb))];
        double[] phase = Plots.D(r.GetProperty("phaseUnwrappedDeg"));

        ChartViewControl amp = Plots.Control(), ph = Plots.Control();
        bool farrow = e.GetProperty("farrow").ValueKind == JsonValueKind.Object;
        if (farrow)
        {
            double[] mf = [.. Plots.D(r.GetProperty("measuredFrequencies")).Select(x => x / 1000)];
            double[] mm = [.. Plots.D(r.GetProperty("measuredMagnitudeDb")).Select(x => Math.Max(x, FloorDb))];
            Plots.Lines(amp, "АЧХ: прогон сигналов и модель", "Частота [кГц]", "Усиление [дБ]",
                ("по модели линий", f, mag, Plots.Blue), ("измерено прогоном синусоид", mf, mm, Plots.Red));
        }
        else
        {
            Plots.Lines(amp, "АЧХ", "Частота [кГц]", "Усиление [дБ]", ("АЧХ", f, mag, Plots.Blue));
        }

        Plots.Lines(ph, "ФЧХ (развернутая)", "Частота [кГц]", "Фаза [град]", ("ФЧХ", f, phase, Plots.Red));

        var cards = new List<Control> { Look.Card(amp), Look.Card(ph) };
        Control? wide = null;
        if (farrow)
        {
            wide = Look.Card(new FarrowStructureView(e.GetProperty("farrow")), 4);
            cards.Add(Look.Card(Mono(FarrowText(e.GetProperty("farrow")))));
        }
        else if (e.GetProperty("polyphase").ValueKind == JsonValueKind.Object)
        {
            JsonElement p = e.GetProperty("polyphase");
            cards.Add(Look.Card(Impulse(e.GetProperty("coefficients"), "Импульсная характеристика прототипа")));
            cards.Add(Look.Card(KeyChart(p)));
            cards.Add(Look.Card(PhasesChart(p)));
            cards.Add(Look.Card(Mono(KeyText(p))));
        }
        else if (e.GetProperty("coefficients").ValueKind == JsonValueKind.Array)
        {
            cards.Add(Look.Card(Impulse(e.GetProperty("coefficients"), "Импульсная характеристика (коэффициенты)")));
            cards.Add(Look.Card(Mono(CoefficientText(e.GetProperty("coefficients")))));
        }
        else if (e.GetProperty("sos").ValueKind == JsonValueKind.Array)
        {
            cards.Add(Look.Card(Mono(SosText(e.GetProperty("sos")))));
        }
        else
        {
            cards.Add(Look.Card(Mono(CicText(e))));
        }

        int columns = cards.Count > 4 ? 3 : 2, rows = (cards.Count + columns - 1) / columns;
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", columns))),
            RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("*", rows))),
        };
        for (int i = 0; i < cards.Count; i++)
        {
            Grid.SetRow(cards[i], i / columns);
            Grid.SetColumn(cards[i], i % columns);
            grid.Children.Add(cards[i]);
        }

        string prm = string.Join(", ", e.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {p.Value}"));
        var header = new StackPanel { Margin = new Thickness(14, 12, 14, 4), Spacing = 3 };
        header.Children.Add(new TextBlock
        {
            Text = $"{e.GetProperty("block").GetInt32()}. {e.GetProperty("title").GetString()}" + (prm.Length > 0 ? " — " + prm : string.Empty),
            FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        header.Children.Add(Look.Hint($"Вход {SchemeView.Hz(e.GetProperty("inputRate").GetDouble())}, выход {SchemeView.Hz(e.GetProperty("outputRate").GetDouble())}, " +
            $"задержка {F(e.GetProperty("delayOutputSamples").GetDouble())} отсчета выхода. {r.GetProperty("note").GetString()}. " +
            "Графики: колесо — масштаб, перетаскивание — сдвиг, двойной щелчок — исходный вид."));

        var root = new Grid { RowDefinitions = new RowDefinitions(wide == null ? "Auto,*" : "Auto,Auto,*") };
        root.Children.Add(header);
        if (wide != null)
        {
            Grid.SetRow(wide, 1);
            root.Children.Add(wide);
        }

        Grid.SetRow(grid, wide == null ? 1 : 2);
        root.Children.Add(grid);
        return root;
    }

    private static Control Mono(string text) => new TextBox
    {
        Text = text, IsReadOnly = true, FontFamily = Look.Mono, FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
        AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
    };

    private static ChartViewControl Impulse(JsonElement h, string title)
    {
        ChartViewControl c = Plots.Control();
        double[] y = Plots.D(h), x = [.. Enumerable.Range(0, y.Length).Select(i => (double)i)];
        Plots.Lines(c, title, "Номер коэффициента", "h[n]", ("h[n]", x, y, Plots.Green));
        return c;
    }

    /// <summary>Положение ключа: номер фазы для каждого выходного отсчета за период.</summary>
    private static ChartViewControl KeyChart(JsonElement p)
    {
        ChartViewControl c = Plots.Control();
        double[] key = [.. p.GetProperty("keyPhase").EnumerateArray().Select(v => (double)v.GetInt32())];
        double[] m = [.. Enumerable.Range(0, key.Length).Select(i => (double)i)];
        Plots.Scatter(c, $"Положение ключа (период {key.Length})", "Номер выходного отсчета m", "Номер фазы r", ("фаза r(m)", m, key, Plots.Blue));
        return c;
    }

    /// <summary>Коэффициенты нескольких фаз (первая, четверть, половина, три четверти, последняя).</summary>
    private static ChartViewControl PhasesChart(JsonElement p)
    {
        ChartViewControl c = Plots.Control();
        int count = p.GetProperty("p").GetInt32();
        int[] pick = [.. new[] { 0, count / 4, count / 2, 3 * count / 4, count - 1 }.Distinct().Where(i => i >= 0 && i < count)];
        SkiaSharp.SKColor[] colors = [Plots.Blue, Plots.Green, Plots.Orange, Plots.Red, new SkiaSharp.SKColor(0x7d, 0x3c, 0x98)];
        JsonElement phases = p.GetProperty("phases");
        Plots.Lines(c, $"Фазы: {count} по {p.GetProperty("tapsPerPhase").GetInt32()} коэффициентов", "Номер коэффициента фазы j", "h[r + j·P]",
            [.. pick.Select((r, i) =>
            {
                double[] y = Plots.D(phases[r]);
                return ($"фаза {r}", Enumerable.Range(0, y.Length).Select(j => (double)j).ToArray(), y, colors[i % colors.Length]);
            })]);
        return c;
    }

    private static string KeyText(JsonElement p)
    {
        int pp = p.GetProperty("p").GetInt32(), q = p.GetProperty("q").GetInt32(), period = p.GetProperty("period").GetInt32();
        var sb = new StringBuilder();
        sb.AppendLine($"Фаз P = {pp}, шаг ключа Q = {q}, коэффициентов в фазе {p.GetProperty("tapsPerPhase").GetInt32()}");
        sb.AppendLine($"Период: {period} выходных на {p.GetProperty("inputsPerPeriod").GetInt32()} входных отсчетов");
        sb.AppendLine("Ключ: r(m) = (m·Q + D) mod P, D = " + p.GetProperty("offset").GetInt32());
        sb.AppendLine("y[m] = Σ_j x[n − j]·h[r + j·P], n = ⌊(m·Q + D)/P⌋");
        sb.AppendLine();
        sb.AppendLine("   m  фаза r  вход n  принято  сумма фазы");
        JsonElement key = p.GetProperty("keyPhase"), input = p.GetProperty("keyInput"), adv = p.GetProperty("keyAdvance"), gain = p.GetProperty("phaseGain");
        for (int m = 0; m < period; m++)
        {
            int r = key[m].GetInt32();
            sb.AppendLine($"{m,4}  {r,6}  {input[m].GetInt64(),6}  {adv[m].GetInt32(),7}  {gain[r].GetDouble().ToString("0.00000", Ui.Ru),10}");
        }

        return sb.ToString();
    }

    private static string CoefficientText(JsonElement h)
    {
        var sb = new StringBuilder();
        double[] c = Plots.D(h);
        sb.AppendLine($"Коэффициентов: {c.Length}, сумма {c.Sum().ToString("0.000000", Ui.Ru)}");
        sb.AppendLine();
        for (int i = 0; i < c.Length; i++)
        {
            sb.AppendLine($"h[{i,3}] = {c[i].ToString("0.00000000", Ui.Ru),12}   Q16: {(long)Math.Round(c[i] * 65536),7}");
        }

        return sb.ToString();
    }

    private static string SosText(JsonElement sos)
    {
        var sb = new StringBuilder("Звенья второго порядка (b0, b1, b2, a1, a2), коэффициенты Q16:" + Environment.NewLine + Environment.NewLine);
        int i = 1;
        foreach (JsonElement row in sos.EnumerateArray())
        {
            sb.AppendLine($"{i++,2}: " + string.Join("  ", row.EnumerateArray().Select(v => v.GetDouble().ToString("0.000000", Ui.Ru).PadLeft(10))));
        }

        return sb.ToString();
    }

    private static string CicText(JsonElement e)
    {
        JsonElement p = e.GetProperty("parameters");
        int r = p.GetProperty("R").GetInt32(), k = p.GetProperty("K").GetInt32();
        bool down = e.GetProperty("type").GetString() == "cic_dec";
        var sb = new StringBuilder();
        sb.AppendLine(down ? "Интегрально-гребенчатый фильтр, понижение частоты" : "Интегрально-гребенчатый фильтр, повышение частоты");
        sb.AppendLine();
        sb.AppendLine(down
            ? $"x → {k} интеграторов → ключ ↓{r} → {k} гребенок → 1/R^K → y"
            : $"x → {k} гребенок → ключ ↑{r} → {k} интеграторов → 1/R^(K−1) → y");
        sb.AppendLine();
        sb.AppendLine($"R = {r}, K = {k}");
        sb.AppendLine("Передаточная функция: H(z) = ((1 − z^(−R)) / (1 − z^(−1)))^K");
        sb.AppendLine($"Нули АЧХ на частотах, кратных {SchemeView.Hz((down ? e.GetProperty("outputRate") : e.GetProperty("inputRate")).GetDouble())}");
        sb.AppendLine("Умножений нет: только сложения и сдвиг (или деление) на нормировке.");
        return sb.ToString();
    }

    private static string FarrowText(JsonElement f)
    {
        int order = f.GetProperty("order").GetInt32();
        var sb = new StringBuilder();
        sb.AppendLine($"Полином Лагранжа степени p = {order}");
        sb.AppendLine($"Шаг по входу F_вх/F_вых = {f.GetProperty("step").GetDouble().ToString("0.000000000", Ui.Ru)}");
        sb.AppendLine($"Положение первого выходного отсчета: {F(f.GetProperty("startPosition").GetDouble())}");
        sb.AppendLine();
        sb.AppendLine("Матрица Фэрроу C[k, j] (строка — степень μ, столбец — узел):");
        sb.AppendLine("        " + string.Join(" ", f.GetProperty("nodes").EnumerateArray().Select(n => ("x[" + n.GetInt32().ToString("+0;-0;0", CultureInfo.InvariantCulture) + "]").PadLeft(9))));
        int k = 0;
        foreach (JsonElement row in f.GetProperty("matrix").EnumerateArray())
        {
            sb.AppendLine($"μ^{k++}:    " + string.Join(" ", row.EnumerateArray().Select(v => v.GetDouble().ToString("0.00000", Ui.Ru).PadLeft(9))));
        }

        sb.AppendLine();
        sb.AppendLine("v_k = Σ_j C[k, j]·x[n + j];  y = (…(v_p·μ + v_(p−1))·μ + …)·μ + v_0");
        return sb.ToString();
    }
}

/// <summary>
/// Структурная схема фильтра Фэрроу: линия задержки с узлами, p + 1 КИХ-фильтров с постоянными коэффициентами (строки матрицы)
/// и схема Горнера по дробной части положения μ. Рисует матрицу из ответа сервера.
/// </summary>
public sealed class FarrowStructureView : Control
{
    private static readonly IPen Wire = new Pen(Look.Muted, 1.3);
    private static readonly IPen Edge = new Pen(Look.Accent, 1.4);
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#EEF4FF"));
    private readonly int[] _nodes;
    private readonly double[][] _c;

    public FarrowStructureView(JsonElement farrow)
    {
        _nodes = [.. farrow.GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32())];
        _c = [.. farrow.GetProperty("matrix").EnumerateArray().Select(r => Plots.D(r))];
        Height = 96 + (_c.Length * 40);
        MinWidth = 700;
        Margin = new Thickness(6);
    }

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        int rows = _c.Length, cols = _nodes.Length;
        double w = Bounds.Width, left = 96, right = w - 330, top = 44, rowH = 40;
        double colW = Math.Max(60, (right - left) / cols);

        ctx.DrawText(Text("x(n)", 13, Look.Text, FontWeight.SemiBold), new Point(8, 12));
        ctx.DrawLine(Wire, new Point(48, 22), new Point(left + ((cols - 0.5) * colW), 22));

        // Узлы линии задержки: от самого нового отсчета к самому старому
        for (int j = 0; j < cols; j++)
        {
            double x = left + ((j + 0.5) * colW);
            int node = _nodes[cols - 1 - j];
            ctx.DrawEllipse(Look.Accent, null, new Point(x, 22), 3, 3);
            ctx.DrawText(Text("x[n" + (node == 0 ? string.Empty : node.ToString("+0;-0", CultureInfo.InvariantCulture)) + "]", 11, Look.Muted), new Point(x + 6, 4));
            if (j < cols - 1)
            {
                var box = new Rect(x + (colW / 2) - 15, 13, 30, 18);
                ctx.DrawRectangle(Brushes.White, Edge, box, 3, 3);
                ctx.DrawText(Text("z⁻¹", 10, Look.Text), new Point(box.X + 6, box.Y + 2));
            }

            ctx.DrawLine(Wire, new Point(x, 22), new Point(x, top + ((rows - 1) * rowH) + 14));
        }

        // Строки: КИХ-фильтр степени k, от старшей степени к младшей (порядок схемы Горнера)
        double sumX = right + 26, hornerX = right + 150;
        for (int i = 0; i < rows; i++)
        {
            int k = rows - 1 - i;
            double y = top + (i * rowH) + 14;
            ctx.DrawText(Text($"v{Sub(k)} (μ{Sup(k)})", 12, Look.Text, FontWeight.SemiBold), new Point(8, y - 9));
            for (int j = 0; j < cols; j++)
            {
                double x = left + ((j + 0.5) * colW), value = _c[k][cols - 1 - j];
                bool zero = Math.Abs(value) < 1e-12;
                var cell = new Rect(x - 27, y - 11, 54, 22);
                ctx.DrawRectangle(zero ? Brushes.White : Fill, zero ? new Pen(Look.Line, 1) : Edge, cell, 4, 4);
                FormattedText t = Text(zero ? "0" : Fraction(value), 11, zero ? Look.Muted : Look.Text);
                ctx.DrawText(t, new Point(x - (t.Width / 2), y - (t.Height / 2)));
            }

            ctx.DrawLine(Wire, new Point(left + ((cols - 0.5) * colW) + 27, y), new Point(sumX - 12, y));
            ctx.DrawEllipse(Brushes.White, Edge, new Point(sumX, y), 12, 12);
            ctx.DrawText(Text("Σ", 13, Look.Text), new Point(sumX - 5, y - 9));
            ctx.DrawLine(Wire, new Point(sumX + 12, y), new Point(hornerX - 11, y));

            // Схема Горнера: сверху вниз, между строками умножение на μ
            ctx.DrawEllipse(Brushes.White, Edge, new Point(hornerX, y), 11, 11);
            ctx.DrawText(Text(i == 0 ? "•" : "+", 13, Look.Text), new Point(hornerX - 4, y - 9));
            if (i < rows - 1)
            {
                double my = y + (rowH / 2);
                ctx.DrawLine(Wire, new Point(hornerX, y + 11), new Point(hornerX, my - 8));
                ctx.DrawRectangle(Fill, Edge, new Rect(hornerX - 16, my - 8, 32, 16), 3, 3);
                ctx.DrawText(Text("× μ", 10, Look.Text), new Point(hornerX - 10, my - 7));
                ctx.DrawLine(Wire, new Point(hornerX, my + 8), new Point(hornerX, y + rowH - 11));
            }
            else
            {
                ctx.DrawLine(Wire, new Point(hornerX + 11, y), new Point(hornerX + 70, y));
                ctx.DrawLine(Wire, new Point(hornerX + 70, y), new Point(hornerX + 62, y - 5));
                ctx.DrawLine(Wire, new Point(hornerX + 70, y), new Point(hornerX + 62, y + 5));
                ctx.DrawText(Text("y(m)", 13, Look.Text, FontWeight.SemiBold), new Point(hornerX + 76, y - 9));
            }
        }

        ctx.DrawText(Text("μ — дробная часть положения выходного отсчета; целая часть выбирает узлы", 11, Look.Muted),
            new Point(left, top + (rows * rowH) + 10));
    }

    private static string Sub(int k) => "₀₁₂₃₄₅₆₇₈₉"[k].ToString();

    private static string Sup(int k) => "⁰¹²³⁴⁵⁶⁷⁸⁹"[k].ToString();

    /// <summary>Коэффициент обыкновенной дробью, если знаменатель небольшой (у Лагранжа — делители p!).</summary>
    private static string Fraction(double v)
    {
        foreach (int den in new[] { 1, 2, 3, 4, 6, 8, 12, 24, 120 })
        {
            double num = v * den;
            if (Math.Abs(num - Math.Round(num)) < 1e-9)
            {
                long n = (long)Math.Round(num);
                return den == 1 ? n.ToString(CultureInfo.InvariantCulture) : $"{(n < 0 ? "−" : string.Empty)}{Math.Abs(n)}/{den}";
            }
        }

        return v.ToString("0.####", Ui.Ru);
    }

    private static FormattedText Text(string s, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Inter", FontStyle.Normal, weight), size, brush);
}
