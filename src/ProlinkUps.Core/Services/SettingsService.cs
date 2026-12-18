using System.Text.Json;
using System.Text.Json.Serialization;
using ProlinkUps.Core.Models;

namespace ProlinkUps.Core.Services;

/// <summary>
/// Loads and atomically persists <see cref="UpsSettings"/> in %LocalAppData%\ProlinkUpsMonitor\settings.json.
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
        var copy = settings.Clone();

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
        if (!File.Exists(_settingsPath))
            return new UpsSettings();

        try
        {
            var json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<UpsSettings>(json, JsonOptions) ?? new UpsSettings();
        }
        catch
        {
            return new UpsSettings();
        }
    }
}
