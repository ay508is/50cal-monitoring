using System.Text;
using FiftyCal.Games.Compatibility;
using FiftyCal.Games.Library;
using FiftyCal.Sessions;

namespace FiftyCal.Games.Tests;

public sealed class CompatibilityTests
{
    /// <summary>Minimal PE: DOS header, PE header, optional header with the import directory, one section with the descriptors and names.</summary>
    internal static byte[] Pe(bool is64, params string[] imports)
    {
        var b = new byte[0x1000];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        const int pe = 0x80;
        BitConverter.GetBytes(pe).CopyTo(b, 0x3C);
        "PE\0\0"u8.ToArray().CopyTo(b, pe);
        BitConverter.GetBytes((ushort)1).CopyTo(b, pe + 6); // sections
        var optSize = (ushort)(is64 ? 240 : 224);
        BitConverter.GetBytes(optSize).CopyTo(b, pe + 20);
        var opt = pe + 24;
        BitConverter.GetBytes((ushort)(is64 ? 0x20B : 0x10B)).CopyTo(b, opt);
        var dirs = opt + (is64 ? 112 : 96);
        const int sectionVa = 0x2000, sectionRaw = 0x400;
        BitConverter.GetBytes(sectionVa).CopyTo(b, dirs + 8); // import table RVA = section start
        var sec = opt + optSize;
        BitConverter.GetBytes(0x800).CopyTo(b, sec + 8);   // VirtualSize
        BitConverter.GetBytes(sectionVa).CopyTo(b, sec + 12);
        BitConverter.GetBytes(0x800).CopyTo(b, sec + 16);  // SizeOfRawData
        BitConverter.GetBytes(sectionRaw).CopyTo(b, sec + 20);
        var namePos = 0x200;
        for (var i = 0; i < imports.Length; i++)
        {
            BitConverter.GetBytes(sectionVa + namePos).CopyTo(b, sectionRaw + i * 20 + 12);
            BitConverter.GetBytes(1).CopyTo(b, sectionRaw + i * 20); // non-zero OriginalFirstThunk
            Encoding.ASCII.GetBytes(imports[i]).CopyTo(b, sectionRaw + namePos);
            namePos += imports[i].Length + 1;
        }
        return b;
    }

    [Fact]
    public void Pe_imports_are_read()
    {
        var info = PeImports.Parse(Pe(true, "KERNEL32.dll", "VCRUNTIME140.dll"));
        Assert.NotNull(info);
        Assert.True(info!.Is64Bit);
        Assert.Equal(["KERNEL32.dll", "VCRUNTIME140.dll"], info.Imports);
        Assert.False(PeImports.Parse(Pe(false, "d3dx9_43.dll"))!.Is64Bit);
        Assert.Null(PeImports.Parse("not a PE file at all, just text......................................"u8));
    }

    private static readonly InstalledGame Game = new() { Id = "steam:1", Name = "Old Game", Launcher = Launchers.Steam, InstallDir = @"C:\Games\Old", MainExe = @"C:\Games\Old\old.exe" };

    [Fact]
    public void Missing_runtimes_power_saving_gpu_injectors_and_overlays()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(@"C:\Windows\SysWOW64", "MSVCP140.dll"), Path.Combine(@"C:\Games\Old", "ReShade.ini"), Path.Combine(@"C:\Games\Old", "dxgi.dll"),
        };
        var reg = new MemoryRegistry().Set(@"HKCU\Software\Microsoft\DirectX\UserGpuPreferences", @"C:\Games\Old\old.exe", "GpuPreference=1;");
        var c = new CompatContext
        {
            Game = Game, Registry = reg, FileExists = files.Contains, Executables = [Game.MainExe!],
            ReadPe = _ => PeImports.Parse(Pe(false, "KERNEL32.dll", "MSVCP140.dll", "VCRUNTIME140.dll", "d3dx9_43.dll", "XINPUT1_3.dll")),
            System32 = @"C:\Windows\System32", SysWow64 = @"C:\Windows\SysWOW64",
            Running = ["RTSS.exe", "MSIAfterburner.exe", "explorer.exe", "Discord.exe"],
            Gpus = ["AMD Radeon(TM) 610M", "AMD Radeon(TM) Graphics", "NVIDIA GeForce RTX 5070 Laptop GPU"],
        };
        var f = CompatibilityDoctor.Check(c).ToDictionary(x => x.Code);
        Assert.Equal("warning", f["missing-runtime"].Severity);
        Assert.Contains("DirectX (June 2010) x86 (XINPUT1_3.dll), DirectX (June 2010) x86 (d3dx9_43.dll), Visual C++ 2015–2022 x86 (VCRUNTIME140.dll)", f["missing-runtime"].Text.Ru);
        Assert.DoesNotContain("MSVCP140", f["missing-runtime"].Text.Ru);
        Assert.True(f.ContainsKey("gpu-power-saving"));
        Assert.Contains("ReShade", f["injector"].Text.Ru);
        Assert.Contains("Discord, MSI Afterburner, RivaTuner Statistics Server", f["overlays"].Text.Ru);
    }

    [Fact]
    public void Everything_present_and_low_dgpu_load_hint()
    {
        var c = new CompatContext
        {
            Game = Game, Registry = new MemoryRegistry(), FileExists = p => p.StartsWith(@"C:\Windows\System32", StringComparison.Ordinal), Executables = [Game.MainExe!],
            ReadPe = _ => PeImports.Parse(Pe(true, "VCRUNTIME140.dll", "VCRUNTIME140_1.dll")),
            System32 = @"C:\Windows\System32", Running = ["Discord.exe"], Gpus = ["Intel(R) UHD Graphics", "NVIDIA GeForce RTX 4060 Laptop GPU"],
            LastSession = new GameSession { Frames = new FrameSummary { AvgFps = 40 }, Hardware = new HardwareSummary { GpuLoad = new Stat(0, 6, 12, 600) } },
        };
        var f = CompatibilityDoctor.Check(c).ToDictionary(x => x.Code);
        Assert.Equal("ok", f["runtimes-ok"].Severity);
        Assert.Contains("Visual C++ 2015–2022 x64", f["runtimes-ok"].Text.Ru);
        Assert.True(f.ContainsKey("gpu-maybe-integrated"));
        Assert.False(f.ContainsKey("overlays")); // one overlay is fine
    }

    [Fact]
    public void Shader_cache_full_rebuild_hint_and_clear()
    {
        using var t = new TempDir();
        var nv = Path.Combine(t.Root, "NVIDIA", "DXCache");
        Directory.CreateDirectory(nv);
        File.WriteAllBytes(Path.Combine(nv, "a.nvph"), new byte[300_000]);
        File.WriteAllBytes(Path.Combine(nv, "b.toc"), new byte[100]);
        var caches = ShaderCacheDoctor.Scan(ShaderCacheDoctor.DriverCacheDirs(t.Root));
        var dx = Assert.Single(caches);
        Assert.Equal("NVIDIA DirectX", dx.Name);
        Assert.Equal(2, dx.Files);
        Assert.Equal("shader-cache-ok", Assert.Single(ShaderCacheDoctor.Analyze(caches, null)).Code);

        var full = new List<ShaderCacheDir> { dx with { SizeMb = 3900 } };
        var last = new GameSession
        {
            Hitches = new HitchReport { AnyCauses = [new HitchCauseCount(HitchCodes.GameCpuSpike, 12)] },
            ChangesSincePrevious = [new FiftyCal.Core.Inventory.InventoryChange(FiftyCal.Core.Inventory.InventoryKinds.GpuDriver, "NVIDIA GeForce RTX 5070 Laptop GPU", "566.14", "572.16")],
        };
        var codes = ShaderCacheDoctor.Analyze(full, last).Select(x => x.Code).ToList();
        Assert.Equal(["shader-cache-full", "shader-rebuild"], codes);

        Assert.Equal(0.3, ShaderCacheDoctor.Clear(caches));
        Assert.Empty(Directory.EnumerateFiles(nv));
        Assert.True(Directory.Exists(nv)); // the folder stays, the driver refills it
    }

    [Fact]
    public void Steam_shader_cache_folder()
    {
        var g = new InstalledGame { Id = "steam:1091500", Name = "Cyberpunk 2077", Launcher = Launchers.Steam, InstallDir = Path.Combine("D", "SteamLibrary", "steamapps", "common", "Cyberpunk 2077") };
        Assert.Equal(Path.Combine("D", "SteamLibrary", "steamapps", "shadercache", "1091500"), ShaderCacheDoctor.SteamDir(g)!.Value.Path);
        Assert.Null(ShaderCacheDoctor.SteamDir(g with { Id = "epic:x" }));
    }
}
