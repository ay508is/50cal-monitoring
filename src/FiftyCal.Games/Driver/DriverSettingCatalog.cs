namespace FiftyCal.Games.Driver;

/// <summary>One choice of a driver setting. Labels are Russian (UI translates them with L.T) and English (reports).</summary>
public sealed record DriverOption(uint Value, string Ru, string En);

/// <summary>
/// A driver setting 50cal can change. Ids and values are from NVIDIA's public NvApiDriverSettings.h (MIT).
/// <see cref="Hidden"/> = not shown (or shown only partly) in NVIDIA App / Control Panel, like in Profile Inspector.
/// <see cref="Requires"/> = another setting that must be on for this one to work (the DLSS overrides).
/// </summary>
public sealed record DriverSettingDef(
    uint Id, string Key, string En, string Ru, string HintRu, uint Default, IReadOnlyList<DriverOption> Options,
    bool Hidden = false, (uint Id, uint Value)? Requires = null)
{
    public DriverOption? Option(uint value) => Options.FirstOrDefault(o => o.Value == value);

    /// <summary>English text of a value for reports: option label or the raw number.</summary>
    public string EnValue(uint value) => Option(value)?.En ?? (Key == "fps-limit" ? $"{value} FPS" : $"0x{value:X}");
}

/// <summary>The curated list of NVIDIA driver settings shown on the "Games" page and allowed through the service.</summary>
public static class DriverSettingCatalog
{
    public const uint FrameRateLimit = 0x10835002;   // FRL_FPS_ID
    public const uint PreRenderLimit = 0x007BA09E;   // PRERENDERLIMIT_ID
    public const uint VSync = 0x00A879CF;            // VSYNCMODE_ID
    public const uint PowerMode = 0x1057EB71;        // PREFERRED_PSTATE_ID
    public const uint TextureQuality = 0x00CE2691;   // QUALITY_ENHANCEMENTS_ID
    public const uint NegativeLodBias = 0x0019BB68;  // PS_TEXFILTER_NO_NEG_LODBIAS_ID
    public const uint GSync = 0x10A879CF;            // VRR_APP_OVERRIDE_ID
    public const uint DlssSrOverride = 0x10E41E01;   // NGX_DLSS_SR_OVERRIDE_ID
    public const uint DlssSrPreset = 0x10E41DF3;     // NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID
    public const uint DlssSrMode = 0x10AFB768;       // NGX_DLSS_SR_MODE_ID
    public const uint DlssFgOverride = 0x10E41E03;   // NGX_DLSS_FG_OVERRIDE_ID
    public const uint DlssMultiFrame = 0x104D6667;   // NGX_DLSSG_MULTI_FRAME_COUNT_ID

    private static DriverOption O(uint v, string ru, string en) => new(v, ru, en);

    private static readonly uint[] FpsSteps = [30, 40, 45, 50, 60, 72, 75, 90, 100, 117, 120, 138, 141, 144, 160, 165, 170, 180, 200, 237, 240];

    public static readonly IReadOnlyList<DriverSettingDef> All =
    [
        new(FrameRateLimit, "fps-limit", "Max frame rate", "Ограничение FPS",
            "Ровнее кадры, тише и холоднее ноутбук. Для G-SYNC ставьте на 3–4 кадра ниже частоты монитора.",
            0, [O(0, "Выкл.", "Off"), .. FpsSteps.Select(f => O(f, $"{f} FPS", $"{f} FPS"))]),
        new(PreRenderLimit, "low-latency", "Low latency mode (max pre-rendered frames)", "Режим низкой задержки",
            "«Вкл.» = 1 кадр в очереди: меньше задержка ввода. Значения 2–4 скрыты в NVIDIA App: больше FPS при упоре в CPU, но выше задержка. Игры с NVIDIA Reflex это игнорируют.",
            0, [O(0, "Решает игра", "Application-controlled"), O(1, "Вкл. (1 кадр)", "On (1 frame)"), O(2, "2 кадра", "2 frames"), O(3, "3 кадра", "3 frames"), O(4, "4 кадра", "4 frames")],
            Hidden: true),
        new(VSync, "vsync", "Vertical sync", "Вертикальная синхронизация",
            "«Быстрая» убирает разрывы без задержки обычной V-Sync, когда FPS выше частоты монитора.",
            0x60925292, [O(0x60925292, "Решает игра", "Application-controlled"), O(0x08416747, "Выкл.", "Force off"), O(0x47814940, "Вкл.", "Force on"), O(0x18888888, "Быстрая", "Fast")]),
        new(PowerMode, "power", "Power management mode", "Режим управления питанием",
            "«Максимальная производительность» держит частоты видеокарты высокими: меньше просадок, но больше нагрев и расход батареи.",
            5, [O(5, "Оптимальное энергопотребление", "Optimal power"), O(0, "Адаптивный", "Adaptive"), O(1, "Максимальная производительность", "Prefer maximum performance"), O(3, "Стабильная производительность (скрыто)", "Prefer consistent performance")]),
        new(TextureQuality, "texture-quality", "Texture filtering - Quality", "Фильтрация текстур: качество",
            "Почти не влияет на FPS на современных видеокартах; «Высокое качество» убирает мерцание текстур.",
            0, [O(0xFFFFFFF6, "Высокое качество", "High quality"), O(0, "Качество", "Quality"), O(10, "Производительность", "Performance"), O(20, "Высокая производительность", "High performance")]),
        new(NegativeLodBias, "lod-bias", "Texture filtering - Negative LOD bias", "Отрицательный LOD bias",
            "«Привязка» убирает мерцание мелких деталей в старых играх. Скрыто в NVIDIA App.",
            0, [O(0, "Разрешить", "Allow"), O(1, "Привязка", "Clamp")], Hidden: true),
        new(GSync, "gsync", "G-SYNC for this application", "G-SYNC для этой игры",
            "Выключите, если игра мерцает или дёргается с G-SYNC.",
            0, [O(0, "Разрешить", "Allow"), O(1, "Выкл.", "Force off"), O(4, "Фиксированная частота", "Fixed refresh")]),
        new(DlssSrPreset, "dlss-preset", "DLSS Super Resolution preset override", "DLSS: модель (пресет)",
            "Подменяет модель DLSS в игре на новую без её обновления. «Последняя» = как «Latest» в NVIDIA App; буквы пресетов скрыты в App.",
            0, [O(0, "Решает игра", "Off (game decides)"), O(0x00FFFFFF, "Последняя", "Latest"), O(11, "Пресет K (трансформер)", "Preset K"), O(10, "Пресет J (трансформер)", "Preset J"),
                O(12, "Пресет L", "Preset L"), O(13, "Пресет M", "Preset M"), O(6, "Пресет F (CNN)", "Preset F"), O(5, "Пресет E (CNN)", "Preset E")],
            Requires: (DlssSrOverride, 1)),
        new(DlssSrMode, "dlss-mode", "DLSS Super Resolution mode override", "DLSS: режим",
            "Принудительно DLAA (лучше картинка) или Ultra Performance (больше FPS), даже если в игре нет такого пункта.",
            3, [O(3, "Решает игра", "Game decides"), O(4, "DLAA", "DLAA"), O(2, "Качество", "Quality"), O(1, "Баланс", "Balanced"), O(0, "Производительность", "Performance"), O(5, "Ультрапроизводительность", "Ultra performance")],
            Requires: (DlssSrOverride, 1)),
        new(DlssMultiFrame, "dlss-mfg", "DLSS Multi Frame Generation count override", "DLSS: генерация кадров",
            "Число сгенерированных кадров на один настоящий (RTX 50). Работает только в играх с DLSS Frame Generation. Увеличивает задержку.",
            0, [O(0, "Решает игра", "Game decides"), O(1, "2x", "2x"), O(2, "3x", "3x"), O(3, "4x", "4x")],
            Requires: (DlssFgOverride, 1)),
    ];

    /// <summary>Settings that are only switched on as a dependency of another one; not shown, but allowed.</summary>
    public static readonly IReadOnlyList<DriverSettingDef> Dependencies =
    [
        new(DlssSrOverride, "dlss-sr-override", "DLSS-SR override enabled", "DLSS: переопределение", "", 0, [O(0, "Выкл.", "Off"), O(1, "Вкл.", "On")]),
        new(DlssFgOverride, "dlss-fg-override", "DLSS-FG override enabled", "DLSS FG: переопределение", "", 0, [O(0, "Выкл.", "Off"), O(1, "Вкл.", "On")]),
    ];

    public static DriverSettingDef? Find(uint id) => All.FirstOrDefault(d => d.Id == id) ?? Dependencies.FirstOrDefault(d => d.Id == id);

    /// <summary>Is <paramref name="value"/> allowed for <paramref name="id"/>? The service refuses everything else.</summary>
    public static bool IsAllowed(uint id, uint value) =>
        Find(id) is { } d && (d.Option(value) is not null || (d.Id == FrameRateLimit && value <= 1023));
}
