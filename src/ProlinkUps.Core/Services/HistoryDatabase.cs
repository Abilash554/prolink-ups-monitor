using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Local SQLite storage for telemetry history, UPS events, and scheduled tasks.
/// </summary>
public sealed class HistoryDatabase
{
    private readonly string _connectionString;
    private readonly object _dbLock = new();

    public string DatabasePath { get; }

    public HistoryDatabase(string? databasePath = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            var dir = SettingsService.GetDefaultDataDirectory();
            Directory.CreateDirectory(dir);
            DatabasePath = Path.Combine(dir, "ups_data.db");
        }
        else
        {
            var dir = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            DatabasePath = databasePath;
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS telemetry (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    input_v REAL NOT NULL,
                    output_v REAL NOT NULL,
                    load_pct INTEGER NOT NULL,
                    est_watts REAL NOT NULL,
                    freq_hz REAL NOT NULL,
                    batt_v REAL NOT NULL,
                    batt_pct REAL NOT NULL,
                    runtime_min REAL NOT NULL,
                    temp_c REAL NULL,
                    power_mode TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_telemetry_ts ON telemetry(timestamp_utc);

                CREATE TABLE IF NOT EXISTS events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    severity TEXT NOT NULL,
                    category TEXT NOT NULL,
                    title TEXT NOT NULL,
                    message TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_events_ts ON events(timestamp_utc);

                CREATE TABLE IF NOT EXISTS schedules (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    task_type TEXT NOT NULL,
                    is_enabled INTEGER NOT NULL,
                    recurrence TEXT NOT NULL,
                    day_of_week INTEGER NOT NULL,
                    scheduled_time TEXT NOT NULL,
                    scheduled_date TEXT NULL,
                    shutdown_minutes INTEGER NOT NULL,
                    restore_minutes INTEGER NOT NULL,
                    last_run_utc TEXT NULL
                );";
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public void InsertTelemetry(UpsTelemetry t)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO telemetry (
                    timestamp_utc, input_v, output_v, load_pct, est_watts,
                    freq_hz, batt_v, batt_pct, runtime_min, temp_c, power_mode
                ) VALUES (
                    $ts, $inV, $outV, $load, $watts,
                    $freq, $battV, $battPct, $runtime, $tempC, $mode
                );";
            cmd.Parameters.AddWithValue("$ts", t.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$inV", t.InputVoltage);
            cmd.Parameters.AddWithValue("$outV", t.OutputVoltage);
            cmd.Parameters.AddWithValue("$load", t.LoadPercent);
            cmd.Parameters.AddWithValue("$watts", t.EstimatedWatts);
            cmd.Parameters.AddWithValue("$freq", t.InputFrequency);
            cmd.Parameters.AddWithValue("$battV", t.BatteryVoltage);
            cmd.Parameters.AddWithValue("$battPct", t.BatteryPercent);
            cmd.Parameters.AddWithValue("$runtime", t.EstimatedRuntimeMinutes);
            cmd.Parameters.AddWithValue("$tempC", t.TemperatureCelsius.HasValue ? t.TemperatureCelsius.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$mode", t.PowerMode.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<TelemetryRecord> QueryTelemetry(DateTimeOffset fromUtc, DateTimeOffset toUtc, int maxPoints = 2000)
    {
        var raw = new List<TelemetryRecord>();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT id, timestamp_utc, input_v, output_v, load_pct, est_watts,
                       freq_hz, batt_v, batt_pct, runtime_min, temp_c, power_mode
                FROM telemetry
                WHERE timestamp_utc >= $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;";
            cmd.Parameters.AddWithValue("$from", fromUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$to", toUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                raw.Add(new TelemetryRecord
                {
                    Id = reader.GetInt64(0),
                    Timestamp = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                    InputVoltage = reader.GetDouble(2),
                    OutputVoltage = reader.GetDouble(3),
                    LoadPercent = reader.GetInt32(4),
                    EstimatedWatts = reader.GetDouble(5),
                    InputFrequency = reader.GetDouble(6),
                    BatteryVoltage = reader.GetDouble(7),
                    BatteryPercent = reader.GetDouble(8),
                    EstimatedRuntimeMinutes = reader.GetDouble(9),
                    TemperatureCelsius = reader.IsDBNull(10) ? null : reader.GetDouble(10),
                    PowerMode = reader.GetString(11)
                });
            }
        }

        if (maxPoints <= 0 || raw.Count <= maxPoints)
            return raw;

        // Uniform bucket averaging to keep charts fast on multi-day queries
        var result = new List<TelemetryRecord>(maxPoints);
        var bucketSize = (double)raw.Count / maxPoints;
        for (var i = 0; i < maxPoints; i++)
        {
            var start = (int)(i * bucketSize);
            var end = Math.Min(raw.Count, (int)((i + 1) * bucketSize));
            if (end <= start) end = start + 1;
            if (start >= raw.Count) break;

            var slice = raw.GetRange(start, end - start);
            var mid = slice[slice.Count / 2];
            var temps = slice.Where(r => r.TemperatureCelsius.HasValue).Select(r => r.TemperatureCelsius!.Value).ToList();

            result.Add(mid with
            {
                InputVoltage = Math.Round(slice.Average(r => r.InputVoltage), 1),
                OutputVoltage = Math.Round(slice.Average(r => r.OutputVoltage), 1),
                LoadPercent = (int)Math.Round(slice.Average(r => r.LoadPercent)),
                EstimatedWatts = Math.Round(slice.Average(r => r.EstimatedWatts), 1),
                InputFrequency = Math.Round(slice.Average(r => r.InputFrequency), 2),
                BatteryVoltage = Math.Round(slice.Average(r => r.BatteryVoltage), 2),
                BatteryPercent = Math.Round(slice.Average(r => r.BatteryPercent), 1),
                EstimatedRuntimeMinutes = Math.Round(slice.Average(r => r.EstimatedRuntimeMinutes), 1),
                TemperatureCelsius = temps.Count > 0 ? Math.Round(temps.Average(), 1) : null
            });
        }

        return result;
    }

    public long InsertEvent(UpsEvent evt)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO events (timestamp_utc, severity, category, title, message)
                VALUES ($ts, $sev, $cat, $title, $msg);
                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$ts", evt.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$sev", evt.Severity.ToString());
            cmd.Parameters.AddWithValue("$cat", evt.Category.ToString());
            cmd.Parameters.AddWithValue("$title", evt.Title);
            cmd.Parameters.AddWithValue("$msg", evt.Message);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    public IReadOnlyList<UpsEvent> QueryEvents(EventSeverity? severity = null, string? search = null, int limit = 500)
    {
        var list = new List<UpsEvent>();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();

            var sql = new StringBuilder(@"
                SELECT id, timestamp_utc, severity, category, title, message
                FROM events
                WHERE 1=1");

            if (severity.HasValue)
            {
                sql.Append(" AND severity = $sev");
                cmd.Parameters.AddWithValue("$sev", severity.Value.ToString());
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                sql.Append(" AND (title LIKE $q OR message LIKE $q OR category LIKE $q)");
                cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%");
            }

            sql.Append(" ORDER BY timestamp_utc DESC LIMIT $lim;");
            cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 10000));
            cmd.CommandText = sql.ToString();

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Enum.TryParse<EventSeverity>(reader.GetString(2), out var sev);
                Enum.TryParse<EventCategory>(reader.GetString(3), out var cat);
                list.Add(new UpsEvent
                {
                    Id = reader.GetInt64(0),
                    Timestamp = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                    Severity = sev,
                    Category = cat,
                    Title = reader.GetString(4),
                    Message = reader.GetString(5)
                });
            }
        }
        return list;
    }

    public EventStatsSummary GetEventStats()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    COUNT(*),
                    SUM(CASE WHEN title LIKE '%Utility Power Lost%' OR title LIKE '%On Battery%' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN title LIKE '%AVR Voltage Regulation Active%' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN title LIKE '%Battery Self-Test Completed%' THEN 1 ELSE 0 END),
                    SUM(CASE WHEN title LIKE '%Disconnected%' OR title LIKE '%Connection Lost%' THEN 1 ELSE 0 END)
                FROM events;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new EventStatsSummary(
                    reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                    reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                    reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    reader.IsDBNull(3) ? 0 : reader.GetInt32(3),
                    reader.IsDBNull(4) ? 0 : reader.GetInt32(4));
            }
            return new EventStatsSummary(0, 0, 0, 0, 0);
        }
    }

    /// <summary>
    /// Returns the UTC start and end bounds for the current local calendar month
    /// (from the 1st of the month at 00:00:00 local time through <paramref name="localNow"/>),
    /// excluding any samples from the previous calendar month even if within 30 days.
    /// </summary>
    public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) GetCurrentMonthUtcBounds(DateTimeOffset localNow)
    {
        var localDate = localNow.DateTime;
        var monthStartLocal = new DateTime(localDate.Year, localDate.Month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var offset = TimeZoneInfo.Local.GetUtcOffset(monthStartLocal);
        var monthStartUtc = new DateTimeOffset(monthStartLocal, offset).ToUniversalTime();
        return (monthStartUtc, localNow.ToUniversalTime());
    }

    public PowerConsumptionStats GetPowerStats(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var samples = QueryTelemetry(fromUtc, toUtc, maxPoints: 0);
        if (samples.Count == 0)
            return new PowerConsumptionStats(0, 0, null, 0, 0, 0);

        var avg = samples.Average(s => s.EstimatedWatts);
        var min = samples.Min(s => s.EstimatedWatts);
        var peakSample = samples.MaxBy(s => s.EstimatedWatts)!;

        // Time-weighted energy integration (cap gaps at 5 min so PC sleep/off doesn't count as constant draw)
        double wattHours = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            var dtHours = (samples[i].Timestamp - samples[i - 1].Timestamp).TotalHours;
            if (dtHours > 0 && dtHours <= (5.0 / 60.0))
            {
                var avgW = (samples[i].EstimatedWatts + samples[i - 1].EstimatedWatts) * 0.5;
                wattHours += avgW * dtHours;
            }
        }

        return new PowerConsumptionStats(
            Math.Round(avg, 1),
            Math.Round(peakSample.EstimatedWatts, 1),
            peakSample.Timestamp,
            Math.Round(min, 1),
            Math.Round(wattHours / 1000.0, 3),
            samples.Count);
    }

    public void ClearEvents()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM events;";
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ScheduledTaskItem> GetSchedules()
    {
        var items = new List<ScheduledTaskItem>();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT id, name, task_type, is_enabled, recurrence, day_of_week,
                       scheduled_time, scheduled_date, shutdown_minutes, restore_minutes, last_run_utc
                FROM schedules
                ORDER BY id ASC;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Enum.TryParse<ScheduledTaskType>(reader.GetString(2), out var taskType);
                Enum.TryParse<ScheduleRecurrence>(reader.GetString(4), out var recurrence);
                items.Add(new ScheduledTaskItem
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    TaskType = taskType,
                    IsEnabled = reader.GetInt32(3) != 0,
                    Recurrence = recurrence,
                    DayOfWeek = (DayOfWeek)reader.GetInt32(5),
                    ScheduledTime = TimeSpan.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                    ScheduledDate = reader.IsDBNull(7) ? null : DateTime.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                    ShutdownMinutes = reader.GetInt32(8),
                    RestoreMinutes = reader.GetInt32(9),
                    LastRunUtc = reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
                });
            }
        }
        return items;
    }

    public long UpsertSchedule(ScheduledTaskItem item)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            if (item.Id <= 0)
            {
                cmd.CommandText = @"
                    INSERT INTO schedules (
                        name, task_type, is_enabled, recurrence, day_of_week,
                        scheduled_time, scheduled_date, shutdown_minutes, restore_minutes, last_run_utc
                    ) VALUES (
                        $name, $type, $enabled, $rec, $dow,
                        $time, $date, $shutMin, $restMin, $lastRun
                    );
                    SELECT last_insert_rowid();";
            }
            else
            {
                cmd.CommandText = @"
                    UPDATE schedules SET
                        name = $name,
                        task_type = $type,
                        is_enabled = $enabled,
                        recurrence = $rec,
                        day_of_week = $dow,
                        scheduled_time = $time,
                        scheduled_date = $date,
                        shutdown_minutes = $shutMin,
                        restore_minutes = $restMin,
                        last_run_utc = $lastRun
                    WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", item.Id);
            }

            cmd.Parameters.AddWithValue("$name", item.Name);
            cmd.Parameters.AddWithValue("$type", item.TaskType.ToString());
            cmd.Parameters.AddWithValue("$enabled", item.IsEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$rec", item.Recurrence.ToString());
            cmd.Parameters.AddWithValue("$dow", (int)item.DayOfWeek);
            cmd.Parameters.AddWithValue("$time", item.ScheduledTime.ToString("c", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$date", item.ScheduledDate.HasValue ? item.ScheduledDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : DBNull.Value);
            cmd.Parameters.AddWithValue("$shutMin", item.ShutdownMinutes);
            cmd.Parameters.AddWithValue("$restMin", item.RestoreMinutes);
            cmd.Parameters.AddWithValue("$lastRun", item.LastRunUtc.HasValue ? item.LastRunUtc.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);

            if (item.Id <= 0)
            {
                item.Id = (long)(cmd.ExecuteScalar() ?? 0L);
            }
            else
            {
                cmd.ExecuteNonQuery();
            }

            return item.Id;
        }
    }

    public void DeleteSchedule(long id)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM schedules WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void PruneOldData(int retentionDays)
    {
        if (retentionDays <= 0)
            return;

        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                DELETE FROM telemetry WHERE timestamp_utc < $cutoff;
                DELETE FROM events WHERE timestamp_utc < $cutoff;";
            cmd.Parameters.AddWithValue("$cutoff", cutoff);
            cmd.ExecuteNonQuery();
        }
    }

    public void ExportTelemetryCsv(string filePath, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var rows = QueryTelemetry(fromUtc, toUtc, maxPoints: 0);
        ExportTelemetryCsv(filePath, rows);
    }

    public void ExportTelemetryCsv(string filePath, IReadOnlyList<TelemetryRecord> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("TimestampLocal,TimestampUtc,InputVoltageV,OutputVoltageV,LoadPercent,EstimatedWatts,FrequencyHz,BatteryVoltageV,BatteryPercent,EstimatedRuntimeMin,TemperatureC,PowerMode");
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                EscapeCsv(r.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                EscapeCsv(r.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
                r.InputVoltage.ToString("F1", CultureInfo.InvariantCulture),
                r.OutputVoltage.ToString("F1", CultureInfo.InvariantCulture),
                r.LoadPercent.ToString(CultureInfo.InvariantCulture),
                r.EstimatedWatts.ToString("F1", CultureInfo.InvariantCulture),
                r.InputFrequency.ToString("F2", CultureInfo.InvariantCulture),
                r.BatteryVoltage.ToString("F2", CultureInfo.InvariantCulture),
                r.BatteryPercent.ToString("F1", CultureInfo.InvariantCulture),
                r.EstimatedRuntimeMinutes.ToString("F1", CultureInfo.InvariantCulture),
                r.TemperatureCelsius?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                EscapeCsv(r.PowerMode)));
        }
        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
    }

    public void ExportEventsCsv(string filePath)
    {
        var rows = QueryEvents(limit: 10000);
        var sb = new StringBuilder();
        sb.AppendLine("TimestampLocal,TimestampUtc,Severity,Category,Title,Message");
        foreach (var e in rows)
        {
            sb.AppendLine(string.Join(",",
                EscapeCsv(e.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                EscapeCsv(e.Timestamp.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
                EscapeCsv(e.Severity.ToString()),
                EscapeCsv(e.Category.ToString()),
                EscapeCsv(e.Title),
                EscapeCsv(e.Message)));
        }
        File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
