namespace DSPIIR.Core.Resampling;

/// <summary>
/// Описание системы передискретизации, как его передает инструмент.
/// </summary>
/// <param name="Scheme">
/// polyphase (стандартная схема главы 3 в полифазной реализации: КИХ по Кайзеру на P·F_S),
/// cic_corrector_farrow (ИГФ + корректор + Фэрроу, рис. 3.1) или chain (своя цепочка из Stages).
/// </param>
/// <param name="SourceRate">F_S, Гц.</param>
/// <param name="TargetRate">F_T, Гц.</param>
/// <param name="Band">Граница полосы сигнала B, Гц.</param>
/// <param name="AttenuationDb">Затухание КИХ по Кайзеру, дБ (polyphase).</param>
/// <param name="CicStages">K, число каскадов ИГФ.</param>
/// <param name="CorrectorTaps">O, число коэффициентов корректора (нечетное).</param>
/// <param name="CorrectorBeta">Параметр окна Кайзера корректора.</param>
/// <param name="FarrowOrder">Степень полинома Лагранжа фильтра Фэрроу: 1, 3 или 5.</param>
/// <param name="Stages">Звенья цепочки (Scheme = chain).</param>
public sealed record ResamplerSpec(
    string Scheme,
    int SourceRate,
    int TargetRate,
    double Band,
    double AttenuationDb = 80,
    int CicStages = 4,
    int CorrectorTaps = 31,
    double CorrectorBeta = 5.0,
    int FarrowOrder = 3,
    IReadOnlyList<ChainStage>? Stages = null);

/// <summary>
/// Звено своей многоскоростной цепочки. Частота на входе звена равна частоте на выходе предыдущего.
/// </summary>
/// <param name="Type">cic_decimator, cic_interpolator, corrector, polyphase или farrow.</param>
/// <param name="Factor">Коэффициент ИГФ R (cic_decimator, cic_interpolator, corrector).</param>
/// <param name="CicStages">K, число каскадов ИГФ (cic_*, corrector).</param>
/// <param name="Interpolation">P для polyphase.</param>
/// <param name="Decimation">Q для polyphase.</param>
/// <param name="AttenuationDb">Затухание КИХ по Кайзеру для polyphase, дБ.</param>
/// <param name="Taps">Число коэффициентов корректора (нечетное).</param>
/// <param name="Beta">Параметр окна Кайзера корректора.</param>
/// <param name="CutoffHz">Граница полосы корректора, Гц; по умолчанию середина между B и половиной частоты звена.</param>
/// <param name="OutputRate">Частота на выходе фильтра Фэрроу, Гц.</param>
/// <param name="FarrowOrder">Степень полинома Лагранжа: 1, 3 или 5.</param>
public sealed record ChainStage(
    string Type,
    int Factor = 0,
    int CicStages = 4,
    int Interpolation = 1,
    int Decimation = 1,
    double AttenuationDb = 80,
    int Taps = 31,
    double Beta = 5.0,
    double? CutoffHz = null,
    long OutputRate = 0,
    int FarrowOrder = 3);
