using System.Text.Json;
using FiftyCal.Core.Latency;
using FiftyCal.Sessions;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace FiftyCal.Agent;

/// <summary>
/// Driver latency check for the PC Health page (like LatencyMon): a kernel ETW session with DPC, ISR and image-load
/// events for N seconds; every DPC/ISR duration is attributed to the driver whose code it ran. Kernel tracing needs
/// admin rights, so Bullet Monitor asks the service over <see cref="DriverLatencyProtocol.PipeName"/>.
/// Only on request: nothing runs in the background.
/// </summary>
public sealed class DriverLatencyService(GameSessionRecorder sessions, ILogger<DriverLatencyService> logger) : BackgroundService
{
    private const string SessionName = "FiftyCal_DriverLatency";
    private readonly SemaphoreSlim _one = new(1, 1);
    private static readonly JsonSerializerOptions OneLine = new(DriverLatencyReport.Json) { WriteIndented = false };

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        await LocalPipe.ServeAsync(DriverLatencyProtocol.PipeName, line =>
        {
            var seconds = DriverLatencyProtocol.DefaultSeconds;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("seconds", out var s) && s.TryGetInt32(out var n)) seconds = Math.Clamp(n, 5, 60);
            }
            catch (JsonException) { }
            var report = Run(seconds, ct);
            return JsonSerializer.Serialize(report, OneLine);
        }, logger, ct);
    }

    internal DriverLatencyReport Run(int seconds, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new DriverLatencyReport { ErrorCode = "unsupported", Error = "Windows only" };
        if (!_one.Wait(0)) return new DriverLatencyReport { ErrorCode = "busy", Error = "A check is already running" };
        var start = DateTimeOffset.UtcNow;
        try
        {
            var agg = new DriverLatencyAggregator();
            long lost;
            using (var session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 64 })
            {
                session.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls
                                             | KernelTraceEventParser.Keywords.Interrupt
                                             | KernelTraceEventParser.Keywords.ImageLoad);
                var kernel = session.Source.Kernel;
                kernel.ImageDCStart += d => agg.AddImage(d.ImageBase, d.ImageSize, d.FileName);
                kernel.ImageLoad += d => agg.AddImage(d.ImageBase, d.ImageSize, d.FileName);
                kernel.PerfInfoDPC += d => agg.Add(d.Routine, d.ElapsedTimeMSec, isr: false);
                kernel.PerfInfoThreadedDPC += d => agg.Add(d.Routine, d.ElapsedTimeMSec, isr: false);
                kernel.PerfInfoTimerDPC += d => agg.Add(d.Routine, d.ElapsedTimeMSec, isr: false);
                kernel.PerfInfoISR += d => agg.Add(d.Routine, d.ElapsedTimeMSec, isr: true);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stop.CancelAfter(TimeSpan.FromSeconds(seconds));
                using var reg = stop.Token.Register(() => { try { session.Source.StopProcessing(); } catch (Exception) { } });
                session.Source.Process(); // blocks until StopProcessing
                lost = session.EventsLost;
            }
            var report = new DriverLatencyReport
            {
                Start = start, Seconds = Math.Round((DateTimeOffset.UtcNow - start).TotalSeconds, 1), Game = sessions.Current?.Game,
                EventsLost = lost, Drivers = agg.Rows().Take(40).ToList(),
            };
            Save(report);
            logger.LogInformation("Проверка задержек драйверов: максимум {Max} мс ({Driver}), {Verdict}",
                report.MaxMs, report.Drivers.FirstOrDefault()?.Driver, report.Verdict);
            return report;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException
                                       or IOException or DllNotFoundException)
        {
            logger.LogWarning("Проверка задержек драйверов не удалась: {Error}", e.Message);
            return new DriverLatencyReport { Start = start, ErrorCode = "failed", Error = e.Message };
        }
        finally { _one.Release(); }
    }

    private void Save(DriverLatencyReport report)
    {
        try
        {
            var dir = DriverLatencyProtocol.DefaultDirectory;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"latency-{report.Start.UtcDateTime:yyyyMMdd-HHmmss}.json"), JsonSerializer.Serialize(report, DriverLatencyReport.Json));
            foreach (var old in Directory.EnumerateFiles(dir, "latency-*.json").OrderByDescending(f => f, StringComparer.Ordinal).Skip(20)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { logger.LogWarning("Не сохранён отчёт о задержках: {Error}", e.Message); }
    }
}
