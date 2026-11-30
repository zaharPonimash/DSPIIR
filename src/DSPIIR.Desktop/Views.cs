using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;

namespace DSPIIR.Desktop;

/// <summary>Звено на схеме: название, параметры и частоты (как пришли от сервера).</summary>
public sealed record SchemeBlock(string Title, string Parameters, double InputRate, double OutputRate);

/// <summary>
/// Схема тракта: вход x(n) с частотой F_S, звенья прямоугольниками с параметрами, частоты между звеньями, выход y(n)
/// с частотой F_T. Под схемой строка ТЗ. Рисует ответ сервера, ничего не считает. Нажатие на звено сообщает его номер
/// (событие <see cref="BlockClicked"/>): по нему открывается окно характеристик звена.
/// </summary>
public sealed class SchemeView : Control
{
    private static readonly IBrush Box = new SolidColorBrush(Color.Parse("#EEF4FF"));
    private static readonly IPen Border = new Pen(new SolidColorBrush(Color.Parse("#2F6BEA")), 1.5);
    private static readonly IPen Arrow = new Pen(Look.Muted, 1.5);
    private static readonly IBrush BoxHover = new SolidColorBrush(Color.Parse("#DCE8FF"));
    private static readonly IPen BorderHover = new Pen(new SolidColorBrush(Color.Parse("#2F6BEA")), 2.5);
    private IReadOnlyList<SchemeBlock> _blocks = [];
    private Rect[] _boxes = [];
    private int _hover = -1;
    private string _spec = string.Empty;

    /// <summary>Нажато звено: номер от входа, с единицы.</summary>
    public event Action<int>? BlockClicked;

    /// <summary>Число звеньев на схеме.</summary>
    public int BlockCount => _blocks.Count;

    /// <summary>Нажатие на звено из программы (снимки окна, тесты).</summary>
    public void Click(int block) => BlockClicked?.Invoke(block);

    private int Hit(Point p) => Array.FindIndex(_boxes, r => r.Contains(p));

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int hit = Hit(e.GetPosition(this));
        if (hit != _hover)
        {
            _hover = hit;
            Cursor = hit >= 0 ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        int hit = Hit(e.GetPosition(this));
        if (hit >= 0)
        {
            BlockClicked?.Invoke(hit + 1);
            e.Handled = true;
        }
    }

    public SchemeView()
    {
        MinHeight = 150;
        Margin = new Thickness(4);
        ToolTip.SetTip(this, "Нажмите на звено: АЧХ и ФЧХ, коэффициенты, фазы и положения ключа, структура фильтра Фэрроу");
    }

    public void Show(IReadOnlyList<SchemeBlock> blocks, string spec)
    {
        _blocks = blocks;
        _boxes = [];
        _hover = -1;
        _spec = spec;
        MinWidth = blocks.Count == 0 ? 0 : 2 * 70 + blocks.Count * (130 + 64) + 64;
        InvalidateVisual();
    }

    /// <summary>Звенья из ответа resampler_design (system.blocks) или firmware_* (blocks).</summary>
    public static IReadOnlyList<SchemeBlock> FromJson(JsonElement blocks) =>
        [.. blocks.EnumerateArray().Select(b =>
        {
            string title = b.TryGetProperty("title", out JsonElement t) ? t.GetString()! : b.GetProperty("type").GetString()!;
            IEnumerable<JsonProperty> prm = b.TryGetProperty("parameters", out JsonElement p)
                ? p.EnumerateObject()
                : b.EnumerateObject().Where(x => x.Name is not ("type" or "title" or "inputRate" or "outputRate" or "inc" or "hist"));
            string text = string.Join(", ", prm.Where(x => x.Value.ValueKind != JsonValueKind.Object && x.Value.ValueKind != JsonValueKind.Array)
                .Select(x => $"{x.Name} = {Value(x.Value)}"));
            return new SchemeBlock(title, text, b.GetProperty("inputRate").GetDouble(), b.GetProperty("outputRate").GetDouble());
        })];

    private static string Value(JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0.######", Ui.Ru) : v.ToString();

    public static string Hz(double f) => f >= 1000 ? (f / 1000).ToString("0.###", Ui.Ru) + " кГц" : f.ToString("0.##", Ui.Ru) + " Гц";

    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        ctx.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (_blocks.Count == 0)
        {
            ctx.DrawText(Fmt("Схема появится после расчета", 13, Brushes.Gray), new Point(12, 12));
            return;
        }

        double w = Bounds.Width, h = Bounds.Height;
        const double ioWidth = 70, gap = 64, pad = 8;
        double boxW = Math.Max(120, (w - 2 * ioWidth - gap * (_blocks.Count + 1)) / _blocks.Count);
        FormattedText[] titles = [.. _blocks.Select(b => Fmt(b.Title, 13, Look.Text, boxW - 2 * pad, FontWeight.SemiBold))];
        FormattedText[] prms = [.. _blocks.Select(b => Fmt(b.Parameters.Replace(", ", "\n"), 11, Look.Muted, boxW - 2 * pad))];
        double boxH = Enumerable.Range(0, _blocks.Count).Max(i => titles[i].Height + prms[i].Height) + 3 * pad;
        double y = 26, mid = y + boxH / 2, x = 6;
        _boxes = new Rect[_blocks.Count];

        ctx.DrawText(Fmt("x(n)", 13, Look.Text), new Point(x, mid - 20));
        ctx.DrawText(Fmt(Hz(_blocks[0].InputRate), 12, Look.Muted), new Point(x, mid + 4));
        x += ioWidth - 12;
        for (int i = 0; i < _blocks.Count; i++)
        {
            DrawArrow(ctx, new Point(x, mid), new Point(x + gap, mid));
            if (i > 0)
            {
                ctx.DrawText(Fmt(Hz(_blocks[i].InputRate), 11, Look.Muted), new Point(x + 4, mid + 4));
            }

            x += gap;
            _boxes[i] = new Rect(x, y, boxW, boxH);
            ctx.DrawRectangle(i == _hover ? BoxHover : Box, i == _hover ? BorderHover : Border, _boxes[i], 6, 6);
            ctx.DrawText(titles[i], new Point(x + pad, y + pad));
            ctx.DrawText(prms[i], new Point(x + pad, y + 2 * pad + titles[i].Height));
            x += boxW;
        }

        DrawArrow(ctx, new Point(x, mid), new Point(x + gap, mid));
        ctx.DrawText(Fmt("y(n)", 13, Look.Text), new Point(x + gap + 6, mid - 20));
        ctx.DrawText(Fmt(Hz(_blocks[^1].OutputRate), 12, Look.Muted), new Point(x + gap + 6, mid + 4));
        ctx.DrawText(Fmt(_spec, 12, Look.Text, w - 16), new Point(8, Math.Min(h - 20, y + boxH + 10)));
        ctx.DrawText(Fmt("Нажмите на звено, чтобы увидеть его характеристики", 11, Look.Muted), new Point(8, 4));
    }

    private static void DrawArrow(DrawingContext ctx, Point a, Point b)
    {
        ctx.DrawLine(Arrow, a, b);
        ctx.DrawLine(Arrow, b, new Point(b.X - 8, b.Y - 5));
        ctx.DrawLine(Arrow, b, new Point(b.X - 8, b.Y + 5));
    }

    private static FormattedText Fmt(string s, double size, IBrush brush, double maxWidth = 0, FontWeight weight = FontWeight.Normal)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Inter", FontStyle.Normal, weight), size, brush);
        if (maxWidth > 0)
        {
            ft.MaxTextWidth = maxWidth;
        }

        return ft;
    }
}
/// <summary>Сгенерированный код: список файлов и редактор с подсветкой синтаксиса (только чтение).</summary>
public sealed class CodeView : Grid
{
    private readonly ListBox _files = new() { Width = 200, Background = Brushes.Transparent, Margin = new Thickness(0, 4, 8, 0) };
    private readonly TextEditor _editor = new()
    {
        IsReadOnly = true, ShowLineNumbers = true, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = 13,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };

    private List<(string File, string Syntax, string Text)> _sources = [];

    public CodeView()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        _files.SelectionChanged += (_, _) => ShowSelected();
        SetColumn(_editor, 1);
        Children.Add(_files);
        Children.Add(_editor);
    }

    public string? SelectedFile => _files.SelectedItem as string;

    public string EditorText => _editor.Text;

    /// <summary>Файлы из ответа firmware_generate (sources: file, syntax, text). Сначала показывается главный файл схемы.</summary>
    public void Show(JsonElement sources, string preferred)
    {
        _sources = [.. sources.EnumerateArray().Select(s => (s.GetProperty("file").GetString()!, s.GetProperty("syntax").GetString()!, s.GetProperty("text").GetString()!))];
        _files.ItemsSource = _sources.Select(s => s.File).ToList();
        int i = _sources.FindIndex(s => s.File == preferred);
        _files.SelectedIndex = i >= 0 ? i : 0;
    }

    public void Select(string file) => _files.SelectedItem = file;

    private void ShowSelected()
    {
        int i = _files.SelectedIndex;
        if (i < 0 || i >= _sources.Count)
        {
            return;
        }

        (_, string syntax, string text) = _sources[i];
        _editor.SyntaxHighlighting = syntax switch
        {
            "c" => HighlightingManager.Instance.GetDefinition("C++"),
            "python" => HighlightingManager.Instance.GetDefinition("Python"),
            "json" => HighlightingManager.Instance.GetDefinition("Json") ?? HighlightingManager.Instance.GetDefinition("JavaScript"),
            _ => null,
        };
        _editor.Text = text;
        _editor.ScrollToHome();
    }
}

/// <summary>Спецификация: пары «параметр — значение» по разделам.</summary>
public sealed class SpecView : ScrollViewer
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(8), Spacing = 2 };

    public SpecView()
    {
        Content = _panel;
    }

    public void Show(IEnumerable<(string Section, IEnumerable<(string Name, string Value)> Rows)> sections)
    {
        _panel.Children.Clear();
        foreach ((string section, IEnumerable<(string, string)> rows) in sections)
        {
            _panel.Children.Add(Look.Section(section));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*") };
            int r = 0;
            foreach ((string name, string value) in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var n = new TextBlock { Text = name, Foreground = Look.Muted, Margin = new Thickness(0, 1), TextWrapping = TextWrapping.Wrap };
                var v = new SelectableTextBlock { Text = value, Margin = new Thickness(8, 1, 0, 1), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(n, r);
                Grid.SetRow(v, r);
                Grid.SetColumn(v, 1);
                grid.Children.Add(n);
                grid.Children.Add(v);
                r++;
            }

            _panel.Children.Add(grid);
        }
    }

    public void Message(string text, bool error = false)
    {
        _panel.Children.Clear();
        _panel.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = error ? Look.Bad : Look.Text });
    }
}
