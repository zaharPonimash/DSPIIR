using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AI.Charts.Avalonia;

namespace DSPIIR.Desktop;

/// <summary>Текстовое форматирование ответов сервера и общие элементы формы.</summary>
public sealed partial class MainWindow
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static string FormatSimulation(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("system").GetString()}; сигнал {r.GetProperty("signal").GetString()}");
        sb.AppendLine($"{F(r.GetProperty("inputRate").GetDouble(), "0.##")} Гц в {F(r.GetProperty("outputRate").GetDouble(), "0.##")} Гц, {G(r, "inputSamples")} в {G(r, "outputSamples")} отсчетов");
        sb.AppendLine($"ОСШ квантования Q16: {Db(r, "quantizationSnrDb")}; D_N = {r.GetProperty("quantizationNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine("Пики спектра выхода (Q16), Гц и дБ: " + string.Join("; ", r.GetProperty("outputSpectrumQ16").GetProperty("peaks").EnumerateArray()
            .Select(p => $"{F(p[0].GetDouble(), "0")} ({F(p[1].GetDouble(), "0.0")})")));
        sb.AppendLine($"Время расчета на сервере: {F(r.GetProperty("elapsedMilliseconds").GetDouble(), "0")} мс");
        return sb.ToString();
    }

    private static string FormatAnalysis(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("origin").GetString()}, звеньев {G(r, "sectionCount")}, Fs = {G(r, "sampleRate")} Гц");
        sb.AppendLine($"Устойчив: {(r.GetProperty("stable").GetBoolean() ? "да" : "нет")}, наибольший радиус полюса {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}");
        sb.AppendLine($"Наибольшее усиление {F(r.GetProperty("maxMagnitudeDb").GetDouble(), "0.000")} дБ, на нулевой частоте {F(r.GetProperty("dcGainDb").GetDouble(), "0.000")} дБ");
        if (r.GetProperty("check").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("check");
            sb.AppendLine($"ТЗ: неравномерность {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ, затухание {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ, выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Нулей {r.GetProperty("zeros").GetArrayLength()}, полюсов {r.GetProperty("poles").GetArrayLength()}; точек АЧХ {r.GetProperty("frequencies").GetArrayLength()}");
        return sb.ToString();
    }

    private static string FormatQuantization(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Арифметика {r.GetProperty("arithmetic").GetString()}, правила {r.GetProperty("rules").GetString()}, дробных разрядов {G(r, "fractionBits")}");
        sb.AppendLine($"Наибольшая ошибка коэффициента: {r.GetProperty("maxCoefficientError").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine($"Радиус полюса: double {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}, Q16 {F(r.GetProperty("maxPoleRadiusQuantized").GetDouble(), "0.000000")}; устойчив после квантования: {(r.GetProperty("stableQuantized").GetBoolean() ? "да" : "нет")}");
        sb.AppendLine($"Наибольшее отклонение АЧХ: {F(r.GetProperty("maxResponseDeviationDb").GetDouble(), "0.0000")} дБ");
        if (r.GetProperty("checkQuantized").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("checkQuantized");
            sb.AppendLine($"ТЗ после квантования: неравномерность {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ, затухание {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ, выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Выход на сигнале «{r.GetProperty("signal").GetString()}»: ОСШ квантования {Db(r, "outputSnrDb")}, D_N {r.GetProperty("outputNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
        sb.AppendLine("Коэффициенты Q16 (целые):");
        foreach (JsonElement row in r.GetProperty("quantizedSos").EnumerateArray())
        {
            sb.AppendLine("  " + string.Join("  ", row.EnumerateArray().Select(v => v.GetInt64().ToString(CultureInfo.InvariantCulture).PadLeft(8))));
        }

        sb.AppendLine("Не проверено: " + string.Join("; ", r.GetProperty("notImplemented").EnumerateArray().Select(v => v.GetString())));
        return sb.ToString();
    }

    private static string FormatFirmware(JsonElement r)
    {
        var sb = new StringBuilder();
        if (r.TryGetProperty("design", out JsonElement d))
        {
            sb.AppendLine("Схема: " + d.GetString());
        }

        if (r.TryGetProperty("blocks", out JsonElement blocks))
        {
            sb.AppendLine("Звенья: " + string.Join("; ", blocks.EnumerateArray().Select(b => string.Join(", ", b.EnumerateObject().Select(p => $"{p.Name} = {V(p.Value)}")))));
        }

        if (r.TryGetProperty("estimate", out JsonElement e))
        {
            sb.AppendLine($"Плата {e.GetProperty("board").GetString()}, {F(e.GetProperty("clockHz").GetDouble() / 1e6, "0")} МГц; вход {F(e.GetProperty("inputRate").GetDouble(), "0")} Гц, выход {F(e.GetProperty("outputRate").GetDouble(), "0.##")} Гц");
            JsonElement ops = e.GetProperty("operationsPerSecond");
            sb.AppendLine("Операций за 1 с: " + string.Join(", ", ops.EnumerateObject().Select(p => $"{p.Name} {F(p.Value.GetDouble() / 1e6, "0.###")} млн")));
            if (e.GetProperty("cyclesPerSecond").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Тактов: {F(e.GetProperty("cyclesPerSecond").GetDouble() / 1e6, "0.0")} млн за 1 с, {F(e.GetProperty("cyclesPerOutput").GetDouble(), "0")} на выходной отсчет; загрузка ядра {F(e.GetProperty("load").GetDouble() * 100, "0.0")} %");
                sb.AppendLine($"Предельная частота выходных отсчетов в реальном времени: {F(e.GetProperty("maxRealTimeOutputRate").GetDouble(), "0")} Гц");
            }
            else
            {
                sb.AppendLine("Такты не оцениваются: веса модели для этой платы не откалиброваны (" + e.GetProperty("weightsNote").GetString() + ")");
            }

            sb.AppendLine($"Память: ОЗУ {G(e, "ramBytes")} байт, флеш {G(e, "flashBytes")} байт");
        }

        if (r.TryGetProperty("files", out JsonElement files))
        {
            sb.AppendLine($"Папка: {r.GetProperty("outputDir").GetString()}");
            sb.AppendLine("Файлы: " + string.Join(", ", files.EnumerateArray().Select(f => f.GetString())));
        }

        if (r.TryGetProperty("toolchain", out JsonElement tc))
        {
            sb.AppendLine($"Сборка ({tc.GetString()}): {(r.GetProperty("ok").GetBoolean() ? "успешно" : "не выполнена")}, {F(r.GetProperty("seconds").GetDouble(), "0.0")} с");
            if (r.GetProperty("programBytes").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Программа {G(r, "programBytes")} байт флеш-памяти, статические данные {G(r, "dataBytes")} байт ОЗУ");
            }

            if (r.GetProperty("hint").ValueKind == JsonValueKind.String)
            {
                sb.AppendLine("Что нужно: " + r.GetProperty("hint").GetString());
            }

            sb.AppendLine(r.GetProperty("log").GetString());
        }

        if (r.TryGetProperty("result", out JsonElement br) && br.TryGetProperty("flash", out _))
        {
            sb.AppendLine("Запись: " + br.GetProperty("flash").GetString());
            if (!br.GetProperty("ok").GetBoolean())
            {
                sb.AppendLine("Не выполнено: " + br.GetProperty("error").GetString());
                return sb.ToString();
            }

            double c = br.GetProperty("cyclesPerOutput").GetDouble();
            sb.AppendLine($"Порт {br.GetProperty("port").GetString()}; на плате {F(c, "0")} тактов на выходной отсчет (Q16)" +
                (br.GetProperty("floatCyclesPerOutput").ValueKind == JsonValueKind.Number ? $", с плавающей запятой {F(br.GetProperty("floatCyclesPerOutput").GetDouble(), "0")}" : string.Empty));
            if (br.GetProperty("modelCyclesPerOutput").ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Модель {F(br.GetProperty("modelCyclesPerOutput").GetDouble(), "0")} тактов, отличие от платы {F(br.GetProperty("modelDifference").GetDouble() * 100, "+0.0;-0.0")} %");
            }

            sb.AppendLine(br.GetProperty("bitExact").GetBoolean()
                ? $"Выход платы побитно совпадает с моделью DSPIIR: да ({G(br, "boardOutputs")} отсчетов, контрольная сумма {br.GetProperty("boardChecksum").GetString()})"
                : $"Выход платы с моделью не совпал: плата {br.GetProperty("boardChecksum").GetString()}, модель {br.GetProperty("modelChecksum").GetString()}");
            return sb.ToString();
        }

        if (r.TryGetProperty("result", out JsonElement v))
        {
            sb.AppendLine($"Входных отсчетов {G(r, "inputSamples")}; C выдал {G(v, "cSamples")}, модель {G(v, "modelSamples")}, сравнено {G(v, "compared")}");
            sb.AppendLine(v.GetProperty("bitExact").GetBoolean()
                ? "Побитное совпадение кода C с моделью DSPIIR: да"
                : $"Расхождение: первая выборка {V(v.GetProperty("firstMismatchIndex"))}, C {V(v.GetProperty("cValue"))}, модель {V(v.GetProperty("modelValue"))}, всего {G(v, "mismatches")}");
            sb.AppendLine("Компилятор: " + v.GetProperty("compiler").GetString());
        }

        return sb.ToString();
    }

    private static string FormatResampler(JsonElement r)
    {
        var sb = new StringBuilder();
        JsonElement sys = r.TryGetProperty("system", out JsonElement s) ? s : r;
        sb.AppendLine($"Схема {sys.GetProperty("scheme").GetString()}: {G(sys, "sourceRate")} Гц в {G(sys, "targetRate")} Гц, полоса {G(sys, "band")} Гц");
        sb.AppendLine();
        sb.AppendLine("Звенья:");
        foreach (JsonElement b in sys.GetProperty("blocks").EnumerateArray())
        {
            string prm = string.Join(", ", b.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {V(p.Value)}"));
            sb.AppendLine($"  {b.GetProperty("title").GetString()}: {prm}; {F(b.GetProperty("inputRate").GetDouble(), "0.##")} в {F(b.GetProperty("outputRate").GetDouble(), "0.##")} Гц");
        }

        JsonElement ops = sys.GetProperty("operationsPerSecond");
        JsonElement opq = sys.GetProperty("operationsPerSecondQ16");
        sb.AppendLine();
        sb.AppendLine($"За 1 с (double): умножений {F(ops.GetProperty("multiplications").GetDouble() / 1e6, "0.000")} млн, всего операций {F(ops.GetProperty("total").GetDouble() / 1e6, "0.000")} млн");
        sb.AppendLine($"За 1 с (Q16):    умножений {F(opq.GetProperty("multiplications").GetDouble() / 1e6, "0.000")} млн, сложений {F(opq.GetProperty("additions").GetDouble() / 1e6, "0.000")} млн");
        sb.AppendLine($"Задержка: {F(sys.GetProperty("delayOutputSamples").GetDouble(), "0.###")} выходных отсчетов");
        if (r.TryGetProperty("signal", out JsonElement sig))
        {
            sb.AppendLine();
            sb.AppendLine($"Сигнал {sig.GetString()}: {string.Join("; ", r.GetProperty("tones").EnumerateArray().Select(t => F(t.GetDouble() / 1000, "0.###")))} кГц, {G(r, "inputSamples")} в {G(r, "outputSamples")} отсчетов");
            sb.AppendLine($"ОСШ относительно стандартной схемы: {Db(r, "snrVsStandardDb")}");
            sb.AppendLine($"ОСШ относительно идеального сигнала: {Db(r, "snrVsIdealDb")}");
            if (r.TryGetProperty("snrVsIdealQ16Db", out JsonElement sq) && sq.ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"ОСШ выхода Q16 относительно идеального сигнала: {Db(r, "snrVsIdealQ16Db")}");
            }

            if (r.TryGetProperty("measuredDelayOutputSamples", out JsonElement md) && md.ValueKind == JsonValueKind.Number)
            {
                sb.AppendLine($"Задержка тракта (измеренная): {F(md.GetDouble(), "0.###")} отсчета выхода");
            }

            if (r.TryGetProperty("lines", out JsonElement ln) && ln.ValueKind == JsonValueKind.Object)
            {
                sb.AppendLine($"Неравномерность усиления по тонам: {F(ln.GetProperty("passbandRippleDb").GetDouble(), "0.###")} дБ");
                if (ln.GetProperty("sfdrDb").ValueKind == JsonValueKind.Number)
                {
                    JsonElement worst = ln.GetProperty("spurs")[0];
                    sb.AppendLine($"Наибольшая побочная составляющая: {F(worst[1].GetDouble(), "0.0")} дБ на {F(worst[0].GetDouble() / 1000, "0.###")} кГц; " +
                        $"диапазон без побочных составляющих {F(ln.GetProperty("sfdrDb").GetDouble(), "0.0")} дБ");
                }
                else
                {
                    sb.AppendLine("Побочных составляющих по модели линий нет");
                }
            }
            sb.AppendLine($"D_N (шум квантования Q16, правила {r.GetProperty("q16Rules").GetString()}): {r.GetProperty("quantizationNoiseVariance").GetDouble().ToString("0.000E+0", Ru)}");
            sb.AppendLine($"ОСШ квантования Q16: {Db(r, "quantizationSnrDb")}");
            sb.AppendLine($"Время расчета на сервере: {F(r.GetProperty("elapsedMilliseconds").GetDouble(), "0")} мс");
        }

        return sb.ToString();
    }

    private static string FormatSynthesis(JsonElement r)
    {
        var sb = new StringBuilder();
        foreach (JsonElement p in r.GetProperty("protocol").EnumerateArray())
        {
            sb.AppendLine(p.GetProperty("text").GetString());
        }

        sb.AppendLine($"Время синтеза на сервере: {F(r.GetProperty("elapsedMilliseconds").GetDouble() / 1000, "0.0")} с");
        JsonElement[] cand = [.. r.GetProperty("candidates").EnumerateArray()];
        if (cand.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Лучшие варианты, выполняющие ТЗ (по затратам на плате):");
            foreach (JsonElement c in cand.Take(8))
            {
                string load = c.GetProperty("load").ValueKind == JsonValueKind.Number ? F(c.GetProperty("load").GetDouble() * 100, "0") + " %" : "—";
                sb.AppendLine($"  {c.GetProperty("structure").GetString(),-9} {string.Join(", ", c.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name}={p.Value}")),-18} " +
                              $"ОСШ {F(c.GetProperty("snrDb").GetDouble(), "0.0"),5} дБ, загрузка {load}, ОЗУ {G(c, "ramBytes")} Б, флеш {G(c, "flashBytes")} Б");
            }
        }

        if (r.GetProperty("bestOverloaded").ValueKind == JsonValueKind.Object)
        {
            JsonElement b = r.GetProperty("bestOverloaded");
            sb.AppendLine($"Лучший из не успевающих: {b.GetProperty("structure").GetString()}, загрузка {F(b.GetProperty("load").GetDouble() * 100, "0")} %");
        }

        sb.AppendLine();
        if (r.GetProperty("notImplemented").GetArrayLength() > 0)
        {
            sb.AppendLine("Не выполняется: " + string.Join("; ", r.GetProperty("notImplemented").EnumerateArray().Select(v => v.GetString())));
        }
        return sb.ToString();
    }

    private static string FormatFir(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"КИХ, метод {r.GetProperty("method").GetString()}, {r.GetProperty("bandType").GetString()}: N = {G(r, "taps")} коэффициентов (порядок {r.GetProperty("taps").GetInt32() - 1}), Fs = {G(r, "sampleRate")} Гц");
        if (r.GetProperty("beta").ValueKind == JsonValueKind.Number)
        {
            sb.AppendLine($"Окно Кайзера: β = {F(r.GetProperty("beta").GetDouble(), "0.####")}");
        }

        sb.AppendLine($"Частоты среза: {string.Join("; ", r.GetProperty("cutoff").EnumerateArray().Select(c => F(c.GetDouble(), "0.##")))} Гц; задержка {F(r.GetProperty("delaySamples").GetDouble(), "0.#")} отсчетов");
        JsonElement c = r.GetProperty("check");
        sb.AppendLine($"Неравномерность в полосе: {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.0000")} дБ; затухание: {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ");
        sb.AppendLine($"ТЗ выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        if (r.GetProperty("note").ValueKind == JsonValueKind.String)
        {
            sb.AppendLine("Примечание: " + r.GetProperty("note").GetString());
        }

        JsonElement ops = r.GetProperty("operationsPerSample");
        sb.AppendLine($"На отсчет: умножений {G(ops, "multiplications")}, сложений {G(ops, "additions")}");
        sb.AppendLine();
        sb.AppendLine("Коэффициенты h:");
        double[] h = [.. r.GetProperty("h").EnumerateArray().Select(v => v.GetDouble())];
        for (int i = 0; i < h.Length; i += 4)
        {
            sb.AppendLine("  " + string.Join("  ", h.Skip(i).Take(4).Select(v => v.ToString("+0.000000000;-0.000000000", Ru))));
        }

        return sb.ToString();
    }

    private static string FormatFirOrders(JsonElement r)
    {
        var sb = new StringBuilder("Метод         По формуле  ТЗ выполнено при  Затухание, дБ" + Environment.NewLine);
        foreach (JsonElement row in r.EnumerateArray())
        {
            string taps = row.GetProperty("taps").ValueKind == JsonValueKind.Number ? G(row, "taps") : "—";
            sb.AppendLine($"{row.GetProperty("method").GetString()!.PadRight(14)}{G(row, "estimatedTaps"),10}  {taps,16}  {F(row.GetProperty("attenuationDb").GetDouble(), "0.0"),13}");
            if (row.GetProperty("note").ValueKind == JsonValueKind.String)
            {
                sb.AppendLine("    " + row.GetProperty("note").GetString());
            }
        }

        return sb.ToString();
    }

    private static string FormatOrders(JsonElement r)
    {
        var sb = new StringBuilder("Тип           Порядок  Звеньев  Частоты среза, Гц" + Environment.NewLine);
        foreach (JsonElement row in r.EnumerateArray())
        {
            string name = row.GetProperty("family").GetString()!.PadRight(14);
            if (row.GetProperty("order").ValueKind == JsonValueKind.Null)
            {
                sb.AppendLine($"{name}не подбирается: {row.GetProperty("error").GetString()}");
                continue;
            }

            string cut = string.Join("; ", row.GetProperty("cutoff").EnumerateArray().Select(c => F(c.GetDouble(), "0.###")));
            sb.AppendLine($"{name}{G(row, "filterOrder"),7}  {G(row, "sections"),7}  {cut}");
        }

        return sb.ToString();
    }

    private static string FormatIir(JsonElement r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.GetProperty("family").GetString()}, {r.GetProperty("bandType").GetString()}: порядок {G(r, "filterOrder")}, звеньев {G(r, "sectionCount")}, Fs = {G(r, "sampleRate")} Гц");
        sb.AppendLine($"Частоты среза: {string.Join("; ", r.GetProperty("cutoff").EnumerateArray().Select(c => F(c.GetDouble(), "0.####")))} Гц");
        if (r.GetProperty("check").ValueKind == JsonValueKind.Object)
        {
            JsonElement c = r.GetProperty("check");
            sb.AppendLine($"Неравномерность в полосе: {F(c.GetProperty("passbandRippleDb").GetDouble(), "0.000")} дБ; затухание: {F(c.GetProperty("stopbandAttenuationDb").GetDouble(), "0.00")} дБ");
            sb.AppendLine($"ТЗ выполнено: {(c.GetProperty("satisfied").GetBoolean() ? "да" : "нет")}");
        }

        sb.AppendLine($"Устойчив: {(r.GetProperty("stable").GetBoolean() ? "да" : "нет")}, наибольший радиус полюса {F(r.GetProperty("maxPoleRadius").GetDouble(), "0.000000")}");
        JsonElement ops = r.GetProperty("operationsPerSample");
        sb.AppendLine($"На отсчет: умножений {G(ops, "multiplications")}, сложений {G(ops, "additions")}");
        sb.AppendLine();
        sb.AppendLine("Звенья SOS [b0, b1, b2, a0, a1, a2]:");
        foreach (JsonElement row in r.GetProperty("sos").EnumerateArray())
        {
            sb.AppendLine("  " + string.Join("  ", row.EnumerateArray().Select(v => v.GetDouble().ToString("+0.000000000;-0.000000000", Ru))));
        }

        return sb.ToString();
    }

    private static string Db(JsonElement r, string name) =>
        r.GetProperty(name).ValueKind == JsonValueKind.Null ? "точное совпадение (эталон)" : F(r.GetProperty(name).GetDouble(), "0.000") + " дБ";

    private static string F(double v, string fmt) => v.ToString(fmt, Ru);

    private static string G(JsonElement e, string name) => V(e.GetProperty(name));

    private static string V(JsonElement v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0.######", Ru) : v.ToString();

    /// <summary>Выбранное значение: идентификатор для сервера (Tag пункта) или сам текст.</summary>
    private static string Text(ComboBox c) => c.SelectedItem is ComboBoxItem i ? (string)i.Tag! : (string)c.SelectedItem!;

    /// <summary>Список с понятными названиями; серверу уходит идентификатор.</summary>
    private static ComboBox Choice(params (string Id, string Title)[] items) => new()
    {
        ItemsSource = items.Select(i => new ComboBoxItem { Content = i.Title, Tag = i.Id }).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static double Num(TextBox t) => double.Parse(t.Text!.Replace(',', '.').Trim(), CultureInfo.InvariantCulture);

    private static int Int(TextBox t) => (int)Num(t);

    private static double[] Nums(TextBox t) => [.. t.Text!.Split(';', ' ').Where(s => s.Length > 0).Select(s => double.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture))];

    private static TextBox Field(string value) => new() { Text = value };

    private static ComboBox Combo(params string[] items) => new() { ItemsSource = items, SelectedIndex = 0, Width = 180 };

    private static TextBox Output(double height = double.NaN) => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Look.Mono, FontSize = 12.5,
        Height = height, MinHeight = 120, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
    };

    private static StackPanel Form(params (string Label, Control Input)[] rows)
    {
        var panel = new StackPanel { Margin = new Thickness(8), Spacing = 6, Width = 410 };
        foreach ((string label, Control input) in rows)
        {
            var line = new DockPanel();
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 215 };
            line.Children.Add(l);
            line.Children.Add(input);
            panel.Children.Add(line);
        }

        return panel;
    }

    /// <summary>Форма с пояснением под каждым полем.</summary>
    private static StackPanel Form(params (string Label, Control Input, string Hint)[] rows)
    {
        var panel = new StackPanel { Spacing = 2, Width = 420 };
        foreach ((string label, Control input, string hint) in rows)
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), Margin = new Thickness(0, 8, 0, 0) };
            Grid.SetColumn(input, 1);
            line.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
            line.Children.Add(input);
            panel.Children.Add(line);
            panel.Children.Add(Look.Hint(hint));
            ToolTip.SetTip(input, hint);
        }

        return panel;
    }

    private static Button Button(string text, Func<Task> action, string hint)
    {
        Button b = Button(text, action);
        ToolTip.SetTip(b, hint);
        return b;
    }

    private static Button Button(string text, Func<Task> action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try
            {
                await action();
            }
            catch (FormatException)
            {
                b.Content = text + " (проверьте числа)";
            }
            finally
            {
                b.IsEnabled = true;
            }
        };
        return b;
    }
}
