using AI.DataStructs.Algebraic;
using AI.DSP.Multirate;
using DSPIIR.Core.Boards;
using DSPIIR.Core.Designs;
using DSPIIR.Core.Signals;

namespace DSPIIR.Core.Synthesis;

/// <summary>ТЗ на тракт ПЧД.</summary>
/// <param name="SourceRate">F_S, Гц.</param>
/// <param name="TargetRate">F_T, Гц.</param>
/// <param name="Band">Полоса сигнала B, Гц.</param>
/// <param name="SnrDb">Требуемое ОСШ, дБ.</param>
/// <param name="Board">Профиль платы (веса тактов, ОЗУ и флеш).</param>
/// <param name="Language">Язык кода (для MicroPython загрузка по тактам не оценивается).</param>
/// <param name="MaxLoad">Допустимая загрузка вычислителя (доля), по умолчанию 0,8.</param>
/// <param name="Prescreen">Предварительный отсев по функционалу (2.15) в спектральной форме (п. 4.9); false — моделируются все допустимые варианты.</param>
public sealed record SynthesisSpec(int SourceRate, int TargetRate, int Band, double SnrDb, string Board = "rp2040", string Language = "c_generic",
    double MaxLoad = 0.8, int MaxTries = 5, bool Prescreen = true);

/// <summary>Вариант сетки: структура методологии и параметры (ключи как в Python-версии: A, p, M, L2, K, O).</summary>
public sealed record SynthesisVariant(string Structure, IReadOnlyDictionary<string, int> Parameters)
{
    public string Text => Structure + " " + string.Join(", ", Parameters.Select(p => $"{p.Key} = {p.Value}"));
}

/// <summary>Отсеянный вариант и причина.</summary>
public sealed record SynthesisRejection(string Structure, IReadOnlyDictionary<string, int> Parameters, string Stage, string Reason);

/// <summary>Смоделированный вариант: ОСШ модели Q16 относительно стандартной схемы, затраты на плате.</summary>
/// <param name="PredictedSnrDb">Оценка ОСШ по функционалу (2.15) в спектральной форме, без моделирования.</param>
public sealed record SynthesisCandidate(string Structure, IReadOnlyDictionary<string, int> Parameters, double SnrDb, double? CyclesPerSecond,
    double? Load, long RamBytes, long FlashBytes, IReadOnlyDictionary<string, double> OperationsPerSecond, bool MeetsSnr, double? PredictedSnrDb = null);

/// <summary>Проверка лучшего варианта на независимом сигнале (и с внеполосной составляющей при понижении частоты).</summary>
/// <param name="PredictedIndependentDb">Оценка результата проверки по функционалу (2.15) до моделирования.</param>
/// <param name="PredictedOutOfBandDb">То же для сигнала с внеполосной составляющей.</param>
public sealed record SynthesisCheck(string Structure, IReadOnlyDictionary<string, int> Parameters, double SnrModelDb, double SnrIndependentDb,
    double? SnrOutOfBandDb, bool Passed, double? PredictedIndependentDb = null, double? PredictedOutOfBandDb = null);

/// <summary>Шаг синтеза для протокола и статуса в клиенте.</summary>
public sealed record SynthesisStep(string Step, string Text);

/// <summary>Итог синтеза (методология п. 2.5).</summary>
/// <param name="Result">ok, либо причина отказа (как в Python-версии).</param>
/// <param name="Chosen">Выбранный вариант (null при отказе).</param>
/// <param name="Blocks">Звенья выбранной схемы (название, параметры, частоты входа и выхода).</param>
public sealed record SynthesisResult(SynthesisSpec Spec, string Result, int GridSize, IReadOnlyList<SynthesisRejection> Rejected,
    IReadOnlyList<SynthesisCandidate> Simulated, IReadOnlyList<SynthesisCandidate> Candidates, int Overloaded,
    IReadOnlyList<SynthesisCheck> Tried, SynthesisCandidate? Chosen, IReadOnlyList<Dictionary<string, object>>? Blocks,
    SynthesisCandidate? BestOverloaded, IReadOnlyList<SynthesisStep> Protocol, string[] NotImplemented, double ElapsedMilliseconds,
    SynthesisSpectra? Spectra = null, int Prescreened = 0, int SkippedBeforeVerification = 0);

/// <summary>Спектры выбранного тракта на сигнале выбора (тоны в полосе B): вход и выход модели Q16, первые отсчеты выхода.</summary>
public sealed record SynthesisSpectra(double[] Tones, Simulation.Spectrum Input, Simulation.Spectrum OutputQ16, double[] OutputHeadQ16);

/// <summary>
/// Синтез тракта ПЧД по ТЗ (методология диссертации, п. 2.5; перенос design.synthesize и srcsynth.run Python-версии):
/// 1) сетка структур и параметров; 2) аналитический отсев: правило 1 (число каскадов ИГФ, (2.26)–(2.27)) и правило 2
/// (допустимая частота для Фэрроу, (2.28)–(2.29)); 2а) предварительный отсев по функционалу (2.15) в спектральной форме
/// (п. 4.9, AIF SpectralLineModel): вариант не моделируется, если оценка ОСШ ниже требования более чем на 3 дБ;
/// 3) моделирование в Q16 и ОСШ относительно идеального сигнала с поиском дробной задержки на тестовом сигнале в полосе; 4) отсев по памяти (не более половины ОЗУ и флеш); 5) ранжирование по тактам на плате (без весов —
/// по умножениям) и отсев по загрузке; 6) проверка лучших на независимом сигнале и (при понижении частоты) с внеполосной
/// составляющей. Расчеты — AIF (CicDesign, LagrangeKernel, ResamplingMetrics, ResamplerDesign) и модель схемы DSPIIR
/// (побитно совпадает с кодом C).
/// </summary>
public static class Synthesizer
{
    private const double MaxSnrDb = 150;
    private const double Amplitude = 0.18;

    /// <summary>Запас отсева по функционалу, дБ (PRESCREEN_MARGIN Python-версии).</summary>
    public const double PrescreenMargin = 3;

    /// <summary>
    /// Оценка ОСШ схемы по функционалу (2.15) в спектральной форме (AIF SpectralLineModel): линии сигнала проводятся через
    /// цепочку с квантованными коэффициентами, моделирование не выполняется.
    /// </summary>
    /// <param name="extra">Внеполосная составляющая: частота, амплитуда, фаза.</param>
    public static double Predict(FirmwareDesign d, ToneSignal useful, int fs, (double Frequency, double Amplitude, double Phase)? extra = null) =>
        SpectralLineModel.PredictSnr(DesignModel.Chain(d), fs, useful.Tones, useful.Amplitude, useful.Phases,
            extra?.Frequency, extra?.Amplitude ?? 0, extra?.Phase ?? 0);

    /// <summary>
    /// Числа генератора numpy default_rng(7), которыми Python-версия строит независимый сигнал проверки: первые пять — доли полосы
    /// (тоны) и фазы, шестое — фаза внеполосной составляющей.
    /// </summary>
    private static readonly double[] VerificationUniform =
        [0.625095466604667, 0.8972138009695755, 0.7756856902451935, 0.22520718999059186, 0.30016628491122543, 0.8735534453962619];

    /// <summary>Фазы тестового сигнала выбора — default_rng(42), как в Python-версии (совпадают с фазами сигналов Ш и У).</summary>
    private static readonly double[] SelectionPhases =
        [4.862909272689599, 2.757554564287996, 5.3947298351621535, 4.381692553882582, 0.5917337285168199];

    /// <summary>Сетка вариантов me.grid Python-версии (порядок важен: при равных тактах сортировка устойчива).</summary>
    public static IReadOnlyList<SynthesisVariant> Grid(int fs, int ft)
    {
        var g = new List<SynthesisVariant>();
        void Add(string s, params (string, int)[] p) => g.Add(new SynthesisVariant(s, p.ToDictionary(x => x.Item1, x => x.Item2)));
        foreach (int a in new[] { 60, 80 })
        {
            Add("ПФ", ("A", a));
        }

        if ((double)fs / ft < 2)
        {
            foreach (int p in new[] { 1, 3, 5 })
            {
                Add("Ф", ("p", p));
            }

            foreach (int m in new[] { 2, 4 })
            {
                foreach (int l in new[] { 15, 31, 63 })
                {
                    foreach (int p in new[] { 1, 3, 5 })
                    {
                        Add("ПФM+Ф", ("M", m), ("L2", l), ("p", p));
                    }
                }
            }
        }

        if (Math.Max(fs, ft) / Math.Min(fs, ft) >= 2)
        {
            foreach (int a in new[] { 60, 80 })
            {
                Add("ПФ+ПФ", ("A", a));
            }

            foreach (int k in new[] { 2, 3, 4 })
            {
                foreach (int o in new[] { 15, 31, 63 })
                {
                    foreach (int a in new[] { 60, 80 })
                    {
                        Add("ИГФ+К+ПФ", ("K", k), ("O", o), ("A", a));
                    }
                }
            }
        }

        foreach (int k in new[] { 1, 2, 3, 4 })
        {
            foreach (int o in new[] { 7, 15, 31, 63 })
            {
                foreach (int p in new[] { 1, 3, 5 })
                {
                    Add("ИГФ+К+Ф", ("K", k), ("O", o), ("p", p));
                }
            }
        }

        return g;
    }

    /// <summary>Аналитический отсев (verify_methodology.admissible): правило 1 по ИГФ и правило 2 по Фэрроу. null — допустим.</summary>
    public static string? Reject(SynthesisVariant v, int fs, int ft, double band, double req)
    {
        IReadOnlyDictionary<string, int> prm = v.Parameters;
        string st = v.Structure;
        if (st is "ИГФ+К+Ф" or "ИГФ+К+ПФ")
        {
            int k;
            double fLow;
            if (st == "ИГФ+К+Ф")
            {
                k = fs >= ft ? fs / ft : (ft + fs - 1) / fs;
                fLow = fs >= ft ? (double)fs / k : fs;
            }
            else
            {
                k = DividingFactor(fs, ft);
                fLow = fs >= ft ? (double)fs / k : (double)ft / k;
            }

            if (k > 1)
            {
                double b = band / fLow;
                if (b >= 0.5)
                {
                    return "полоса шире половины низкой частоты";
                }

                int kmin = CicDesign.MinimumStages(k, b, req);
                if (prm["K"] < kmin)
                {
                    return $"правило 1: K = {prm["K"]} < K_min = {kmin}";
                }
            }
        }

        if (prm.TryGetValue("p", out int p) && st is "Ф" or "ПФM+Ф" or "ИГФ+К+Ф")
        {
            double fIn = st switch
            {
                "Ф" => fs,
                "ПФM+Ф" => (double)prm["M"] * fs,
                _ => fs >= ft ? (double)fs / (fs / ft) : (double)fs * ((ft + fs - 1) / fs),
            };
            bool integer = fs >= ft && fs % ft == 0 && st == "ИГФ+К+Ф";
            double rho = LagrangeKernel.MaxRelativeFrequency(p, req);
            if (!integer && band / fIn > rho)
            {
                return $"правило 2: B/F = {band / fIn:0.000} > rho_max = {rho:0.000}".Replace(',', '.');
            }
        }

        return null;
    }

    /// <summary>Наибольший делитель max(F_S, F_T), не превышающий их отношения (ступень ИГФ в ИГФ+К+ПФ и ПФ+ПФ).</summary>
    private static int DividingFactor(int fs, int ft)
    {
        int hi = Math.Max(fs, ft), ratio = hi / Math.Min(fs, ft);
        return Enumerable.Range(1, ratio).Where(k => hi % k == 0).Max();
    }

    public static FirmwareDesign Build(SynthesisVariant v, int fs, int ft, double band)
    {
        int Get(string key, int dflt) => v.Parameters.TryGetValue(key, out int x) ? x : dflt;
        return DesignBuilder.Build(v.Structure, fs, ft, band, Get("A", 80), Get("K", 4), Get("O", 31), Get("p", 3), Get("M", 2), Get("L2", 31));
    }

    /// <summary>
    /// ОСШ модели Q16 по показателю (2.15): максимум нормированной корреляции выхода с идеальным сигналом по задержке D.
    /// Идеальный сигнал — полезные тоны в моменты (m − D)/F_T. Начальное D — задержка цепочки AIF (MultirateChain.Delay), затем
    /// поиск по непрерывной задержке в ±4 выходных отсчета (сетка 0,05 и уточнение золотым сечением), как quality_vs_ideal
    /// Python-версии: у фильтра Фэрроу задержка интерполяции дробная, а AIF сообщает 0. Сравнение не зависит от соглашения
    /// о начальной фазе звеньев (в модели кода C задержка фильтров не компенсируется, в модели экспериментов Python —
    /// компенсируется целым числом отсчетов, что при нечетном K·(R − 1) дает ошибку в полотсчета).
    /// </summary>
    /// <param name="x">Вход (полезные тоны и, возможно, помеха вне полосы).</param>
    /// <param name="useful">Полезный сигнал — то, что должно остаться на выходе.</param>
    public static double Snr(FirmwareDesign d, double[] x, ToneSignal useful, int ft)
    {
        int[] xq = [.. x.Select(v => (int)Math.Truncate(v * 65536))];
        var y = new Vector([.. DesignModel.RunQ16(d, xq).Select(v => v / 65536.0)]);
        double d0 = DesignModel.Chain(d, AI.DSP.Multirate.Arithmetic.Double).Delay;
        return Math.Min(ResamplingMetrics.SnrVersusIdeal(y, useful.Value, ft, d0), MaxSnrDb);
    }

    /// <summary>Тоны тестового сигнала выбора (design.selection_tones): все в полосе [0, B].</summary>
    public static double[] SelectionTones(int band) => band switch
    {
        4000 => [300, 700, 1500, 2600, 3900],
        20000 => [1000, 5000, 11000, 17000, 19500],
        _ => [.. new[] { 0.05, 0.25, 0.55, 0.85, 0.975 }.Select(c => Math.Round(band * c, 3))],
    };

    /// <summary>Синтез. progress — шаги для строки состояния клиента.</summary>
    public static SynthesisResult Run(SynthesisSpec spec, BoardProfile board, Action<string>? progress = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        int fs = spec.SourceRate, ft = spec.TargetRate, band = spec.Band;
        double req = spec.SnrDb;
        if (fs <= 0 || ft <= 0 || !(band > 0 && band < Math.Min(fs, ft) / 2.0))
        {
            throw new SpecificationException($"ТЗ: частоты больше нуля, полоса {band} Гц меньше половины меньшей частоты ({Math.Min(fs, ft) / 2.0} Гц).");
        }

        if (fs == ft)
        {
            throw new SpecificationException("Частоты входа и выхода совпадают: передискретизация не нужна.");
        }

        var protocol = new List<SynthesisStep>();
        void Log(string step, string text)
        {
            protocol.Add(new SynthesisStep(step, text));
            progress?.Invoke(text);
        }

        IReadOnlyList<SynthesisVariant> grid = Grid(fs, ft);
        Log("1. Сетка", $"Сетка: {grid.Count} вариантов структур ПФ, Ф, ПФM+Ф, ПФ+ПФ, ИГФ+К+ПФ, ИГФ+К+Ф");

        var sel = new ToneSignal("выбор", SelectionTones(band), SelectionPhases, Amplitude);
        double[] x = sel.Sample(fs, Math.Max(0.1, 2000.0 / Math.Min(fs, ft)));
        var rejected = new List<SynthesisRejection>();
        var simulated = new List<SynthesisCandidate>();
        var designs = new Dictionary<SynthesisCandidate, FirmwareDesign>();
        int done = 0;
        foreach (SynthesisVariant v in grid)
        {
            done++;
            if (Reject(v, fs, ft, band, req) is string why)
            {
                rejected.Add(new SynthesisRejection(v.Structure, v.Parameters, "правила", why));
                continue;
            }

            FirmwareDesign d;
            double snr, pred;
            try
            {
                d = Build(v, fs, ft, band);
                pred = Predict(d, sel, fs);
                if (spec.Prescreen && pred < req - PrescreenMargin)
                {
                    rejected.Add(new SynthesisRejection(v.Structure, v.Parameters, "функционал", $"функционал (2.15): оценка ОСШ {pred:0.0} дБ"));
                    continue;
                }

                progress?.Invoke($"Моделирование {done} из {grid.Count}: {v.Text}");

                snr = Snr(d, x, sel, ft);
            }
            catch (ArgumentException ex) when (ex.Message.Contains("слишком короткие", StringComparison.Ordinal))
            {
                rejected.Add(new SynthesisRejection(v.Structure, v.Parameters, "моделирование", "переходный процесс длиннее тестового сигнала, качество оценить нельзя"));
                continue;
            }
            catch (ArgumentException ex)
            {
                // FarrowResampler AIF при понижении частоты больше чем в 3 раза и p = 1 выходит за буфер в Compact (нужно в AIF, п. 24)
                rejected.Add(new SynthesisRejection(v.Structure, v.Parameters, "моделирование",
                    "ошибка модели AIF (FarrowResampler.Compact при p = 1 и шаге больше 3): вариант не смоделирован — " + ex.Message));
                continue;
            }

            DesignEstimate e = DesignModel.Estimate(d, board);
            if (e.RamBytes > 0.5 * board.RamBytes || e.FlashBytes > 0.5 * board.FlashBytes)
            {
                rejected.Add(new SynthesisRejection(v.Structure, v.Parameters, "память", $"память: ОЗУ {e.RamBytes} байт, флеш {e.FlashBytes} байт"));
                continue;
            }

            double? load = e.CyclesPerSecond is double c && spec.Language != "micropython" ? c / board.ClockHz : null;
            var cand = new SynthesisCandidate(v.Structure, v.Parameters, snr, e.CyclesPerSecond, load, e.RamBytes, e.FlashBytes, e.OperationsPerSecond, snr >= req, pred);
            simulated.Add(cand);
            designs[cand] = d;
        }

        int byRules = rejected.Count(r => r.Stage == "правила"), byFunctional = rejected.Count(r => r.Stage == "функционал");
        Log("2. Правила", $"Отсеяно правилами 1 и 2: {byRules}; по функционалу (2.15) до моделирования: " +
            (spec.Prescreen ? byFunctional.ToString() : "отсев отключен") +
            $"; смоделировано {simulated.Count}; по памяти отсеяно {rejected.Count(r => r.Stage == "память")}");

        bool weights = board.Weights is { Count: > 0 };
        List<SynthesisCandidate> ok = [.. simulated.Where(c => c.MeetsSnr)];
        ok = weights
            ? [.. ok.OrderBy(c => c.CyclesPerSecond ?? double.MaxValue)]
            : [.. ok.OrderBy(c => c.OperationsPerSecond.TryGetValue("mul_q16", out double m) ? m : 0)];
        Log("3. Требование", $"ОСШ не ниже {req} дБ: {ok.Count} из {simulated.Count}; ранжирование по {(weights ? "тактам на плате " + board.Id : "числу умножений")}");

        List<SynthesisCandidate> feasible = [.. ok.Where(c => c.Load is not double l || l <= spec.MaxLoad)];
        int overloaded = ok.Count - feasible.Count;
        Log("4. Загрузка", $"По загрузке вычислителя (не более {spec.MaxLoad:P0}) отсеяно {overloaded}");

        // Проверка: независимый сигнал (тоны в полосе, другие фазы) и при понижении частоты — внеполосная составляющая
        double[] u = VerificationUniform;
        double[] tones = [.. u.Take(5).Select(r => (0.05 * band) + (r * 0.9 * band)).Order()];
        double[] phases = [.. u.Take(5).Select(r => r * 2 * Math.PI)];
        double dur = Math.Max(0.5, 8000.0 / Math.Min(fs, ft));
        var check = new ToneSignal("проверка", tones, phases, Amplitude);
        double[] xi = check.Sample(fs, dur);
        double[]? xo = null;
        if (fs > ft && ft - (band / 2.0) < fs / 2.0)
        {
            double fe = ft - (band / 2.0), pe = u[5] * 2 * Math.PI;
            xo = [.. xi.Select((v, i) => v + (0.1 * Math.Cos((2 * Math.PI * fe * i / fs) + pe)))];
        }

        // До проверки — оценка ее результатов по функционалу: вариант, который заведомо не пройдет, не проверяется
        var queue = new List<(SynthesisCandidate C, double Pred, double? PredOob)>();
        int skipped = 0;
        foreach (SynthesisCandidate c in feasible)
        {
            double pi = Predict(designs[c], check, fs);
            double? po = xo == null ? null : Predict(designs[c], check, fs, (ft - (band / 2.0), 0.1, u[5] * 2 * Math.PI));
            if (spec.Prescreen && Math.Min(pi, po ?? double.MaxValue) < req - PrescreenMargin)
            {
                skipped++;
                continue;
            }

            queue.Add((c, pi, po));
        }

        Log("4а. Функционал", spec.Prescreen ? $"По функционалу (2.15) до проверки отсеяно {skipped}" : "Отсев по функционалу (2.15) отключен");

        var tried = new List<SynthesisCheck>();
        SynthesisCandidate? chosen = null;
        foreach ((SynthesisCandidate c, double pi, double? po) in queue.Take(spec.MaxTries))
        {
            FirmwareDesign d = designs[c];
            double si = Snr(d, xi, check, ft);
            double? so = xo == null ? null : Snr(d, xo, check, ft);
            bool pass = Math.Min(si, so ?? MaxSnrDb) >= req;
            tried.Add(new SynthesisCheck(c.Structure, c.Parameters, c.SnrDb, si, so, pass, pi, po));
            Log("5. Проверка", $"Проверка {c.Structure} {string.Join(", ", c.Parameters.Select(p => $"{p.Key} = {p.Value}"))}: ОСШ {si:0.0} дБ" +
                (so is double o ? $", с внеполосной составляющей {o:0.0} дБ" : string.Empty) + (pass ? " — выбрана" : " — не прошла"));
            if (pass)
            {
                chosen = c;
                break;
            }
        }

        string result;
        SynthesisCandidate? best = null;
        if (chosen != null)
        {
            result = "ok";
        }
        else if (overloaded > 0 && feasible.Count == 0)
        {
            result = "нет схемы, реализуемой на вычислителе в реальном времени";
            best = ok.MinBy(c => c.Load ?? double.MaxValue);
        }
        else
        {
            result = "не найдено схемы, удовлетворяющей требованию";
        }

        Log("6. Итог", result == "ok" ? $"Выбрана {chosen!.Structure}" : result);
        return new SynthesisResult(spec, result, grid.Count, rejected, simulated, ok, overloaded, tried, chosen,
            chosen == null ? null : DesignSource.Summary(designs[chosen]), best, protocol,
            [], watch.Elapsed.TotalMilliseconds, chosen == null ? null : Spectra(designs[chosen], sel, fs, ft), byFunctional, skipped);
    }

    /// <summary>Спектры выбранного тракта: 0,5 с сигнала выбора через модель Q16 (она же — код C).</summary>
    private static SynthesisSpectra Spectra(FirmwareDesign d, ToneSignal sel, int fs, int ft)
    {
        double[] x = sel.Sample(fs, 0.5);
        var xv = new Vector(x);
        var y = new Vector([.. DesignModel.RunQ16(d, [.. x.Select(v => (int)Math.Truncate(v * 65536))]).Select(v => v / 65536.0)]);
        return new SynthesisSpectra(sel.Tones, Simulation.SignalSimulation.Of(xv, fs, null),
            Simulation.SignalSimulation.Of(y, ft, Simulation.SignalSimulation.MaxDb(xv)), [.. y.Take(64)]);
    }
}
