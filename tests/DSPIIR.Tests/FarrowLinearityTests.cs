using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace DSPIIR.Tests;

/// <summary>
/// Линейность фильтра Фэрроу. В double фильтр линеен: гармоник и интермодуляции нет, выполняется суперпозиция, а побочные
/// составляющие — только копии спектра на частотах k·F_S ± f, перенесенные в полосу выхода. Их уровень задает ядро Лагранжа
/// степени p и падает на 6(p + 1) дБ при уменьшении частоты тона вдвое. Нелинейность вносит только арифметика Q16.
/// Частоты 48 → 40,96 кГц выбраны так, чтобы тоны и копии попадали точно в отсчеты спектра (шаг 5 Гц, окно 8192).
/// </summary>
[Collection(McpCollection.Name)]
public sealed class FarrowLinearityTests(McpServer server, ITestOutputHelper output)
{
    private const int Fs = 48000, Ft = 40960;

    /// <summary>Уровни ниже этого в спектре double — утечка окна и погрешность вычислений, а не составляющие сигнала.</summary>
    private const double FloorDbc = -130;

    private static object Farrow(int order, double[] tones, double duration, double? amplitude = null) => new
    {
        scheme = "chain", sourceRate = Fs, targetRate = Ft, band = 18000, tones, duration, amplitude, plots = false,
        stages = new object[] { new { type = "farrow", outputRate = Ft, farrowOrder = order } },
    };

    /// <summary>Уровень спектра на частоте f: точки спектра — группы отсчетов, в группе взят максимум.</summary>
    private static double Level(JsonElement spectrum, double f)
    {
        double[] fr = [.. spectrum.GetProperty("frequencies").EnumerateArray().Select(x => x.GetDouble())];
        int i = Array.FindLastIndex(fr, x => x <= f + 1e-6);
        return spectrum.GetProperty("levelDb")[i].GetDouble();
    }

    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static (double F, double Db)[] Spurs(JsonElement lines) =>
        [.. lines.GetProperty("spurs").EnumerateArray().Select(s => (s[0].GetDouble(), s[1].GetDouble()))];

    /// <summary>
    /// Побочные составляющие по модели линий совпадают с измеренными в спектре выхода (double) до 0,1 дБ, а оценка ОСШ по
    /// функционалу (2.15) — с ОСШ моделирования до 0,2 дБ.
    /// </summary>
    [Theory]
    [InlineData(1, 1000)]
    [InlineData(1, 4000)]
    [InlineData(3, 2000)]
    [InlineData(3, 4000)]
    [InlineData(5, 4000)]
    [InlineData(5, 8000)]
    public async Task Images_MatchLineModel(int order, double tone)
    {
        JsonElement r = await server.Ok("resampler_simulate", Farrow(order, [tone], 0.5));
        JsonElement lines = r.GetProperty("lines");
        JsonElement spectrum = (await server.Ok("signal_simulate", Farrow(order, [tone], 1))).GetProperty("outputSpectrum");
        double carrier = Level(spectrum, tone);

        int compared = 0;
        foreach ((double f, double db) in Spurs(lines).Take(4))
        {
            // Копия k-го порядка: k·F_S ± f с переносом в полосу выхода
            Assert.Contains(Enumerable.Range(1, 12).SelectMany(k => new[] { (k * Fs) - tone, (k * Fs) + tone }), x =>
            {
                double folded = x % Ft;
                return Math.Abs(Math.Min(folded, Ft - folded) - f) < 1e-3;
            });
            if (db > FloorDbc + 5)
            {
                double measured = Level(spectrum, f) - carrier + lines.GetProperty("toneGainDb")[0].GetDouble();   // относительно тона на входе
                output.WriteLine($"p = {order}, тон {tone} Гц: копия {f:0} Гц — модель {db:F2} дБ, спектр {measured:F2} дБ");
                Assert.InRange(measured - db, -0.1, 0.1);
                compared++;
            }
        }

        Assert.True(compared >= 2, $"сверено {compared}");
        Assert.InRange(r.Num("snrVsIdealDb") - lines.Num("predictedSnrDb"), -0.2, 0.2);
    }

    /// <summary>
    /// Линейная интерполяция (p = 1): частотная характеристика — sinc²(f/F_S). Усиление на тоне и уровень ближайшей копии
    /// (F_S − f) сходятся с формулой до 0,01 дБ.
    /// </summary>
    [Theory]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(4000)]
    public async Task Linear_IsSincSquared(double tone)
    {
        JsonElement lines = (await server.Ok("resampler_simulate", Farrow(1, [tone], 0.25))).GetProperty("lines");
        double gain = 40 * Math.Log10(Sinc(tone / Fs));
        double image = 40 * Math.Log10(Math.Abs(Sinc((Fs - tone) / Fs)));
        Assert.Equal(gain, lines.GetProperty("toneGainDb")[0].GetDouble(), 2);
        (double f, double db) = Spurs(lines)[0];
        Assert.Equal(Fs - tone - Ft, f, 3);
        Assert.Equal(image, db, 2);
        Assert.Equal(gain - image, lines.Num("sfdrDb"), 2);
    }

    /// <summary>Уровень копий падает на 6(p + 1) дБ при уменьшении частоты тона вдвое (допуск 1 дБ).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task ImageLevel_Falls6DbPerOctavePerOrder(int order)
    {
        async Task<double> Sfdr(double tone) => (await server.Ok("resampler_simulate", Farrow(order, [tone], 0.25))).GetProperty("lines").Num("sfdrDb");
        double low = await Sfdr(2000), high = await Sfdr(4000);
        output.WriteLine($"p = {order}: 2 кГц — {low:F2} дБ, 4 кГц — {high:F2} дБ, разность {low - high:F2} дБ");
        Assert.InRange(low - high, (6 * (order + 1)) - 0.2, (6 * (order + 1)) + 1.0);
    }

    /// <summary>Чем выше степень, тем меньше копии и выше ОСШ; выход Q16 ограничен шумом квантования и не лучше double.</summary>
    [Fact]
    public async Task Order_RaisesSnr_Q16IsBounded()
    {
        var snr = new List<(double D, double Q, double Sfdr)>();
        foreach (int p in new[] { 1, 3, 5 })
        {
            JsonElement r = await server.Ok("resampler_simulate", Farrow(p, [2000], 0.5));
            snr.Add((r.Num("snrVsIdealDb"), r.Num("snrVsIdealQ16Db"), r.GetProperty("lines").Num("sfdrDb")));
            output.WriteLine($"p = {p}: ОСШ double {snr[^1].D:F1} дБ, Q16 {snr[^1].Q:F1} дБ, SFDR {snr[^1].Sfdr:F1} дБ");
            Assert.True(snr[^1].Q <= snr[^1].D + 0.5);
        }

        Assert.True(snr[0].D + 30 < snr[1].D && snr[1].D + 30 < snr[2].D);
        Assert.True(snr[0].Sfdr < snr[1].Sfdr && snr[1].Sfdr < snr[2].Sfdr);
        Assert.InRange(snr[2].Q, 55, 90);   // p = 5 в Q16: предел задает квантование, а не интерполяция
    }

    /// <summary>
    /// Гармоники 2f, 3f и продукты интермодуляции двух тонов (f₂ − f₁, f₁ + f₂, 2f₁ − f₂, 2f₂ − f₁): в double их нет
    /// (ниже −130 дБ относительно тона), в Q16 они появляются из-за округления, но остаются ниже −80 дБ.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Harmonics_And_Intermodulation_OnlyFromQ16(int order)
    {
        double worstDouble = double.NegativeInfinity, worstQ16 = double.NegativeInfinity;
        async Task Check(double[] tones, double[] products)
        {
            JsonElement s = await server.Ok("signal_simulate", Farrow(order, tones, 1));
            JsonElement d = s.GetProperty("outputSpectrum"), q = s.GetProperty("outputSpectrumQ16");
            double carrier = Level(d, tones[0]);
            foreach (double f in products)
            {
                worstDouble = Math.Max(worstDouble, Level(d, f) - carrier);
                worstQ16 = Math.Max(worstQ16, Level(q, f) - carrier);
            }
        }

        await Check([1000], [2000, 3000]);
        await Check([2000], [4000, 6000]);
        await Check([3000, 3500], [500, 6500, 2500, 4000]);
        output.WriteLine($"p = {order}: наибольший продукт в double {worstDouble:F1} дБ, в Q16 {worstQ16:F1} дБ");
        Assert.True(worstDouble < FloorDbc, $"double: {worstDouble}");
        Assert.InRange(worstQ16, FloorDbc, -80);
    }

    /// <summary>
    /// Суперпозиция: отклик на сумму двух тонов равен сумме откликов. В double — до погрешности вычислений, в Q16 — до нескольких
    /// младших разрядов (2⁻¹⁶).
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task Superposition(int order)
    {
        async Task<(double[] D, double[] Q)> Head(double[] tones)
        {
            JsonElement s = await server.Ok("signal_simulate", Farrow(order, tones, 0.1));
            return ([.. s.GetProperty("outputHead").EnumerateArray().Select(x => x.GetDouble())],
                [.. s.GetProperty("outputHeadQ16").EnumerateArray().Select(x => x.GetDouble())]);
        }

        var a = await Head([3000]);
        var b = await Head([3500]);
        var ab = await Head([3000, 3500]);
        double errD = Enumerable.Range(0, 64).Max(i => Math.Abs(ab.D[i] - a.D[i] - b.D[i]));
        double errQ = Enumerable.Range(0, 64).Max(i => Math.Abs(ab.Q[i] - a.Q[i] - b.Q[i]));
        output.WriteLine($"p = {order}: отклонение от суперпозиции в double {errD:E1}, в Q16 {errQ * 65536:F0} мл. разрядов");
        Assert.True(errD < 1e-12);
        Assert.InRange(errQ, 0, 32 / 65536.0);
    }

    /// <summary>
    /// Однородность: в double ОСШ не зависит от амплитуды, а отклик пропорционален входу. В Q16 шум квантования от уровня
    /// сигнала не зависит (D_N меняется меньше чем вдвое), поэтому ОСШ квантования растет на 6 дБ при удвоении амплитуды.
    /// </summary>
    [Fact]
    public async Task Homogeneity()
    {
        double[] amplitudes = [0.05, 0.1, 0.2, 0.4];
        var rows = new List<(double Ideal, double Qsnr, double Dn)>();
        foreach (double a in amplitudes)
        {
            JsonElement r = await server.Ok("resampler_simulate", Farrow(3, [1000], 0.5, a));
            rows.Add((r.Num("snrVsIdealDb"), r.Num("quantizationSnrDb"), r.Num("quantizationNoiseVariance")));
            output.WriteLine($"A = {a}: ОСШ {rows[^1].Ideal:F2} дБ, ОСШ квантования {rows[^1].Qsnr:F2} дБ, D_N {rows[^1].Dn:E2}");
        }

        Assert.True(rows.Max(x => x.Ideal) - rows.Min(x => x.Ideal) < 0.05);
        Assert.True(rows.Max(x => x.Dn) / rows.Min(x => x.Dn) < 2);
        for (int i = 1; i < rows.Count; i++)
        {
            Assert.InRange(rows[i].Qsnr - rows[i - 1].Qsnr, 4.5, 7.5);
        }

        JsonElement h1 = (await server.Ok("signal_simulate", Farrow(3, [1000], 0.1, 0.2))).GetProperty("outputHead");
        JsonElement h2 = (await server.Ok("signal_simulate", Farrow(3, [1000], 0.1, 0.4))).GetProperty("outputHead");
        Assert.True(Enumerable.Range(0, 64).Max(i => Math.Abs(h2[i].GetDouble() - (2 * h1[i].GetDouble()))) < 1e-12);
    }
}
