using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace DSPIIR.Desktop;

/// <summary>
/// Оформление клиента: одна палитра, скругленные карточки на светлом фоне, акцентный цвет для главного действия. Стили задаются
/// один раз для приложения (кнопки, поля, списки, вкладки), окна и вкладки только раскладывают элементы.
/// </summary>
internal static class Look
{
    public static readonly Color AccentColor = Color.Parse("#2F6BEA");
    public static readonly IBrush Accent = new SolidColorBrush(AccentColor);
    public static readonly IBrush AccentSoft = new SolidColorBrush(Color.Parse("#EAF1FE"));
    public static readonly IBrush Canvas = new SolidColorBrush(Color.Parse("#F3F5F8"));
    public static readonly IBrush Surface = Brushes.White;
    public static readonly IBrush Subtle = new SolidColorBrush(Color.Parse("#F8F9FB"));
    public static readonly IBrush Line = new SolidColorBrush(Color.Parse("#E2E6EC"));
    public static readonly IBrush Text = new SolidColorBrush(Color.Parse("#1B2330"));
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#667085"));
    public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#16A34A"));
    public static readonly IBrush Warn = new SolidColorBrush(Color.Parse("#D97706"));
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#DC2626"));
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New, monospace");

    /// <summary>Тема приложения: Fluent со своим акцентом, свои цвета элементов и общие стили.</summary>
    public static void Apply(Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Light;
        app.Styles.Add(new FluentTheme
        {
            Palettes = { [ThemeVariant.Light] = new ColorPaletteResources { Accent = AccentColor } },
        });

        IBrush hover = new SolidColorBrush(Color.Parse("#F1F4F9")), pressed = new SolidColorBrush(Color.Parse("#E6EBF2"));
        IBrush lineStrong = new SolidColorBrush(Color.Parse("#C9D0DA")), disabledText = new SolidColorBrush(Color.Parse("#A3ACB9"));
        var r = app.Resources;
        r["ControlCornerRadius"] = new CornerRadius(7);
        r["OverlayCornerRadius"] = new CornerRadius(10);
        foreach (string kind in new[] { "Button", "ToggleButton" })
        {
            r[kind + "Background"] = Surface;
            r[kind + "BackgroundPointerOver"] = hover;
            r[kind + "BackgroundPressed"] = pressed;
            r[kind + "BackgroundDisabled"] = Subtle;
            r[kind + "Foreground"] = Text;
            r[kind + "ForegroundPointerOver"] = Text;
            r[kind + "ForegroundPressed"] = Text;
            r[kind + "ForegroundDisabled"] = disabledText;
            r[kind + "BorderBrush"] = lineStrong;
            r[kind + "BorderBrushPointerOver"] = lineStrong;
            r[kind + "BorderBrushPressed"] = lineStrong;
            r[kind + "BorderBrushDisabled"] = Line;
        }

        r["TextControlBackground"] = Surface;
        r["TextControlBackgroundPointerOver"] = Surface;
        r["TextControlBackgroundFocused"] = Surface;
        r["TextControlBackgroundDisabled"] = Subtle;
        r["TextControlBorderBrush"] = lineStrong;
        r["TextControlBorderBrushPointerOver"] = Muted;
        r["TextControlBorderBrushDisabled"] = Line;
        r["ComboBoxBackground"] = Surface;
        r["ComboBoxBackgroundPointerOver"] = hover;
        r["ComboBoxBorderBrush"] = lineStrong;
        r["ComboBoxBorderBrushPointerOver"] = Muted;
        r["MenuFlyoutPresenterBackground"] = Surface;
        r["MenuFlyoutPresenterBorderBrush"] = Line;
        r["ExpanderHeaderBackground"] = Surface;
        r["ExpanderHeaderBackgroundPointerOver"] = hover;
        r["ExpanderHeaderBorderBrush"] = Line;
        r["ExpanderHeaderBorderBrushPointerOver"] = Line;
        r["ExpanderContentBackground"] = Surface;
        r["ExpanderContentBorderBrush"] = Line;
        r["ExpanderMinHeight"] = 34.0;

        var one = new Thickness(1);
        app.Styles.Add(Rule<Window>(true, (TemplatedControl.BackgroundProperty, Canvas), (TemplatedControl.FontSizeProperty, 13.5), (TemplatedControl.ForegroundProperty, Text)));
        app.Styles.Add(Rule<Button>(false, (TemplatedControl.BorderThicknessProperty, one), (TemplatedControl.PaddingProperty, new Thickness(14, 7)),
            (Layoutable.MinHeightProperty, 34.0), (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Center)));
        app.Styles.Add(Rule<ToggleButton>(false, (TemplatedControl.BorderThicknessProperty, one), (TemplatedControl.PaddingProperty, new Thickness(12, 6))));
        app.Styles.Add(Rule<TextBox>(false, (TemplatedControl.BorderThicknessProperty, one), (Layoutable.MinHeightProperty, 34.0),
            (TemplatedControl.PaddingProperty, new Thickness(10, 7))));
        app.Styles.Add(Rule<ComboBox>(false, (TemplatedControl.BorderThicknessProperty, one), (Layoutable.MinHeightProperty, 34.0)));
        app.Styles.Add(Rule<TabItem>(false, (TemplatedControl.FontSizeProperty, 14.0), (TemplatedControl.FontWeightProperty, FontWeight.SemiBold),
            (Layoutable.MinHeightProperty, 40.0), (TemplatedControl.PaddingProperty, new Thickness(14, 0))));
        app.Styles.Add(Rule<TabControl>(false, (TemplatedControl.PaddingProperty, new Thickness(0))));
        app.Styles.Add(Rule<Menu>(false, (TemplatedControl.BackgroundProperty, Brushes.Transparent)));
        app.Styles.Add(Rule<ToolTip>(false, (TemplatedControl.BackgroundProperty, Text), (TemplatedControl.ForegroundProperty, Brushes.White),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0)), (TemplatedControl.PaddingProperty, new Thickness(10, 7)), (Layoutable.MaxWidthProperty, 420.0)));
    }

    private static Style Rule<T>(bool derived, params (AvaloniaProperty Property, object Value)[] setters)
        where T : StyledElement
    {
        var style = new Style(x => derived ? x.Is<T>() : x.OfType<T>());
        foreach ((AvaloniaProperty p, object v) in setters)
        {
            style.Setters.Add(new Setter(p, v));
        }

        return style;
    }

    /// <summary>Карточка: белая поверхность со скруглением и тонкой рамкой.</summary>
    public static Border Card(Control child, double padding = 10) => new()
    {
        Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(padding),
        Margin = new Thickness(5), Child = child, ClipToBounds = true,
    };

    public static TextBlock Title(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Text };

    /// <summary>Заголовок раздела формы: мелкие прописные буквы.</summary>
    public static TextBlock Section(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Muted, LetterSpacing = 0.6, Margin = new Thickness(0, 14, 0, 2),
    };

    public static TextBlock Hint(string text) => new() { Text = text, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap };

    /// <summary>Главное действие: кнопка акцентного цвета.</summary>
    public static T Primary<T>(T button)
        where T : Button
    {
        button.Classes.Add("accent");
        return button;
    }

    /// <summary>Метка-пилюля: точка состояния и текст.</summary>
    public static Border Chip(Control dot, Control text) => new()
    {
        Background = Canvas, CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 5), VerticalAlignment = VerticalAlignment.Center,
        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { dot, text } },
    };

    public static Avalonia.Controls.Shapes.Ellipse Dot(IBrush brush) => new() { Width = 8, Height = 8, Fill = brush, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Знак программы: синусоида на акцентном квадрате.</summary>
    public static Control Logo(double size = 30) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.28), Background = Accent, VerticalAlignment = VerticalAlignment.Center,
        Child = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 2,10 C 5,0 8,0 11,10 S 17,20 20,10"), Stroke = Brushes.White, StrokeThickness = 2.2, Width = 22, Height = 20,
            StrokeLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
