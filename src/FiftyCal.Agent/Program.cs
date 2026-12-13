using FiftyCal.Agent;
using FiftyCal.Core;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Logging;
using FiftyCal.Core.Options;
using FiftyCal.Sensors;
using Microsoft.Extensions.Options;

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
// Сюда позже добавятся другие получатели: чёрный ящик, оверлей.

builder.Services.AddHostedService<MonitoringWorker>();

builder.Build().Run();
