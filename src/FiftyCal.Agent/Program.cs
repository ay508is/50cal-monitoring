using FiftyCal.Agent;
using FiftyCal.BlackBox;
using FiftyCal.Core;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Logging;
using FiftyCal.Core.Options;
using FiftyCal.Core.Update;
using FiftyCal.Fps;
using FiftyCal.Fps.PresentMon;
using FiftyCal.Sensors;
using FiftyCal.Sessions;
using Microsoft.Extensions.Options;

// Русские строки в логе: без этого при перенаправлении stdout в файл консоль Windows отдаёт их в OEM 866.
// У службы Windows консоли нет, и установка кодировки бросает IOException ("The handle is invalid"),
// из-за чего служба падала сразу при старте. Поэтому только для консольного запуска и без падения.
if (!Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    try { Console.OutputEncoding = System.Text.Encoding.UTF8; }
    catch (IOException) { }
}

// Разбор уже существующих дампов BSOD без запуска мониторинга: FiftyCal.Agent.exe --analyze-dumps [файл или папка]
var dumpArg = Array.IndexOf(args, FiftyCal.BlackBox.Reporting.DumpCommand.Switch);
if (dumpArg >= 0)
{
    var target = dumpArg + 1 < args.Length ? args[dumpArg + 1] : null;
    Console.WriteLine(FiftyCal.BlackBox.Reporting.DumpCommand.Run(target));
    return;
}

var builder = Host.CreateApplicationBuilder(args);

// Если процесс запущен диспетчером служб, работаем как Windows Service; иначе как обычная консоль.
builder.Services.AddWindowsService(o => o.ServiceName = "FiftyCal Monitor");

builder.Services.Configure<MonitoringOptions>(builder.Configuration.GetSection(MonitoringOptions.SectionName));

builder.Services.AddSingleton<ISensorSource>(sp =>
{
    var options = sp.GetRequiredService<IOptions<MonitoringOptions>>().Value;
    return options.SensorSource.Equals("Fake", StringComparison.OrdinalIgnoreCase)
        ? new FakeSensorSource()
        : ActivatorUtilities.CreateInstance<LibreHardwareSensorSource>(sp);
});

builder.Services.AddSingleton(sp => new JsonlMetricWriter(
    sp.GetRequiredService<IOptions<MonitoringOptions>>().Value,
    sp.GetRequiredService<ILogger<JsonlMetricWriter>>()));
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<JsonlMetricWriter>());

// Чёрный ящик: держит последние минуты метрик и пишет отчёт о сбое (BSOD, отключение питания, падение игры, TDR).
builder.Services.Configure<BlackBoxOptions>(builder.Configuration.GetSection(BlackBoxOptions.SectionName));
// В отчёт о сбое идут предупреждения и игровая сессия: читаем их из тех же папок, куда их пишут эти функции.
builder.Services.AddOptions<BlackBoxOptions>().PostConfigure<IOptions<MonitoringOptions>, IOptions<SessionOptions>>((bb, mon, ses) =>
{
    if (!builder.Configuration.GetSection(BlackBoxOptions.SectionName).GetSection(nameof(BlackBoxOptions.AlertsDirectory)).Exists())
        bb.AlertsDirectory = mon.Value.ResolvedLogDirectory;
    if (!builder.Configuration.GetSection(BlackBoxOptions.SectionName).GetSection(nameof(BlackBoxOptions.SessionDirectories)).Exists())
        bb.SessionDirectories = [ses.Value.ResolvedDataDirectory, ses.Value.ResolvedFallbackDataDirectory];
});
builder.Services.AddSingleton(sp => BlackBoxRecorder.Create(
    sp.GetRequiredService<IOptions<BlackBoxOptions>>().Value,
    sp.GetRequiredService<ILogger<BlackBoxRecorder>>()));
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<BlackBoxRecorder>());

// FPS игры через PresentMon (ETW, без инъекций): попадает в каждый снимок (лог метрик, чёрный ящик) и в оверлей (IFrameStatsSource).
builder.Services.Configure<FpsOptions>(builder.Configuration.GetSection(FpsOptions.SectionName));
builder.Services.AddSingleton(sp => new FrameTracker(sp.GetRequiredService<IOptions<FpsOptions>>().Value));
builder.Services.AddSingleton<IFrameStatsSource>(sp => sp.GetRequiredService<FrameTracker>());
builder.Services.AddSingleton<IReadingContributor>(sp => sp.GetRequiredService<FrameTracker>());
builder.Services.AddHostedService<PresentMonRunner>();

// Активность программ раз в секунду (CPU, GPU, диск, память, жёсткие ошибки страниц): причины рывков в игре и фоновые программы.
builder.Services.AddSingleton<FiftyCal.Core.Processes.ProcessActivityMonitor>();
builder.Services.AddSingleton<FiftyCal.Core.Processes.IProcessActivitySource>(sp => sp.GetRequiredService<FiftyCal.Core.Processes.ProcessActivityMonitor>());
builder.Services.AddSingleton<IReadingContributor>(sp => sp.GetRequiredService<FiftyCal.Core.Processes.ProcessActivityMonitor>());

// Сеть во время игры: пинг до роутера, провайдера и сервера игры, трафик по программам (ETW).
builder.Services.Configure<FiftyCal.Core.Network.NetworkOptions>(builder.Configuration.GetSection(FiftyCal.Core.Network.NetworkOptions.SectionName));
builder.Services.AddSingleton<NetworkQualityService>();
builder.Services.AddSingleton<FiftyCal.Core.Network.INetworkQualitySource>(sp => sp.GetRequiredService<NetworkQualityService>());
builder.Services.AddSingleton<IReadingContributor>(sp => sp.GetRequiredService<NetworkQualityService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkQualityService>());

// Что изменилось в системе (сборка Windows, драйвер GPU, BIOS, план питания, мониторы): история для отчётов о сбоях и сессий.
builder.Services.AddSingleton<InventoryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InventoryService>());

// Предупреждения до сбоя: системные события (WHEA, TDR, диск) для live-канала и лог alerts-*.jsonl.
builder.Services.AddSingleton<SystemEventFeed>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SystemEventFeed>());
builder.Services.AddSingleton<AlertLogService>();
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<AlertLogService>());

// Отчёт на каждый запуск игры: средний FPS, 1% low, статтеры, пики температур, сравнение с прошлыми запусками.
builder.Services.Configure<SessionOptions>(builder.Configuration.GetSection(SessionOptions.SectionName));
// Страница «Игры»: профили драйвера NVIDIA (запись только через службу, у неё есть права администратора)
// и настройки графики игры в отчёте каждой сессии.
builder.Services.AddSingleton<GameTuningService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<GameTuningService>());
builder.Services.AddSingleton(sp => new GameSessionRecorder(
    sp.GetRequiredService<IOptions<SessionOptions>>().Value,
    sp.GetRequiredService<ILogger<GameSessionRecorder>>())
{
    GraphicsProvider = sp.GetRequiredService<GameTuningService>().ReadGraphics,
    Processes = sp.GetRequiredService<FiftyCal.Core.Processes.IProcessActivitySource>(),
    Network = sp.GetRequiredService<FiftyCal.Core.Network.INetworkQualitySource>(),
    InventoryProvider = sp.GetRequiredService<InventoryService>().ReadNow,
    GameVersionProvider = InventoryService.GameVersion,
});
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<GameSessionRecorder>());
builder.Services.AddHostedService<GameSessionService>();
// A/B-замер по горячей клавише оверлея (Ctrl+Shift+B): 60 с кадров игры + её настройки → сравнение на странице «Игры».
builder.Services.AddHostedService<BenchmarkService>();
// Проверка задержек драйверов (DPC/ISR через ETW) по кнопке на странице «Здоровье ПК».
builder.Services.AddHostedService<DriverLatencyService>();

// Live-канал для оверлея (FiftyCal.Overlay): named pipe, пишет только когда оверлей подключён.
builder.Services.AddSingleton<LiveFeedService>();
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<LiveFeedService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<LiveFeedService>());

// Автообновление через GitHub Releases: проверка подписи, тихая установка, когда нет игры, команды от Bullet Monitor.
builder.Services.Configure<UpdateOptions>(builder.Configuration.GetSection(UpdateOptions.SectionName));
builder.Services.AddHostedService<UpdateService>();

// BlackBoxService регистрируется раньше MonitoringWorker: сначала разбор прошлой сессии, потом запись метрик.
builder.Services.AddHostedService<BlackBoxService>();
builder.Services.AddHostedService<MonitoringWorker>();

builder.Build().Run();
