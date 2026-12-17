using System.Globalization;
using Microsoft.Data.Sqlite;

namespace FiftyCal.Health;

/// <summary>One game session as the index keeps it (enough for trends; the full report stays in its json).</summary>
public sealed record SessionRow
{
    public string Id { get; init; } = "";
    public string Game { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public double DurationSeconds { get; init; }
    public double? AvgFps { get; init; }
    public double? Low1Fps { get; init; }
    public double? CpuTempAvg { get; init; }
    public double? CpuTempMax { get; init; }
    public double? GpuTempAvg { get; init; }
    public double? GpuTempMax { get; init; }
    public double? CpuPowerAvg { get; init; }
    public double? GpuPowerAvg { get; init; }
    public double? CpuClockAvg { get; init; }
    public double? GpuClockAvg { get; init; }
    public double? OnBatteryShare { get; init; }
    /// <summary>Windows power plan + power mode at the start ("Balanced · Best performance").</summary>
    public string? PowerPlan { get; init; }
    public string? EndReason { get; init; }
}

/// <summary>A hardware/driver event: WHEA, TDR, BSOD, unexpected shutdown, storage error.</summary>
public sealed record EventRow(DateTimeOffset Time, string Kind, string? Detail);

public sealed record StressRow
{
    public string Id { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public string Plan { get; init; } = "";
    public string Verdict { get; init; } = "";
    public double? CpuTempMax { get; init; }
    public double? GpuTempMax { get; init; }
    public double? CpuPowerAvg { get; init; }
    public double? GpuPowerAvg { get; init; }
    public long Errors { get; init; }
}

public sealed record DiskRow(DateTimeOffset Time, string Name, double? LifePercent, double? TempC);

/// <summary>
/// Local SQLite index of the history (one file, WAL off, small). Every table can be rebuilt from the report files,
/// so a damaged index is simply deleted and built again.
/// </summary>
public sealed class HistoryDb : IDisposable
{
    public const int SchemaVersion = 1;
    private readonly SqliteConnection _c;

    public string Path { get; }

    private HistoryDb(string path, SqliteConnection c)
    {
        Path = path;
        _c = c;
    }

    public static string DefaultPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "history.db");

    /// <summary>Opens (creates) the index; a file from another schema version or a damaged one is rebuilt.</summary>
    public static HistoryDb Open(string? path = null)
    {
        path ??= DefaultPath;
        if (path != ":memory:") Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        for (var attempt = 0; ; attempt++)
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            try
            {
                c.Open();
                var db = new HistoryDb(path, c);
                if (db.Scalar("PRAGMA user_version") is long v && v != SchemaVersion && v != 0) throw new InvalidDataException("old schema " + v);
                db.Migrate();
                return db;
            }
            catch (Exception e) when (attempt == 0 && path != ":memory:" && e is SqliteException or InvalidDataException)
            {
                c.Dispose();
                SqliteConnection.ClearAllPools();
                File.Delete(path);
            }
        }
    }

    private void Migrate()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS files(path TEXT PRIMARY KEY, mtime INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS sessions(id TEXT PRIMARY KEY, game TEXT NOT NULL, start INTEGER NOT NULL, duration REAL,
                avg_fps REAL, low1 REAL, cpu_temp_avg REAL, cpu_temp_max REAL, gpu_temp_avg REAL, gpu_temp_max REAL,
                cpu_power REAL, gpu_power REAL, cpu_clock REAL, gpu_clock REAL, battery REAL, power_plan TEXT, end_reason TEXT);
            CREATE INDEX IF NOT EXISTS sessions_start ON sessions(start);
            CREATE TABLE IF NOT EXISTS events(time INTEGER NOT NULL, kind TEXT NOT NULL, detail TEXT, PRIMARY KEY(time, kind, detail));
            CREATE TABLE IF NOT EXISTS stress(id TEXT PRIMARY KEY, start INTEGER NOT NULL, plan TEXT, verdict TEXT,
                cpu_temp_max REAL, gpu_temp_max REAL, cpu_power REAL, gpu_power REAL, errors INTEGER);
            CREATE TABLE IF NOT EXISTS disks(day INTEGER NOT NULL, name TEXT NOT NULL, life REAL, temp REAL, PRIMARY KEY(day, name));
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);
            """);
        Exec($"PRAGMA user_version = {SchemaVersion}");
    }

    // ---------- files ----------

    public bool IsIndexed(string path, DateTime mtimeUtc) =>
        Scalar("SELECT mtime FROM files WHERE path = $p", ("$p", path)) is long t && t == mtimeUtc.Ticks;

    public void MarkIndexed(string path, DateTime mtimeUtc) =>
        Exec("INSERT OR REPLACE INTO files(path, mtime) VALUES($p, $t)", ("$p", path), ("$t", mtimeUtc.Ticks));

    public string? Meta(string key) => Scalar("SELECT value FROM meta WHERE key = $k", ("$k", key)) as string;
    public void SetMeta(string key, string value) => Exec("INSERT OR REPLACE INTO meta(key, value) VALUES($k, $v)", ("$k", key), ("$v", value));

    // ---------- writes ----------

    public void Upsert(SessionRow s) => Exec("""
        INSERT OR REPLACE INTO sessions VALUES($id, $game, $start, $dur, $fps, $low, $cta, $ctm, $gta, $gtm, $cp, $gp, $cc, $gc, $bat, $plan, $end)
        """, ("$id", s.Id), ("$game", s.Game), ("$start", s.Start.ToUnixTimeSeconds()), ("$dur", s.DurationSeconds), ("$fps", s.AvgFps), ("$low", s.Low1Fps),
        ("$cta", s.CpuTempAvg), ("$ctm", s.CpuTempMax), ("$gta", s.GpuTempAvg), ("$gtm", s.GpuTempMax), ("$cp", s.CpuPowerAvg), ("$gp", s.GpuPowerAvg),
        ("$cc", s.CpuClockAvg), ("$gc", s.GpuClockAvg), ("$bat", s.OnBatteryShare), ("$plan", s.PowerPlan), ("$end", s.EndReason));

    public void Upsert(StressRow s) => Exec("INSERT OR REPLACE INTO stress VALUES($id, $start, $plan, $v, $ct, $gt, $cp, $gp, $err)",
        ("$id", s.Id), ("$start", s.Start.ToUnixTimeSeconds()), ("$plan", s.Plan), ("$v", s.Verdict), ("$ct", s.CpuTempMax), ("$gt", s.GpuTempMax),
        ("$cp", s.CpuPowerAvg), ("$gp", s.GpuPowerAvg), ("$err", s.Errors));

    public void Add(EventRow e) => Exec("INSERT OR IGNORE INTO events VALUES($t, $k, $d)",
        ("$t", e.Time.ToUnixTimeSeconds()), ("$k", e.Kind), ("$d", e.Detail ?? ""));

    /// <summary>One reading per disk per day (the latest wins).</summary>
    public void Add(DiskRow d) => Exec("INSERT OR REPLACE INTO disks VALUES($day, $n, $l, $t)",
        ("$day", d.Time.ToUnixTimeSeconds() / 86400), ("$n", d.Name), ("$l", d.LifePercent), ("$t", d.TempC));

    public void Transaction(Action body)
    {
        using var tx = _c.BeginTransaction();
        body();
        tx.Commit();
    }

    // ---------- reads ----------

    public List<SessionRow> Sessions(DateTimeOffset? since = null)
    {
        var list = new List<SessionRow>();
        using var cmd = Cmd("SELECT * FROM sessions WHERE start >= $s ORDER BY start", ("$s", (since ?? DateTimeOffset.MinValue.AddYears(2000)).ToUnixTimeSeconds()));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SessionRow
            {
                Id = r.GetString(0), Game = r.GetString(1), Start = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)), DurationSeconds = D(r, 3) ?? 0,
                AvgFps = D(r, 4), Low1Fps = D(r, 5), CpuTempAvg = D(r, 6), CpuTempMax = D(r, 7), GpuTempAvg = D(r, 8), GpuTempMax = D(r, 9),
                CpuPowerAvg = D(r, 10), GpuPowerAvg = D(r, 11), CpuClockAvg = D(r, 12), GpuClockAvg = D(r, 13), OnBatteryShare = D(r, 14),
                PowerPlan = r.IsDBNull(15) ? null : r.GetString(15), EndReason = r.IsDBNull(16) ? null : r.GetString(16),
            });
        return list;
    }

    public List<EventRow> Events(DateTimeOffset since)
    {
        var list = new List<EventRow>();
        using var cmd = Cmd("SELECT time, kind, detail FROM events WHERE time >= $s ORDER BY time", ("$s", since.ToUnixTimeSeconds()));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new EventRow(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)), r.GetString(1), r.IsDBNull(2) || r.GetString(2).Length == 0 ? null : r.GetString(2)));
        return list;
    }

    public List<StressRow> Stress()
    {
        var list = new List<StressRow>();
        using var cmd = Cmd("SELECT * FROM stress ORDER BY start");
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new StressRow
            {
                Id = r.GetString(0), Start = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)), Plan = r.IsDBNull(2) ? "" : r.GetString(2),
                Verdict = r.IsDBNull(3) ? "" : r.GetString(3), CpuTempMax = D(r, 4), GpuTempMax = D(r, 5), CpuPowerAvg = D(r, 6), GpuPowerAvg = D(r, 7),
                Errors = r.IsDBNull(8) ? 0 : r.GetInt64(8),
            });
        return list;
    }

    public List<DiskRow> Disks()
    {
        var list = new List<DiskRow>();
        using var cmd = Cmd("SELECT day, name, life, temp FROM disks ORDER BY day");
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new DiskRow(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0) * 86400), r.GetString(1), D(r, 2), D(r, 3)));
        return list;
    }

    // ---------- helpers ----------

    private static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

    private SqliteCommand Cmd(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    private void Exec(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Cmd(sql, args);
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Cmd(sql, args);
        return cmd.ExecuteScalar();
    }

    public void Dispose() => _c.Dispose();

    internal static string Inv(double v) => v.ToString(CultureInfo.InvariantCulture);
}
