using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace DSPIIR.Desktop;

/// <summary>Окно «Создать проект» (как в DSPIIR 1.0): имя, описание, частота дискретизации с проверкой ввода.</summary>
public sealed class ProjectDialog : Window
{
    private readonly TextBox _name = new() { Text = "Новый проект", Width = 260 };
    private readonly TextBox _desc = new() { Width = 260, Height = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _fd = new() { Width = 260, Watermark = "Гц" };
    private readonly TextBlock _check = new() { Foreground = Look.Muted, Text = "Введите частоту дискретизации", FontSize = 12.5 };
    private readonly Button _ok = new() { Content = "OK", Width = 100, IsEnabled = false };

    public ProjectDialog()
    {
        Title = "Создать проект";
        Width = 440;
        Background = Look.Surface;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _fd.TextChanged += (_, _) => Validate();
        _ok.Click += (_, _) => Close(new Project { Name = _name.Text?.Trim() ?? string.Empty, Description = _desc.Text, Fd = int.Parse(_fd.Text!.Trim(), CultureInfo.InvariantCulture) });
        var cancel = new Button { Content = "Отмена", Width = 100 };
        cancel.Click += (_, _) => Close(null);

        Content = Ui.Dialog("Новый проект", "Частота дискретизации проекта используется при расчете всех его фильтров.",
            Ui.Row("Имя проекта", _name), Ui.Row("Описание", _desc), Ui.Row("Частота дискретизации, Гц", _fd), _check, Ui.Buttons(_ok, cancel));
    }

    /// <summary>Частота введена корректно: целое число больше 2 Гц (правило DSPIIR 1.0).</summary>
    public static bool IsValidFd(string? text) => int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fd) && fd > 2;

    public void SetSampleRate(string text) => _fd.Text = text;

    private void Validate()
    {
        bool ok = IsValidFd(_fd.Text);
        _ok.IsEnabled = ok;
        _check.Text = string.IsNullOrWhiteSpace(_fd.Text) ? "Введите частоту дискретизации" : ok ? "Частота введена корректно!" : "Частота введена не корректно!";
        _check.Foreground = string.IsNullOrWhiteSpace(_fd.Text) ? Look.Muted : ok ? Look.Ok : Look.Bad;
    }
}

/// <summary>
/// Окно ТЗ фильтра (как окно ФНЧ/ФВЧ DSPIIR 1.0): границы полос, неравномерность и затухание. Для ПФ и РФ границы
/// задаются парами; для биквада — частота и добротность.
/// </summary>
public sealed class FilterSpecDialog : Window
{
    private readonly FilterSpec _spec;
    private readonly TextBox _pass = new() { Width = 200 }, _stop = new() { Width = 200 };
    private readonly TextBox _ripple = new() { Width = 200 }, _atten = new() { Width = 200 }, _q = new() { Width = 200 }, _taps = new() { Width = 200 };
    private readonly TextBlock _check = new() { Foreground = Look.Bad, TextWrapping = TextWrapping.Wrap };

    public FilterSpecDialog(FilterSpec spec, int fd)
    {
        _spec = spec;
        bool two = spec.BandType is "bandpass" or "bandstop";
        Title = $"{Ui.FamilyTitle(spec.Family)}: {Ui.BandTitle(spec.BandType)} (Fd = {fd} Гц)";
        Width = 460;
        Background = Look.Surface;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        double[] p = spec.PassEdges.Length > 0 ? spec.PassEdges : Default(spec.BandType, fd, true);
        double[] s = spec.StopEdges.Length > 0 ? spec.StopEdges : Default(spec.BandType, fd, false);
        _pass.Text = Ui.Join(p);
        _stop.Text = Ui.Join(s);
        _ripple.Text = spec.RippleDb.ToString(CultureInfo.InvariantCulture);
        _atten.Text = spec.AttenuationDb.ToString(CultureInfo.InvariantCulture);
        _q.Text = spec.Q.ToString("0.####", CultureInfo.InvariantCulture);
        _taps.Text = spec.Taps.ToString(CultureInfo.InvariantCulture);

        var ok = new Button { Content = "OK", Width = 100 };
        ok.Click += (_, _) => Accept(two);
        var cancel = new Button { Content = "Отмена", Width = 100 };
        cancel.Click += (_, _) => Close(null);

        Control[] rows = spec.IsBiquad
            ? [Ui.Row("Частота среза (центральная), Гц", _pass), Ui.Row("Добротность Q", _q)]
            :
            [
                Ui.Row(two ? "Границы пропускания f1; f2, Гц" : "Граница пропускания fPass, Гц", _pass),
                Ui.Row(two ? "Границы задерживания f1; f2, Гц" : "Граница задерживания fStop, Гц", _stop),
                Ui.Row("Неравномерность aPass, дБ", _ripple), Ui.Row("Затухание aStop, дБ", _atten),
                .. (spec.IsFir ? new[] { Ui.Row("Число коэффициентов (0 — по ТЗ)", _taps) } : []),
            ];
        Content = Ui.Dialog(Ui.FamilyTitle(spec.Family), $"{Ui.BandTitle(spec.BandType)} · частота дискретизации проекта {fd} Гц", [.. rows, _check, Ui.Buttons(ok, cancel)]);
    }

    /// <summary>Значения по умолчанию: доли частоты Найквиста, чтобы ТЗ сразу было корректным.</summary>
    private static double[] Default(string band, int fd, bool pass)
    {
        double n = fd / 2.0;
        return band switch
        {
            "lowpass" => [Math.Round(n * (pass ? 0.20 : 0.30))],
            "highpass" => [Math.Round(n * (pass ? 0.30 : 0.20))],
            "bandpass" => pass ? [Math.Round(n * 0.30), Math.Round(n * 0.50)] : [Math.Round(n * 0.20), Math.Round(n * 0.60)],
            _ => pass ? [Math.Round(n * 0.20), Math.Round(n * 0.60)] : [Math.Round(n * 0.30), Math.Round(n * 0.50)],
        };
    }

    private void Accept(bool two)
    {
        try
        {
            double[] p = Ui.Numbers(_pass.Text), s = Ui.Numbers(_stop.Text);
            int need = two ? 2 : 1;
            if (p.Length != need || (!_spec.IsBiquad && s.Length != need))
            {
                _check.Text = two ? "Для ПФ и РФ нужны две границы через «;»." : "Нужна одна частота в каждом поле.";
                return;
            }

            _spec.PassEdges = p;
            _spec.StopEdges = _spec.IsBiquad ? [] : s;
            _spec.RippleDb = Ui.Number(_ripple.Text);
            _spec.AttenuationDb = Ui.Number(_atten.Text);
            _spec.Q = Ui.Number(_q.Text);
            _spec.Taps = (int)Ui.Number(_taps.Text);
            Close(_spec);
        }
        catch (FormatException)
        {
            _check.Text = "Проверьте числа: десятичный разделитель — точка или запятая, несколько частот — через «;».";
        }
    }
}

/// <summary>Общие элементы окон.</summary>
internal static class Ui
{
    public static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string FamilyTitle(string family) => family switch
    {
        "butterworth" => "Фильтр Баттерворта",
        "bessel" => "Фильтр Бесселя",
        "chebyshev1" => "Фильтр Чебышёва I-го рода",
        "chebyshev2" => "Фильтр Чебышёва II-го рода",
        "elliptic" => "Эллиптический фильтр",
        "biquad" => "Биквадратный фильтр",
        "fir:kaiser" => "КИХ, окно Кайзера",
        "fir:equiripple" => "КИХ, равноволновый (Паркс — Макклеллан)",
        "fir:hamming" => "КИХ, окно Хэмминга",
        "fir:hann" => "КИХ, окно Ханна",
        "fir:blackman" => "КИХ, окно Блэкмана",
        "fir:rectangular" => "КИХ, прямоугольное окно",
        _ => family,
    };

    public static string BandTitle(string band) => band switch
    {
        "lowpass" => "ФНЧ",
        "highpass" => "ФВЧ",
        "bandpass" => "ПФ",
        "bandstop" => "Полосно-заграждающий",
        _ => band,
    };

    public static double Number(string? text) => double.Parse((text ?? string.Empty).Replace(',', '.').Trim(), CultureInfo.InvariantCulture);

    public static double[] Numbers(string? text) =>
        [.. (text ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Number)];

    public static string Join(double[] v) => string.Join("; ", v.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)));

    /// <summary>Поле окна: подпись над полем, поле на всю ширину.</summary>
    public static Control Row(string label, Control input)
    {
        input.Width = double.NaN;
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new StackPanel
        {
            Spacing = 5, Margin = new Thickness(0, 6, 0, 0),
            Children = { new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap }, input },
        };
    }

    /// <summary>Кнопки окна справа; первая — главное действие.</summary>
    public static Control Buttons(params Button[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].Width = double.NaN;
            buttons[i].MinWidth = 104;
            p.Children.Add(i == 0 ? Look.Primary(buttons[i]) : buttons[i]);
        }

        return p;
    }

    /// <summary>Содержимое окна: заголовок, пояснение и поля.</summary>
    public static Control Dialog(string title, string? subtitle, params Control[] rows)
    {
        var p = new StackPanel { Margin = new Thickness(24, 20, 24, 22), Spacing = 6 };
        p.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(subtitle))
        {
            TextBlock hint = Look.Hint(subtitle);
            hint.Margin = new Thickness(0, 0, 0, 6);
            p.Children.Add(hint);
        }

        foreach (Control c in rows)
        {
            p.Children.Add(c);
        }

        return p;
    }
}
