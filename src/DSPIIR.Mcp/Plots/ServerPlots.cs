using System.Globalization;
using System.Numerics;
using System.Text.Json;
using AI.Charts;
using AI.DataStructs.WithComplexElements;
using SkiaSharp;
using Vector = AI.DataStructs.Algebraic.Vector;

namespace DSPIIR.Mcp.Plots;

/// <summary>График для ответа MCP: подпись и PNG.</summary>
public sealed record PlotImage(string Title, byte[] Png);

/// <summary>
/// Графики к ответам инструментов DSPIIR, нарисованные на сервере без экрана: кривые — AI.Charts (ChartView.ToBitmap, SkiaSharp),
/// схема тракта — SkiaSharp. Данные берутся из того же JSON, что получает клиент, — новых расчетов нет. Подписи по-русски,
/// без «ё» и без стрелок (не во всех клиентах есть эти знаки в шрифте).
/// </summary>
public static class ServerPlots
{
    public const int Width = 900, Height = 500;

    private static readonly SKColor Blue = new(0x1f, 0x5f, 0xbf);
    private static readonly SKColor Red = new(0xc0, 0x39, 0x2b);
    private static readonly SKColor Green = new(0x2e, 0x8b, 0x57);
    private static readonly SKColor Orange = new(0xe6, 0x7e, 0x22);

    /// <summary>Инструменты, к ответам которых добавляются графики.</summary>
    public static readonly HashSet<string> Tools =
    [
        "filter_analyze", "filter_quantize", "fir_design", "iir_design", "biquad_design", "signal_simulate", "resampler_design",
        "resampler_simulate", "resampler_synthesize", "firmware_estimate", "firmware_generate", "board_run",
    ];

    public static IReadOnlyList<PlotImage> For(string tool, JsonElement r)
    {
        var list = new List<PlotImage>();
        void Add(string title, Func<byte[]?> draw)
        {
            try
            {
                if (draw() is byte[] png)
                {
                    list.Add(new PlotImage(Clean(title), png));
                }
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException)
            {
                // нет нужных полей в ответе — график пропускается, текст ответа остается прежним
            }
        }

        switch (tool)
        {
            case "filter_analyze":
                Add("АЧХ", () => Lines("АЧХ", "Частота, Гц", "дБ", ("АЧХ", D(r, "frequencies"), Clip(D(r, "magnitudeDb")), Blue)));
                Add("ФЧХ", () => Lines("ФЧХ (развернутая)", "Частота, Гц", "градусы", ("ФЧХ", D(r, "frequencies"), D(r, "phaseUnwrappedDeg"), Red)));
                Add("ГВЗ", () => Lines("Групповая задержка", "Частота, Гц", "отсчеты", ("ГВЗ", D(r, "frequencies"), D(r, "groupDelaySamples"), Green)));
                Add("Нули и полюсы", () => ZeroPole(r.GetProperty("zeros"), r.GetProperty("poles"), null, null));
                break;
            case "filter_quantize":
                Add("АЧХ double и Q16", () => Lines("АЧХ: double и коэффициенты Q16", "Частота, Гц", "дБ",
                    ("double", D(r, "frequencies"), Clip(D(r, "magnitudeDb")), Blue), ("Q16", D(r, "frequencies"), Clip(D(r, "magnitudeDbQuantized")), Red)));
                Add("Нули и полюсы double и Q16", () => ZeroPole(r.GetProperty("zeros"), r.GetProperty("poles"), r.GetProperty("zerosQuantized"), r.GetProperty("polesQuantized")));
                break;
            case "fir_design":
                Add("АЧХ КИХ", () => Lines($"АЧХ КИХ, N = {r.GetProperty("taps").GetInt32()}", "Частота, Гц", "дБ", ("АЧХ", D(r, "frequencies"), Clip(D(r, "magnitudeDb")), Blue)));
                Add("Импульсная характеристика", () =>
                {
                    double[] h = D(r, "h");
                    return Lines("Коэффициенты h (импульсная характеристика)", "отсчет", string.Empty, ("h", Index(h.Length), h, Blue));
                });
                break;
            case "iir_design":
            case "biquad_design":
                Add("Нули и полюсы", () => ZeroPole(r.GetProperty("zeros"), r.GetProperty("poles"), null, null));
                break;
            case "signal_simulate":
                Add("Спектр входа", () => Spectrum(r.GetProperty("inputSpectrum"), "Спектр входа", Blue));
                Add("Спектр выхода double", () => Spectrum(r.GetProperty("outputSpectrum"), "Спектр выхода, double", Green));
                Add("Спектр выхода Q16", () => Spectrum(r.GetProperty("outputSpectrumQ16"), "Спектр выхода, Q16", Red));
                break;
            case "resampler_design":
            case "resampler_simulate":
                JsonElement sys = r.TryGetProperty("system", out JsonElement s) ? s : r;
                Add("Схема тракта", () => Scheme(sys.GetProperty("blocks"), $"Тракт {Hz(sys.GetProperty("sourceRate").GetDouble())} в {Hz(sys.GetProperty("targetRate").GetDouble())}"));
                break;
            case "resampler_synthesize":
                Add("Схема выбранного тракта", () => r.GetProperty("blocks").ValueKind == JsonValueKind.Array
                    ? Scheme(r.GetProperty("blocks"), "Выбран " + Chosen(r.GetProperty("chosen")))
                    : null);
                Add("Варианты: ОСШ и затраты", () => Variants(r));
                break;
            case "firmware_estimate":
            case "firmware_generate":
                Add("Схема для платы", () => Scheme(r.GetProperty("blocks"), "Схема для платы"));
                break;
            case "board_run":
                Add("Такты на плате и модель", () => BoardBars(r.GetProperty("result")));
                break;
        }

        return list;
    }

    private static string Clean(string s) => s.Replace('ё', 'е').Replace('Ё', 'Е').Replace("→", "-");

    private static double[] D(JsonElement r, string name) => [.. r.GetProperty(name).EnumerateArray().Select(v => v.GetDouble())];

    private static double[] Clip(double[] db) => [.. db.Select(v => Math.Max(v, -120))];

    private static double[] Index(int n) => [.. Enumerable.Range(0, n).Select(i => (double)i)];

    private static string Hz(double f) => f >= 1000 ? (f / 1000).ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) + " кГц" : f.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + " Гц";

    private static string Chosen(JsonElement c) =>
        c.GetProperty("structure").GetString() + " " + string.Join(", ", c.GetProperty("parameters").EnumerateObject().Select(p => $"{p.Name} = {p.Value}"));

    private static byte[] Png(ChartView chart)
    {
        chart.AutoScale();
        using SKBitmap bmp = chart.ToBitmap(Width, Height);
        return Encode(bmp);
    }

    private static byte[] Encode(SKBitmap bmp)
    {
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[]? Lines(string title, string x, string y, params (string Name, double[] X, double[] Y, SKColor Color)[] series)
    {
        if (series.All(s => s.X.Length == 0))
        {
            return null;
        }

        var chart = new ChartView { ChartName = Clean(title), LabelX = x, LabelY = y };
        foreach ((string name, double[] xs, double[] ys, SKColor color) in series.Where(s => s.X.Length > 0))
        {
            chart.AddPlot(new Vector(xs), new Vector(ys), name, color, 2);
        }

        return Png(chart);
    }

    private static byte[]? Spectrum(JsonElement s, string title, SKColor color) =>
        Lines(title, "Частота, Гц", "дБ", ("спектр", D(s, "frequencies"), D(s, "levelDb"), color));

    private static ComplexVector Complex(JsonElement pairs) => new([.. pairs.EnumerateArray().Select(p => new Complex(p[0].GetDouble(), p[1].GetDouble()))]);

    private static byte[] ZeroPole(JsonElement zeros, JsonElement poles, JsonElement? zerosQ, JsonElement? polesQ)
    {
        var chart = new ChartView();
        ComplexVector p = Complex(poles);
        chart.ScatterComplexPlaneWithRing1(p.Count > 0 ? p : new ComplexVector([new Complex(0, 0)]),
            zerosQ == null ? "Нули (синие) и полюсы (зеленые)" : "Нули и полюсы: double и Q16", "Re z", "Im z");
        void Marks(ComplexVector z, string name, SKColor c)
        {
            if (z.Count > 0)
            {
                chart.AddScatterMark6(z.RealVector, z.ImaginaryVector, name, c);
            }
        }

        Marks(Complex(zeros), "нули", Blue);
        if (zerosQ is JsonElement zq && polesQ is JsonElement pq)
        {
            Marks(Complex(zq), "нули Q16", Orange);
            Marks(Complex(pq), "полюсы Q16", Red);
        }

        chart.AutoScale();
        using SKBitmap bmp = chart.ToBitmap(Height + 100, Height);
        return Encode(bmp);
    }

    private static byte[]? Variants(JsonElement r)
    {
        JsonElement[] sim = [.. r.GetProperty("simulated").EnumerateArray()];
        if (sim.Length == 0)
        {
            return null;
        }

        bool cycles = sim.Any(s => s.GetProperty("cyclesPerSecond").ValueKind == JsonValueKind.Number);
        double X(JsonElement s) => cycles ? s.GetProperty("cyclesPerSecond").GetDouble() / 1e6 : s.GetProperty("operationsPerSecond").GetProperty("mul_q16").GetDouble() / 1e6;
        double req = r.GetProperty("spec").GetProperty("snrDb").GetDouble();
        var chart = new ChartView { ChartName = "Варианты синтеза: ОСШ и затраты", LabelX = cycles ? "такты, млн в секунду" : "умножения, млн в секунду", LabelY = "ОСШ, дБ" };
        void Marks(IEnumerable<JsonElement> set, string name, SKColor c)
        {
            JsonElement[] a = [.. set];
            if (a.Length > 0)
            {
                chart.AddScatterMark6(new Vector([.. a.Select(X)]), new Vector([.. a.Select(s => s.GetProperty("snrDb").GetDouble())]), name, c);
            }
        }

        string? chosen = r.GetProperty("chosen").ValueKind == JsonValueKind.Object ? Chosen(r.GetProperty("chosen")) : null;
        Marks(sim.Where(s => !s.GetProperty("meetsSnr").GetBoolean()), "ниже требования", Red);
        Marks(sim.Where(s => s.GetProperty("meetsSnr").GetBoolean() && Chosen(s) != chosen), "выполняют ТЗ", Green);
        if (chosen != null)
        {
            Marks([r.GetProperty("chosen")], "выбран", Blue);
        }

        double[] xs = [.. sim.Select(X)];
        chart.AddPlot(new Vector([xs.Min(), xs.Max()]), new Vector([req, req]), $"требование {req:0.#} дБ", Orange, 1);
        return Png(chart);
    }

    private static byte[]? BoardBars(JsonElement b)
    {
        if (!b.GetProperty("ok").GetBoolean() || b.GetProperty("cyclesPerOutput").ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        var chart = new ChartView { ChartName = "Такты на выходной отсчет: плата и модель", LabelX = "1 - плата Q16, 2 - модель Q16, 3 - плата float", LabelY = "такты" };
        chart.AddBar(new Vector([1.0]), new Vector([b.GetProperty("cyclesPerOutput").GetDouble()]), "плата, Q16", Blue);
        if (b.GetProperty("modelCyclesPerOutput").ValueKind == JsonValueKind.Number)
        {
            chart.AddBar(new Vector([2.0]), new Vector([b.GetProperty("modelCyclesPerOutput").GetDouble()]), "модель, Q16", Orange);
        }

        if (b.GetProperty("floatCyclesPerOutput").ValueKind == JsonValueKind.Number)
        {
            chart.AddBar(new Vector([3.0]), new Vector([b.GetProperty("floatCyclesPerOutput").GetDouble()]), "плата, float", Red);
        }

        return Png(chart);
    }

    /// <summary>Схема тракта: x(n) с частотой входа, звенья прямоугольниками с параметрами, частоты между звеньями, y(n).</summary>
    private static byte[]? Scheme(JsonElement blocks, string caption)
    {
        JsonElement[] bs = [.. blocks.EnumerateArray()];
        if (bs.Length == 0)
        {
            return null;
        }

        int w = Width, h = 190;
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using SKTypeface face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        using SKTypeface bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? face;
        using var text = new SKPaint { Color = SKColors.Black, IsAntialias = true, Typeface = face, TextSize = 14 };
        using var muted = new SKPaint { Color = new SKColor(0x55, 0x55, 0x55), IsAntialias = true, Typeface = face, TextSize = 12 };
        using var title = new SKPaint { Color = SKColors.Black, IsAntialias = true, Typeface = bold, TextSize = 14 };
        using var box = new SKPaint { Color = new SKColor(0xEA, 0xF1, 0xFB), IsAntialias = true, Style = SKPaintStyle.Fill };
        using var border = new SKPaint { Color = Blue, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };
        using var line = new SKPaint { Color = new SKColor(0x66, 0x66, 0x66), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f };

        const float io = 70, gap = 60, top = 50, pad = 8;
        float boxW = Math.Max(110, (w - 2 * io - gap * (bs.Length + 1)) / bs.Length), boxH = 120, mid = top + boxH / 2, x = 8;
        canvas.DrawText(Clean(caption), 8, 24, title);
        canvas.DrawText("x(n)", x, mid - 8, text);
        canvas.DrawText(Hz(bs[0].GetProperty("inputRate").GetDouble()), x, mid + 14, muted);
        x += io - 12;
        for (int i = 0; i < bs.Length; i++)
        {
            JsonElement b = bs[i];
            Arrow(canvas, line, x, x + gap, mid);
            if (i > 0)
            {
                canvas.DrawText(Hz(b.GetProperty("inputRate").GetDouble()), x + 4, mid + 16, muted);
            }

            x += gap;
            var rect = new SKRect(x, top, x + boxW, top + boxH);
            canvas.DrawRoundRect(rect, 6, 6, box);
            canvas.DrawRoundRect(rect, 6, 6, border);
            string name = b.TryGetProperty("title", out JsonElement t) ? t.GetString()! : b.GetProperty("type").GetString()!;
            float ty = top + pad + 14;
            foreach (string part in Wrap(Clean(name), title, boxW - 2 * pad))
            {
                canvas.DrawText(part, x + pad, ty, title);
                ty += 17;
            }

            IEnumerable<JsonProperty> prm = b.TryGetProperty("parameters", out JsonElement p)
                ? p.EnumerateObject()
                : b.EnumerateObject().Where(e => e.Name is not ("type" or "title" or "inputRate" or "outputRate" or "inc" or "hist"));
            foreach (JsonProperty e in prm.Where(e => e.Value.ValueKind is JsonValueKind.Number or JsonValueKind.String).Take(5))
            {
                string v = e.Value.ValueKind == JsonValueKind.Number ? e.Value.GetDouble().ToString("0.######", CultureInfo.GetCultureInfo("ru-RU")) : e.Value.GetString()!;
                canvas.DrawText(Clean($"{e.Name} = {v}"), x + pad, ty + 2, muted);
                ty += 15;
            }

            x += boxW;
        }

        Arrow(canvas, line, x, x + gap, mid);
        canvas.DrawText("y(n)", x + gap + 6, mid - 8, text);
        canvas.DrawText(Hz(bs[^1].GetProperty("outputRate").GetDouble()), x + gap + 6, mid + 14, muted);
        return Encode(bmp);
    }

    private static void Arrow(SKCanvas c, SKPaint p, float x0, float x1, float y)
    {
        c.DrawLine(x0, y, x1, y, p);
        c.DrawLine(x1, y, x1 - 8, y - 5, p);
        c.DrawLine(x1, y, x1 - 8, y + 5, p);
    }

    private static IEnumerable<string> Wrap(string s, SKPaint paint, float width)
    {
        string line = string.Empty;
        foreach (string word in s.Split(' '))
        {
            string tryLine = line.Length == 0 ? word : line + " " + word;
            if (paint.MeasureText(tryLine) > width && line.Length > 0)
            {
                yield return line;
                line = word;
            }
            else
            {
                line = tryLine;
            }
        }

        if (line.Length > 0)
        {
            yield return line;
        }
    }
}
