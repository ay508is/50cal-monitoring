using System.Diagnostics;
using System.Text.Json;
using FiftyCal.Core.Games;
using FiftyCal.Fps;
using FiftyCal.Games.Driver;
using FiftyCal.Games.Library;
using FiftyCal.Games.Settings;

namespace FiftyCal.Agent;

/// <summary>
/// Профили драйвера NVIDIA для страницы «Игры»: Bullet Monitor работает без прав администратора, а NVAPI сохраняет
/// профили только с ними, поэтому чтение/запись/откат идут через службу по каналу <see cref="TuningProtocol.PipeName"/>.
/// Принимаются только настройки и значения из <see cref="DriverSettingCatalog"/>; каждое изменение пишется в журнал
/// %ProgramData%\FiftyCal\tuning\journal.json со старым значением, по нему работает «Вернуть как было».
/// Ещё служба даёт отчётам игровых сессий настройки графики игры на момент старта (<see cref="ReadGraphics"/>).
/// </summary>
public sealed class GameTuningService(ILogger<GameTuningService> logger) : BackgroundService
{
    private readonly TuningHandler _handler = new(new DriverTuner(new TuningJournal()), NvidiaDriverStore.Open);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        if (!NvidiaDriverStore.IsAvailable(out var reason))
            logger.LogInformation("Профили драйвера NVIDIA недоступны: {Reason}", reason);
        await LocalPipe.ServeAsync(TuningProtocol.PipeName, line => JsonSerializer.Serialize(Handle(line), TuningProtocol.Json), logger, ct);
    }

    private TuningResponse Handle(string line)
    {
        TuningRequest? request;
        try { request = JsonSerializer.Deserialize<TuningRequest>(line, TuningProtocol.Json); }
        catch (JsonException e) { return new TuningResponse { ErrorCode = "invalid", Error = e.Message }; }
        if (request is null) return new TuningResponse { ErrorCode = "invalid", Error = "empty request" };
        var response = _handler.Handle(request);
        if (request.Op != TuningProtocol.Read)
        {
            if (response.Ok)
                logger.LogInformation("Профиль драйвера {Exe} ({Op}): изменено настроек {Count}, профиль {Profile}",
                    Path.GetFileName(request.Exe), request.Op, response.Changed, response.State?.ProfileName);
            else
                logger.LogWarning("Профиль драйвера {Exe} ({Op}) не изменён: {Error}", Path.GetFileName(request.Exe), request.Op, response.Error);
        }
        return response;
    }

    /// <summary>
    /// Graphics settings of a running game by process name ("Game.exe"): its config file in the logged-on users' profiles
    /// and the NVIDIA driver profile. For session reports; never throws.
    /// </summary>
    public GameGraphics? ReadGraphics(string processName)
    {
        var exe = ExePath(processName);
        if (exe is null) return new GameGraphics { Notes = ["Game exe path not found (the game already exited)"] };
        var registry = Registries.System;
        GameGraphics g;
        try
        {
            var users = UserProfile.LoggedOn(registry);
            g = GraphicsSettingsReader.Read(exe, EngineDetector.Detect(exe), users, registry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            g = new GameGraphics { Notes = ["Game config not read: " + e.Message] };
        }

        var driver = _handler.Handle(new TuningRequest { Op = TuningProtocol.Read, Exe = exe });
        if (driver is { Ok: true, State: { } state })
        {
            var (profile, settings) = DriverTuner.Describe(state);
            g = g with { DriverProfile = profile, DriverSettings = settings, TunedAt = state.LastChange };
        }
        else if (driver.ErrorCode != "no-nvidia")
        {
            g = g with { Notes = [.. g.Notes, "NVIDIA driver profile not read: " + driver.Error] };
        }
        return g;
    }

    internal static string? ExePath(string processName)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(processName)))
            {
                using (p)
                    if (GameClassifier.ImagePath(p.Id) is { } path) return path;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return null;
    }
}
