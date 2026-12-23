using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Loads and atomically persists <see cref="UpsSettings"/> in %LocalAppData%\ProlinkUpsMonitor\settings.json.
/// Backs up corrupted files and surfaces a recovery warning instead of silently overwriting defaults.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _lock = new();
    private readonly string _settingsPath;

    public UpsSettings Current { get; private set; }
    public string? LoadWarning { get; private set; }
    public string? CorruptBackupPath { get; private set; }

    public event Action<UpsSettings>? SettingsChanged;

    public SettingsService(string? customDirectory = null)
    {
        var dir = customDirectory ?? GetDefaultDataDirectory();
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = LoadInternal();
    }

    public static string GetDefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProlinkUpsMonitor");

    public void DismissLoadWarning() => LoadWarning = null;

    public UpsSettings Load()
    {
        lock (_lock)
        {
            Current = LoadInternal();
            return Current.Clone();
        }
    }

    public void Save(UpsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var copy = Sanitize(settings.Clone());

        lock (_lock)
        {
            var json = JsonSerializer.Serialize(copy, JsonOptions);
            var tempPath = _settingsPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsPath, overwrite: true);
            Current = copy;
        }

        SettingsChanged?.Invoke(copy);
    }

    public UpsSettings ResetToDefaults()
    {
        var defaults = new UpsSettings();
        Save(defaults);
        return defaults;
    }

    private UpsSettings LoadInternal()
    {
        LoadWarning = null;
        CorruptBackupPath = null;

        if (!File.Exists(_settingsPath))
            return new UpsSettings();

        try
        {
            var json = File.ReadAllText(_settingsPath);
            var parsed = JsonSerializer.Deserialize<UpsSettings>(json, JsonOptions);
            if (parsed == null)
            {
                BackupCorruptSettings("Settings file deserialized to null.");
                return new UpsSettings();
            }

            return Sanitize(parsed);
        }
        catch (Exception ex)
        {
            BackupCorruptSettings(ex.Message);
            return new UpsSettings();
        }
    }

    private void BackupCorruptSettings(string reason)
    {
        try
        {
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var backupPath = $"{_settingsPath}.corrupt.{stamp}.bak";
            File.Copy(_settingsPath, backupPath, overwrite: true);
            CorruptBackupPath = backupPath;
            LoadWarning =
                $"settings.json could not be read ({reason}). Default settings were loaded (Auto-Shutdown is OFF). " +
                $"A backup of the unreadable file was saved to '{Path.GetFileName(backupPath)}'.";
        }
        catch
        {
            LoadWarning =
                $"settings.json could not be read ({reason}). Default settings were loaded (Auto-Shutdown is OFF).";
        }
    }

    private static UpsSettings Sanitize(UpsSettings s)
    {
        s.ModelName = string.IsNullOrWhiteSpace(s.ModelName) ? "Prolink PRO1201SFCU" : s.ModelName.Trim();
        s.RatedVA = Math.Clamp(s.RatedVA, 100, 20000);
        s.RatedWatts = Math.Clamp(s.RatedWatts, 100, 20000);
        s.BatteryCount = Math.Clamp(s.BatteryCount, 1, 20);
        s.NominalBatteryVoltage = Math.Clamp(s.NominalBatteryVoltage, 12.0, 240.0);
        s.BatteryCapacityAh = Math.Clamp(s.BatteryCapacityAh, 1.0, 500.0);
        s.BatteryEmptyVoltage = Math.Clamp(s.BatteryEmptyVoltage, 9.0, 260.0);
        s.BatteryFullVoltage = Math.Clamp(s.BatteryFullVoltage, 11.0, 300.0);
        s.AcFloatFullVoltage = Math.Clamp(s.AcFloatFullVoltage, 12.0, 300.0);

        // Enforce strictly monotonic battery calibration voltages so BatteryPercent never collapses to 0%
        if (s.BatteryFullVoltage <= s.BatteryEmptyVoltage)
            s.BatteryFullVoltage = s.BatteryEmptyVoltage + 1.0;
        if (s.AcFloatFullVoltage < s.BatteryFullVoltage)
            s.AcFloatFullVoltage = s.BatteryFullVoltage;

        s.InverterEfficiency = Math.Clamp(s.InverterEfficiency, 0.50, 0.98);
        s.PeukertExponent = Math.Clamp(s.PeukertExponent, 1.00, 1.50);
        s.PollIntervalSeconds = Math.Clamp(s.PollIntervalSeconds, 1, 60);
        s.HistoryLogIntervalSeconds = Math.Clamp(s.HistoryLogIntervalSeconds, 5, 3600);
        s.RetentionDays = Math.Clamp(s.RetentionDays, 1, 365);

        s.OnBatteryMinutes = Math.Clamp(s.OnBatteryMinutes, 1, 180);
        s.BatteryPercentThreshold = Math.Clamp(s.BatteryPercentThreshold, 5, 95);
        s.UpsShutdownDelayMinutes = Math.Clamp(s.UpsShutdownDelayMinutes, 1, 10);
        s.CountdownWarningSeconds = Math.Clamp(s.CountdownWarningSeconds, 5, 300);
        s.PreShutdownScriptWaitSeconds = Math.Clamp(s.PreShutdownScriptWaitSeconds, 1, 120);
        return s;
    }
}
