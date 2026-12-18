using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class ChartsHistoryViewModel : ObservableObject
{
    private readonly HistoryDatabase _database;
    private readonly UpsMonitorService _monitor;
    private readonly List<TelemetryRecord> _livePoints = [];

    [ObservableProperty] private string _selectedRange = "1h";

    // Top Power Consumption Summary Banner & KPI Cards
    [ObservableProperty] private string _powerSummaryMessage = "Collecting live power consumption data...";
    [ObservableProperty] private double _currentWatts;
    [ObservableProperty] private double _currentInputWatts;
    [ObservableProperty] private int _currentLoadPercent;
    [ObservableProperty] private double _averageWatts;
    [ObservableProperty] private double _maxWatts;
    [ObservableProperty] private string _maxWattsTimeText = "--";
    [ObservableProperty] private double _minWatts;
    [ObservableProperty] private double _estimatedKwh;

    // Individual Card Sub-Stats
    [ObservableProperty] private string _inputStatsText = "--";
    [ObservableProperty] private string _loadStatsText = "--";
    [ObservableProperty] private string _batteryStatsText = "--";
    [ObservableProperty] private int _pointCount;

    public IReadOnlyList<TelemetryRecord> CurrentSeries { get; private set; } = [];

    public event Action? SeriesUpdated;

    public ChartsHistoryViewModel(HistoryDatabase database, UpsMonitorService monitor)
    {
        _database = database;
        _monitor = monitor;

        if (_monitor.LatestTelemetry is { } latest)
            UpdateCurrentReadings(latest);

        _monitor.TelemetryUpdated += OnLiveTelemetry;
        _monitor.HistorySampleRecorded += () =>
        {
            if (SelectedRange != "Live")
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(LoadData);
        };

        LoadData();
    }

    partial void OnSelectedRangeChanged(string value) => LoadData();

    private void UpdateCurrentReadings(UpsTelemetry t)
    {
        CurrentWatts = t.EstimatedWatts;
        CurrentInputWatts = t.EstimatedInputWatts;
        CurrentLoadPercent = t.LoadPercent;
    }

    private void OnLiveTelemetry(UpsTelemetry t)
    {
        lock (_livePoints)
        {
            _livePoints.Add(new TelemetryRecord
            {
                Timestamp = t.Timestamp,
                InputVoltage = t.InputVoltage,
                OutputVoltage = t.OutputVoltage,
                LoadPercent = t.LoadPercent,
                EstimatedWatts = t.EstimatedWatts,
                InputFrequency = t.InputFrequency,
                BatteryVoltage = t.BatteryVoltage,
                BatteryPercent = t.BatteryPercent,
                EstimatedRuntimeMinutes = t.EstimatedRuntimeMinutes,
                TemperatureCelsius = t.TemperatureCelsius,
                PowerMode = t.PowerMode.ToString()
            });
            while (_livePoints.Count > 500)
                _livePoints.RemoveAt(0);
        }

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            UpdateCurrentReadings(t);
            if (SelectedRange == "Live")
            {
                LoadData();
            }
            else
            {
                // Keep the top banner's current draw and peak live even between 30s DB writes
                if (t.EstimatedWatts > MaxWatts)
                {
                    MaxWatts = t.EstimatedWatts;
                    MaxWattsTimeText = t.Timestamp.ToLocalTime().ToString("HH:mm:ss");
                }
                RefreshSummaryMessage();
            }
        });
    }

    [RelayCommand]
    public void LoadData()
    {
        IReadOnlyList<TelemetryRecord> rows;
        PowerConsumptionStats stats;

        if (SelectedRange == "Live")
        {
            lock (_livePoints)
            {
                rows = _livePoints.ToArray();
            }
            stats = ComputeStatsFromRows(rows);
        }
        else
        {
            var (from, to) = GetSelectedUtcBounds();
            rows = _database.QueryTelemetry(from, to, maxPoints: 2000);
            stats = _database.GetPowerStats(from, to);

            // If SQLite doesn't have samples yet, fall back cleanly to live buffer so user sees instant charts
            if (rows.Count == 0)
            {
                lock (_livePoints)
                {
                    if (_livePoints.Count > 0)
                    {
                        rows = _livePoints.ToArray();
                        stats = ComputeStatsFromRows(rows);
                    }
                }
            }
        }

        CurrentSeries = rows;
        PointCount = rows.Count;

        if (_monitor.LatestTelemetry is { } latest)
            UpdateCurrentReadings(latest);
        else if (rows.Count > 0)
        {
            var last = rows[^1];
            CurrentWatts = last.EstimatedWatts;
            CurrentLoadPercent = last.LoadPercent;
        }

        if (rows.Count > 0)
        {
            AverageWatts = stats.AverageWatts;
            MaxWatts = Math.Max(stats.MaxWatts, CurrentWatts);
            MinWatts = stats.MinWatts;
            EstimatedKwh = stats.EstimatedKwh;
            MaxWattsTimeText = stats.MaxWattsTimestamp.HasValue
                ? stats.MaxWattsTimestamp.Value.ToLocalTime().ToString(SelectedRange is "7d" or "24h" ? "MM-dd HH:mm" : "HH:mm:ss")
                : "--";

            InputStatsText = $"Min {rows.Min(r => r.InputVoltage):F1}V  •  Avg {rows.Average(r => r.InputVoltage):F1}V  •  Max {rows.Max(r => r.InputVoltage):F1}V";
            LoadStatsText = $"Min {rows.Min(r => r.LoadPercent)}%  •  Avg {rows.Average(r => r.LoadPercent):F0}%  •  Max {rows.Max(r => r.LoadPercent)}%";
            BatteryStatsText = $"Min {rows.Min(r => r.BatteryVoltage):F1}V  •  Avg {rows.Average(r => r.BatteryVoltage):F1}V  •  Max {rows.Max(r => r.BatteryVoltage):F1}V";
        }
        else
        {
            AverageWatts = CurrentWatts;
            MaxWatts = CurrentWatts;
            MinWatts = CurrentWatts;
            EstimatedKwh = 0;
            MaxWattsTimeText = "--";
            InputStatsText = "Waiting for samples...";
            LoadStatsText = "Waiting for samples...";
            BatteryStatsText = "Waiting for samples...";
        }

        RefreshSummaryMessage();
        SeriesUpdated?.Invoke();
    }

    private void RefreshSummaryMessage()
    {
        var rangeLabel = SelectedRange == "Live" ? "live session" : $"last {SelectedRange}";
        if (PointCount == 0 && CurrentWatts <= 0)
        {
            PowerSummaryMessage = "Waiting for UPS telemetry to compute power consumption...";
            return;
        }

        var peakClause = MaxWattsTimeText != "--" ? $"Peak: {MaxWatts:F0} W (at {MaxWattsTimeText})" : $"Peak: {MaxWatts:F0} W";
        PowerSummaryMessage =
            $"Current draw is ~{CurrentWatts:F0} W ({CurrentLoadPercent}% load, ~{CurrentInputWatts:F0} W AC wall)  •  " +
            $"Average ({rangeLabel}): {AverageWatts:F0} W  •  {peakClause}  •  Est. energy: {EstimatedKwh:F3} kWh";
    }

    private static PowerConsumptionStats ComputeStatsFromRows(IReadOnlyList<TelemetryRecord> samples)
    {
        if (samples.Count == 0)
            return new PowerConsumptionStats(0, 0, null, 0, 0, 0);

        var avg = samples.Average(s => s.EstimatedWatts);
        var min = samples.Min(s => s.EstimatedWatts);
        var peak = samples.MaxBy(s => s.EstimatedWatts)!;

        double wattHours = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            var dtHours = (samples[i].Timestamp - samples[i - 1].Timestamp).TotalHours;
            if (dtHours > 0 && dtHours <= (5.0 / 60.0))
                wattHours += ((samples[i].EstimatedWatts + samples[i - 1].EstimatedWatts) * 0.5) * dtHours;
        }

        return new PowerConsumptionStats(
            Math.Round(avg, 1),
            Math.Round(peak.EstimatedWatts, 1),
            peak.Timestamp,
            Math.Round(min, 1),
            Math.Round(wattHours / 1000.0, 3),
            samples.Count);
    }

    public (DateTimeOffset From, DateTimeOffset To) GetSelectedUtcBounds()
    {
        var span = SelectedRange switch
        {
            "15m" => TimeSpan.FromMinutes(15),
            "1h" => TimeSpan.FromHours(1),
            "6h" => TimeSpan.FromHours(6),
            "24h" => TimeSpan.FromHours(24),
            "7d" => TimeSpan.FromDays(7),
            _ => TimeSpan.FromHours(1)
        };
        var to = DateTimeOffset.UtcNow;
        return (to - span, to);
    }

    public void ExportCsv(string filePath)
    {
        var (from, to) = GetSelectedUtcBounds();
        _database.ExportTelemetryCsv(filePath, from, to);
    }
}
