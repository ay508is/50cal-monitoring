using FiftyCal.Games.Advisor;
using FiftyCal.Sessions;

namespace FiftyCal.Games.Compatibility;

/// <summary>One shader cache folder: the driver's (NVIDIA, AMD, Intel), Windows' D3D12 cache or Steam's per-game cache.</summary>
public sealed record ShaderCacheDir(string Name, string Path, double SizeMb, int Files, DateTimeOffset? Newest, DateTimeOffset? Oldest, bool Clearable);

/// <summary>
/// Shader Cache Doctor: sizes of the shader caches, whether the NVIDIA cache is at its size limit (old shaders get dropped
/// and recompiled: stutter in familiar places), and whether recent stutter looks like shaders being rebuilt after a driver
/// or game update. Can clear the driver caches (they rebuild on their own) when a corrupted cache is suspected.
/// </summary>
public static class ShaderCacheDoctor
{
    /// <summary>NVIDIA's default shader cache limit (driver setting "Shader Cache Size" = Driver Default).</summary>
    public const double NvidiaDefaultLimitMb = 4096;

    public static IReadOnlyList<(string Name, string Path, bool Clearable)> DriverCacheDirs(string localAppData, string? localLow = null) =>
    [
        ("NVIDIA DirectX", System.IO.Path.Combine(localAppData, "NVIDIA", "DXCache"), true),
        ("NVIDIA OpenGL/Vulkan", System.IO.Path.Combine(localAppData, "NVIDIA", "GLCache"), true),
        ("NVIDIA (per-app)", System.IO.Path.Combine(localLow ?? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(localAppData) ?? localAppData, "LocalLow"), "NVIDIA", "PerDriverVersion", "DXCache"), true),
        ("AMD DirectX", System.IO.Path.Combine(localAppData, "AMD", "DxCache"), true),
        ("AMD DirectX 12", System.IO.Path.Combine(localAppData, "AMD", "DxcCache"), true),
        ("AMD Vulkan", System.IO.Path.Combine(localAppData, "AMD", "VkCache"), true),
        ("Intel", System.IO.Path.Combine(localAppData, "Intel", "ShaderCache"), true),
        ("Windows D3D12", System.IO.Path.Combine(localAppData, "D3DSCache"), true),
    ];

    public static List<ShaderCacheDir> Scan(IEnumerable<(string Name, string Path, bool Clearable)> dirs)
    {
        var list = new List<ShaderCacheDir>();
        foreach (var (name, path, clearable) in dirs)
        {
            if (!Directory.Exists(path)) continue;
            long bytes = 0;
            var files = 0;
            DateTime? newest = null, oldest = null;
            try
            {
                foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    bytes += f.Length;
                    files++;
                    var t = f.LastWriteTimeUtc;
                    if (newest is null || t > newest) newest = t;
                    if (oldest is null || t < oldest) oldest = t;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            list.Add(new ShaderCacheDir(name, path, Math.Round(bytes / 1048576.0, 1), files,
                newest is { } n ? new DateTimeOffset(n, TimeSpan.Zero) : null, oldest is { } o ? new DateTimeOffset(o, TimeSpan.Zero) : null, clearable));
        }
        return list;
    }

    /// <summary>Steam keeps a per-game cache in steamapps\shadercache\{appid} (Vulkan/OpenGL pre-caching).</summary>
    public static (string Name, string Path, bool Clearable)? SteamDir(FiftyCal.Games.Library.InstalledGame g)
    {
        if (!g.Id.StartsWith("steam:", StringComparison.Ordinal)) return null;
        var steamapps = g.InstallDir;
        for (var i = 0; i < 3 && steamapps is not null && !string.Equals(System.IO.Path.GetFileName(steamapps), "steamapps", StringComparison.OrdinalIgnoreCase); i++)
            steamapps = System.IO.Path.GetDirectoryName(steamapps);
        return steamapps is null ? null : ("Steam (" + g.Name + ")", System.IO.Path.Combine(steamapps, "shadercache", g.Id["steam:".Length..]), false);
    }

    public static List<CompatFinding> Analyze(IReadOnlyList<ShaderCacheDir> caches, GameSession? last)
    {
        var list = new List<CompatFinding>();
        var nv = caches.Where(c => c.Name.StartsWith("NVIDIA", StringComparison.Ordinal) && c.Name != "NVIDIA OpenGL/Vulkan").Sum(c => c.SizeMb);
        if (nv >= NvidiaDefaultLimitMb * 0.9)
            list.Add(new CompatFinding("shader-cache-full", "warning", Loc.Of(
                "Кэш шейдеров NVIDIA занимает {0:0.0} ГБ — это у предела по умолчанию (4 ГБ). Драйвер выбрасывает старые шейдеры и компилирует их заново: статтеры в уже знакомых местах. В панели управления NVIDIA поставьте «Размер кэша шейдеров» 10 ГБ или «Без ограничений».",
                nv / 1024)));

        if (last?.Hitches is { } h && (h.AnyCauses.FirstOrDefault(c => c.Code == HitchCodes.GameCpuSpike)?.Count ?? 0) is var spikes && spikes >= 5
            && last.ChangesSincePrevious?.FirstOrDefault(c => c.Kind is FiftyCal.Core.Inventory.InventoryKinds.GpuDriver or FiftyCal.Core.Inventory.InventoryKinds.Game) is { } change)
            list.Add(new CompatFinding("shader-rebuild", "info", Loc.Of(
                "В прошлой игре {0} рывков со всплеском нагрузки на процессор сразу после смены «{1}»: похоже на компиляцию шейдеров заново. Это проходит само за 1–2 игры; если не прошло — очистите кэш шейдеров ниже.",
                spikes, change.Item)));

        var total = caches.Sum(c => c.SizeMb);
        if (list.Count == 0 && caches.Count > 0)
            list.Add(new CompatFinding("shader-cache-ok", "ok", Loc.Of("Кэш шейдеров: {0:0} МБ, до предела далеко.", total)));
        return list;
    }

    /// <summary>Deletes the files of clearable caches (files in use are skipped). Returns freed MB.</summary>
    public static double Clear(IEnumerable<ShaderCacheDir> caches)
    {
        long freed = 0;
        foreach (var c in caches.Where(c => c.Clearable && Directory.Exists(c.Path)))
            foreach (var f in new DirectoryInfo(c.Path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                try
                {
                    var len = f.Length;
                    f.Delete();
                    freed += len;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        return Math.Round(freed / 1048576.0, 1);
    }
}
