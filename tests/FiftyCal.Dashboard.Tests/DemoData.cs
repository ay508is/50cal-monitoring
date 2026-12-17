using FiftyCal.Core.Live;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Правдоподобные данные ноутбука пользователя (Ryzen 9 8940HX + RTX 5070 Laptop) во время игры.</summary>
internal static class DemoData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 13, 20, 42, 0, TimeSpan.Zero);

    public static LiveSnapshot Snapshot(DateTimeOffset t, int i, Random rnd)
    {
        var wave = Math.Sin(i / 23.0) * 0.5 + Math.Sin(i / 7.0) * 0.3;
        var inGame = i > 60;
        float cpuLoad = (float)(inGame ? 48 + wave * 14 + rnd.NextDouble() * 8 : 9 + rnd.NextDouble() * 6);
        float gpuLoad = (float)(inGame ? 93 + wave * 4 + rnd.NextDouble() * 3 : 4 + rnd.NextDouble() * 3);
        float cpuTemp = (float)(inGame ? 86 + wave * 5 + rnd.NextDouble() * 2 : 56 + rnd.NextDouble() * 3);
        float gpuTemp = (float)(inGame ? 79 + wave * 3 + rnd.NextDouble() : 47 + rnd.NextDouble());
        float fps = (float)(98 + wave * 22 + rnd.NextDouble() * 6 - (i % 97 == 0 ? 45 : 0));
        return new LiveSnapshot
        {
            T = t,
            Game = inGame ? "Cyberpunk2077.exe" : null,
            Fps = inGame ? fps : null,
            FrameTimeMs = inGame ? 1000 / fps : null,
            Low1Fps = inGame ? fps * 0.71f : null,
            Low01Fps = inGame ? fps * 0.55f : null,
            Stutters = inGame ? (i % 97 < 10 ? 1 : 0) : null,
            CpuName = "AMD Ryzen 9 8940HX",
            CpuLoad = cpuLoad,
            CpuTemp = cpuTemp,
            CpuCoreMaxTemp = cpuTemp + 4,
            CpuPowerW = inGame ? 62 + (float)wave * 12 : 18,
            CpuClockMhz = inGame ? 4650 + (float)wave * 200 : 3100,
            GpuName = "NVIDIA GeForce RTX 5070 Laptop GPU",
            GpuLoad = gpuLoad,
            GpuTemp = gpuTemp,
            GpuHotSpot = gpuTemp + 11,
            GpuPowerW = inGame ? 104 + (float)wave * 8 : 9,
            GpuClockMhz = inGame ? 2280 + (float)wave * 60 : 600,
            GpuMemClockMhz = inGame ? 12001 : 810,
            VramUsedMb = inGame ? 6900 : 900,
            VramTotalMb = 8151,
            RamUsedGb = inGame ? 19.4f : 11.2f,
            RamTotalGb = 31.3f,
            BatteryPercent = 100,
            BatteryChargeW = null,
            Disks =
            [
                new DiskSnapshot { Name = "Samsung SSD 990 PRO 2TB", TempC = 52, UsedPercent = 68, ActivityPercent = 4, LifePercent = 98 },
                new DiskSnapshot { Name = "WD_BLACK SN770 1TB", TempC = 44, UsedPercent = 41, ActivityPercent = 0, LifePercent = 100 },
            ],
        };
    }

    public static MainViewModel CreateViewModel(string reportsDir, int seconds = 600)
    {
        WriteReports(reportsDir);
        var sessions = Path.Combine(reportsDir, "sessions");
        DemoSessions.Write(sessions);
        var vm = new MainViewModel(new DashboardSettings { ChartMinutes = 5 }, new ReportScanner([reportsDir]), sessions: new SessionScanner([sessions]))
        {
            // Настройки оверлея во временной папке теста, а не в %LocalAppData% пользователя.
            Overlay = new OverlaySettingsViewModel(Path.Combine(reportsDir, "overlay.json")),
        };
        // Стресс-тест: заключения и настройки тоже во временной папке.
        vm.Stress = new StressViewModel(vm, Path.Combine(reportsDir, "stress"));
        // Игры: выдуманная библиотека и профили драйвера в памяти, а не реальный ПК, на котором идут тесты.
        vm.Games = DemoGames.Create(Path.Combine(reportsDir, "games-demo"), sessions).Vm;
        var rnd = new Random(50);
        var start = Now - TimeSpan.FromSeconds(seconds);
        for (var i = 0; i < seconds; i++)
        {
            var t = start + TimeSpan.FromSeconds(i);
            vm.Apply(Snapshot(t, i, rnd));
            var burst = i % 40 < 6 ? 38e6 : 2.5e6;
            vm.ApplyNetwork(t, (float)(burst * (0.6 + rnd.NextDouble() * 0.6)), (float)(180e3 * (0.5 + rnd.NextDouble())), "Wi-Fi");
        }
        vm.ApplyReports(vm.Scanner.Scan());
        vm.Sessions.Apply(vm.Sessions.Scanner.Scan());
        return vm;
    }

    public static void WriteReports(string dir)
    {
        Write(dir, "2026-12-12_23-14-05_GpuDriverTimeout", "GpuDriverTimeout", Now.AddHours(-21).AddMinutes(-28),
            "Драйвер видеокарты NVIDIA перестал отвечать и был перезапущен (TDR, Display event 4101). За 40 с до сбоя GPU была загружена на 99 %, hot spot 97 °C.");
        Write(dir, "2026-12-12_20-41-10_Bsod", "Bsod", Now.AddDays(-1),
            "Синий экран DRIVER_IRQL_NOT_LESS_OR_EQUAL. Адрес сбоя из minidump указывает в драйвер Wi-Fi rtwlane.sys.",
            """
            , "dumps": [{ "path": "C:\\Windows\\Minidump\\121226-9921-01.dmp", "kind": "KernelMinidump",
                "analysis": { "bugCheckCodeText": "0x000000D1", "bugCheckName": "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
                  "faultingModule": { "module": "rtwlane.sys", "description": "Realtek Wi-Fi driver", "isWindowsComponent": false } } }]
            """);
        Write(dir, "2026-12-10_18-02-41_AppCrash", "AppCrash", Now.AddDays(-3).AddHours(-2),
            "Игра Cyberpunk2077.exe упала с исключением 0xC0000005 (нарушение доступа) в модуле nvwgf2umx.dll.");
    }

    private static void Write(string root, string name, string type, DateTimeOffset time, string summary, string extra = "")
    {
        var d = Path.Combine(root, name);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "report.json"), $$"""
            { "schemaVersion": "1.0", "type": "{{type}}", "incidentTime": "{{time:O}}", "summary": "{{summary}}",
              "reason": "test", "facts": ["a", "b", "c"], "hypotheses": [{}, {}] {{extra}} }
            """);
        File.WriteAllText(Path.Combine(d, "report.md"), "# 50cal incident report: " + type + "\n\n" + summary + "\n");
    }
}
