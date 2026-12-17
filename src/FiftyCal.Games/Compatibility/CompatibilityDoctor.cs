using FiftyCal.Games.Advisor;
using FiftyCal.Games.Library;
using FiftyCal.Sessions;

namespace FiftyCal.Games.Compatibility;

/// <summary>One result of a compatibility or shader cache check. Severity: ok | info | warning.</summary>
public sealed record CompatFinding(string Code, string Severity, Loc Text);

/// <summary>What the checks look at; tests replace the file system, registry and process list.</summary>
public sealed record CompatContext
{
    public required InstalledGame Game { get; init; }
    public IRegistryReader Registry { get; init; } = Registries.System;
    public Func<string, bool> FileExists { get; init; } = File.Exists;
    public Func<string, PeInfo?> ReadPe { get; init; } = PeImports.Read;
    /// <summary>Executables of the game to check (main exe + Unreal "-Shipping" exe). Default: found under the install folder.</summary>
    public IReadOnlyList<string>? Executables { get; init; }
    public string System32 { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.System);
    public string SysWow64 { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
    /// <summary>Exe names of running programs ("RTSS.exe").</summary>
    public IReadOnlyCollection<string> Running { get; init; } = [];
    /// <summary>GPU names of this PC (integrated + discrete on laptops).</summary>
    public IReadOnlyList<string> Gpus { get; init; } = [];
    public GameSession? LastSession { get; init; }
}

/// <summary>
/// Game Compatibility Doctor: missing Visual C++ / DirectX 9–11 runtimes for the game's own exe (from its import table),
/// the Windows "power saving GPU" choice on laptops, injectors in the game folder (ReShade, ENB, Special K)
/// and several hooking overlays at once. Read-only.
/// </summary>
public static class CompatibilityDoctor
{
    private static readonly (string Prefix, string Runtime)[] RuntimeDlls =
    [
        ("vcruntime140", "Visual C++ 2015–2022"), ("msvcp140", "Visual C++ 2015–2022"), ("concrt140", "Visual C++ 2015–2022"),
        ("msvcr120", "Visual C++ 2013"), ("msvcp120", "Visual C++ 2013"),
        ("msvcr110", "Visual C++ 2012"), ("msvcp110", "Visual C++ 2012"),
        ("msvcr100", "Visual C++ 2010"), ("msvcp100", "Visual C++ 2010"),
        ("d3dx9_", "DirectX (June 2010)"), ("d3dx10_", "DirectX (June 2010)"), ("d3dx11_", "DirectX (June 2010)"),
        ("xinput1_1", "DirectX (June 2010)"), ("xinput1_2", "DirectX (June 2010)"), ("xinput1_3", "DirectX (June 2010)"),
        ("x3daudio1_", "DirectX (June 2010)"), ("xaudio2_0", "DirectX (June 2010)"), ("xaudio2_1", "DirectX (June 2010)"), ("xaudio2_2", "DirectX (June 2010)"),
        ("xaudio2_3", "DirectX (June 2010)"), ("xaudio2_4", "DirectX (June 2010)"), ("xaudio2_5", "DirectX (June 2010)"), ("xaudio2_6", "DirectX (June 2010)"),
        ("xaudio2_7", "DirectX (June 2010)"), ("xactengine", "DirectX (June 2010)"), ("d3dcompiler_3", "DirectX (June 2010)"), ("d3dcompiler_42", "DirectX (June 2010)"),
        ("d3dcompiler_43", "DirectX (June 2010)"),
    ];

    /// <summary>Programs that hook into the game's rendering to draw over it.</summary>
    public static readonly IReadOnlyDictionary<string, string> Overlays = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["RTSS.exe"] = "RivaTuner Statistics Server", ["MSIAfterburner.exe"] = "MSI Afterburner", ["Overwolf.exe"] = "Overwolf",
        ["obs64.exe"] = "OBS Studio", ["Medal.exe"] = "Medal", ["XSplit.Core.exe"] = "XSplit", ["Discord.exe"] = "Discord",
        ["NVIDIA Overlay.exe"] = "NVIDIA Overlay", ["RadeonSoftware.exe"] = "AMD Radeon Software", ["GameBar.exe"] = "Xbox Game Bar",
        ["FPSMonitor.exe"] = "FPS Monitor", ["Fraps.exe"] = "Fraps", ["PlayClaw.exe"] = "PlayClaw", ["Bandicam.exe"] = "Bandicam",
        ["SteelSeriesGG.exe"] = "SteelSeries GG", ["Razer Cortex.exe"] = "Razer Cortex", ["CapFrameX.exe"] = "CapFrameX",
    };

    /// <summary>Files that load extra code into the game (post-processing injectors and wrappers).</summary>
    private static readonly (string File, string Name)[] Injectors =
    [
        ("ReShade.ini", "ReShade"), ("ReShade64.dll", "ReShade"), ("ReShade32.dll", "ReShade"), ("enbseries.ini", "ENBSeries"), ("enblocal.ini", "ENBSeries"),
        ("SpecialK64.dll", "Special K"), ("SpecialK32.dll", "Special K"), ("dxvk.conf", "DXVK"), ("dinput8.dll", "dinput8.dll (mod loader)"),
        ("dxgi.dll", "dxgi.dll (wrapper)"), ("d3d11.dll", "d3d11.dll (wrapper)"), ("d3d9.dll", "d3d9.dll (wrapper)"), ("winmm.dll", "winmm.dll (wrapper)"),
    ];

    public static IReadOnlyList<string> FindExecutables(InstalledGame g)
    {
        var list = new List<string>();
        if (g.MainExe is { } m) list.Add(m);
        try
        {
            if (Directory.Exists(g.InstallDir))
                list.AddRange(Directory.EnumerateFiles(g.InstallDir, "*-Shipping.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Take(2));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<CompatFinding> Check(CompatContext c)
    {
        var list = new List<CompatFinding>();
        Runtimes(c, list);
        GpuChoice(c, list);
        InjectorsIn(c, list);
        OverlaysRunning(c, list);
        return list;
    }

    private static void Runtimes(CompatContext c, List<CompatFinding> list)
    {
        var exes = c.Executables ?? FindExecutables(c.Game);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var needed = new SortedSet<string>(StringComparer.Ordinal);
        var checkedAny = false;
        foreach (var exe in exes)
        {
            if (c.ReadPe(exe) is not { } pe) continue;
            checkedAny = true;
            var arch = pe.Is64Bit ? "x64" : "x86";
            var dir = Path.GetDirectoryName(exe) ?? "";
            var sys = pe.Is64Bit ? c.System32 : c.SysWow64;
            foreach (var dll in pe.Imports)
            {
                var lower = dll.ToLowerInvariant();
                if (RuntimeDlls.FirstOrDefault(r => lower.StartsWith(r.Prefix, StringComparison.Ordinal)).Runtime is not { } runtime) continue;
                needed.Add($"{runtime} {arch}");
                if (c.FileExists(Path.Combine(dir, dll)) || c.FileExists(Path.Combine(sys, dll))) continue;
                missing.Add($"{runtime} {arch} ({dll})");
            }
        }
        if (!checkedAny) return;
        if (missing.Count > 0)
            list.Add(new CompatFinding("missing-runtime", "warning", Loc.Of(
                "Не хватает библиотек, без которых игра не запустится или упадёт при старте: {0}. Установите их с сайта Microsoft (Visual C++ Redistributable, DirectX End-User Runtime) или из папки _CommonRedist игры.",
                string.Join(", ", missing))));
        else
            list.Add(new CompatFinding("runtimes-ok", "ok", needed.Count == 0
                ? Loc.Of("Игре не нужны отдельные библиотеки Visual C++ и DirectX: всё своё.")
                : Loc.Of("Нужные библиотеки на месте: {0}.", string.Join(", ", needed))));
    }

    private static bool IsIntegrated(string gpu) =>
        gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("Arc A", StringComparison.OrdinalIgnoreCase)
        || gpu.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) || gpu.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase)
        || gpu.Contains("Radeon 610M", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Radeon 780M", StringComparison.OrdinalIgnoreCase)
        || gpu.Contains("Radeon 880M", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Radeon 890M", StringComparison.OrdinalIgnoreCase);

    private static void GpuChoice(CompatContext c, List<CompatFinding> list)
    {
        var hybrid = c.Gpus.Any(IsIntegrated) && c.Gpus.Any(g => !IsIntegrated(g));
        if (!hybrid) return;
        const string key = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences";
        var exes = c.Executables ?? FindExecutables(c.Game);
        var pref = exes.Select(e => c.Registry.Value(key, e)).FirstOrDefault(v => v is not null);
        if (pref?.Contains("GpuPreference=1", StringComparison.Ordinal) == true)
            list.Add(new CompatFinding("gpu-power-saving", "warning", Loc.Of(
                "В Windows для этой игры выбран энергосберегающий графический процессор (встроенная графика). Параметры → Система → Дисплей → Графика: выберите для игры «Высокая производительность».")));
        else if (c.LastSession is { Hardware.GpuLoad.Avg: < 15 } s && s.Frames.AvgFps is > 0)
            list.Add(new CompatFinding("gpu-maybe-integrated", "info", Loc.Of(
                "В прошлой игре дискретная видеокарта была почти не загружена (в среднем {0:0}%): похоже, игра шла на встроенной графике. Выберите для неё «Высокая производительность» в Параметры → Система → Дисплей → Графика или в панели NVIDIA/AMD.",
                s.Hardware.GpuLoad!.Avg)));
        else if (pref?.Contains("GpuPreference=2", StringComparison.Ordinal) == true)
            list.Add(new CompatFinding("gpu-high-performance", "ok", Loc.Of("Для игры в Windows выбрана дискретная видеокарта.")));
    }

    private static void InjectorsIn(CompatContext c, List<CompatFinding> list)
    {
        var dirs = (c.Executables ?? FindExecutables(c.Game)).Select(Path.GetDirectoryName).Where(d => d is not null).Append(c.Game.InstallDir)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var d in dirs)
            foreach (var (file, name) in Injectors)
                if (c.FileExists(Path.Combine(d!, file))) found.Add(name);
        if (found.Count > 0)
            list.Add(new CompatFinding("injector", "info", Loc.Of(
                "В папке игры есть то, что встраивается в игру: {0}. Такие моды — частая причина падений после обновления игры или драйвера, а в играх с античитом — причина бана. Если игра падает, уберите их первыми.",
                string.Join(", ", found))));
    }

    private static void OverlaysRunning(CompatContext c, List<CompatFinding> list)
    {
        var names = c.Running.Select(r => Overlays.GetValueOrDefault(r)).Where(n => n is not null).Distinct().Order(StringComparer.Ordinal).ToList();
        if (names.Count >= 2)
            list.Add(new CompatFinding("overlays", "info", Loc.Of(
                "Запущено несколько программ, рисующих поверх игр: {0}. Вместе они иногда конфликтуют (падение при запуске, чёрный экран, статтеры). Если игра ведёт себя странно, закройте их по одной.",
                string.Join(", ", names))));
    }
}
