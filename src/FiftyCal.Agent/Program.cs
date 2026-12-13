using FiftyCal.Agent;
using FiftyCal.BlackBox;
using FiftyCal.Core;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Logging;
using FiftyCal.Core.Options;
using FiftyCal.Sensors;
using Microsoft.Extensions.Options;

// Русские строки в логе: без этого при перенаправлении stdout в файл консоль Windows отдаёт их в OEM 866.
// У службы Windows консоли нет, и установка кодировки бросает IOException ("The handle is invalid"),
// из-за чего служба падала сразу при старте. Поэтому только для консольного запуска и без падения.
if (!Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
{
    try { Console.OutputEncoding = System.Text.Encoding.UTF8; }
    catch (IOException) { }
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
builder.Services.AddSingleton(sp => BlackBoxRecorder.Create(
    sp.GetRequiredService<IOptions<BlackBoxOptions>>().Value,
    sp.GetRequiredService<ILogger<BlackBoxRecorder>>()));
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<BlackBoxRecorder>());

// Live-канал для оверлея (FiftyCal.Overlay): named pipe, пишет только когда оверлей подключён.
builder.Services.AddSingleton<LiveFeedService>();
builder.Services.AddSingleton<IMetricSink>(sp => sp.GetRequiredService<LiveFeedService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<LiveFeedService>());

// BlackBoxService регистрируется раньше MonitoringWorker: сначала разбор прошлой сессии, потом запись метрик.
builder.Services.AddHostedService<BlackBoxService>();
builder.Services.AddHostedService<MonitoringWorker>();

builder.Build().Run();
