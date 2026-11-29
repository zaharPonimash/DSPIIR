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
/// с частотой F_T. Под схемой строка ТЗ. Рисует ответ сервера, ничего не считает.
/// </summary>
public sealed class SchemeView : Control
{
    private static readonly IBrush Box = new SolidColorBrush(Color.Parse("#EAF1FB"));
    private static readonly IPen Border = new Pen(new SolidColorBrush(Color.Parse("#1F5FBF")), 1.5);
    private static readonly IPen Arrow = new Pen(Brushes.DimGray, 1.5);
    private IReadOnlyList<SchemeBlock> _blocks = [];
    private string _spec = string.Empty;

    public SchemeView()
    {
        MinHeight = 150;
        Margin = new Thickness(4);
    }

    public void Show(IReadOnlyList<SchemeBlock> blocks, string spec)
    {
        _blocks = blocks;
        _spec = spec;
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
        FormattedText[] titles = [.. _blocks.Select(b => Fmt(b.Title, 13, Brushes.Black, boxW - 2 * pad, FontWeight.SemiBold))];
        FormattedText[] prms = [.. _blocks.Select(b => Fmt(b.Parameters.Replace(", ", "\n"), 11, Brushes.DimGray, boxW - 2 * pad))];
        double boxH = Enumerable.Range(0, _blocks.Count).Max(i => titles[i].Height + prms[i].Height) + 3 * pad;
        double y = 12, mid = y + boxH / 2, x = 6;

        ctx.DrawText(Fmt("x(n)", 13, Brushes.Black), new Point(x, mid - 20));
        ctx.DrawText(Fmt(Hz(_blocks[0].InputRate), 12, Brushes.DimGray), new Point(x, mid + 4));
        x += ioWidth - 12;
        for (int i = 0; i < _blocks.Count; i++)
        {
            DrawArrow(ctx, new Point(x, mid), new Point(x + gap, mid));
            if (i > 0)
            {
                ctx.DrawText(Fmt(Hz(_blocks[i].InputRate), 11, Brushes.DimGray), new Point(x + 4, mid + 4));
            }

            x += gap;
            ctx.DrawRectangle(Box, Border, new Rect(x, y, boxW, boxH), 6, 6);
            ctx.DrawText(titles[i], new Point(x + pad, y + pad));
            ctx.DrawText(prms[i], new Point(x + pad, y + 2 * pad + titles[i].Height));
            x += boxW;
        }

        DrawArrow(ctx, new Point(x, mid), new Point(x + gap, mid));
        ctx.DrawText(Fmt("y(n)", 13, Brushes.Black), new Point(x + gap + 6, mid - 20));
        ctx.DrawText(Fmt(Hz(_blocks[^1].OutputRate), 12, Brushes.DimGray), new Point(x + gap + 6, mid + 4));
        ctx.DrawText(Fmt(_spec, 12, Brushes.Black, w - 16), new Point(8, Math.Min(h - 20, y + boxH + 10)));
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
    private readonly ListBox _files = new() { Width = 220 };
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
            _panel.Children.Add(new TextBlock { Text = section, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 8, 0, 2) });
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("260,*") };
            int r = 0;
            foreach ((string name, string value) in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var n = new TextBlock { Text = name, Foreground = Brushes.DimGray, Margin = new Thickness(0, 1), TextWrapping = TextWrapping.Wrap };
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
        _panel.Children.Add(new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = error ? Brushes.Firebrick : Brushes.Black });
    }
}
