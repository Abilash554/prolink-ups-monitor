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
            var allRows = _database.QueryTelemetry(from, to, maxPoints: 0);
            stats = ComputeStatsFromRows(allRows);
            rows = DownsampleRows(allRows, maxPoints: 2000);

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
                ? stats.MaxWattsTimestamp.Value.ToLocalTime().ToString(SelectedRange is "7d" or "24h" or "This Month" ? "MM-dd HH:mm" : "HH:mm:ss")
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
        var rangeLabel = SelectedRange switch
        {
            "Live" => "live session",
            "This Month" => DateTime.Now.ToString("MMMM yyyy"),
            _ => $"last {SelectedRange}"
        };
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

    public (DateTimeOffset From, DateTimeOffset To) GetSelectedUtcBounds() =>
        GetUtcBoundsForRange(SelectedRange, DateTimeOffset.Now);

    public static (DateTimeOffset From, DateTimeOffset To) GetUtcBoundsForRange(string range, DateTimeOffset localNow)
    {
        if (string.Equals(range, "This Month", StringComparison.OrdinalIgnoreCase))
            return HistoryDatabase.GetCurrentMonthUtcBounds(localNow);

        var toUtc = localNow.ToUniversalTime();
        var span = range switch
        {
            "1h" => TimeSpan.FromHours(1),
            "6h" => TimeSpan.FromHours(6),
            "24h" => TimeSpan.FromHours(24),
            "7d" => TimeSpan.FromDays(7),
            _ => TimeSpan.FromHours(1)
        };
        return (toUtc - span, toUtc);
    }

    private static IReadOnlyList<TelemetryRecord> DownsampleRows(IReadOnlyList<TelemetryRecord> raw, int maxPoints)
    {
        if (maxPoints <= 0 || raw.Count <= maxPoints)
            return raw;

        var result = new List<TelemetryRecord>(maxPoints);
        var bucketSize = (double)raw.Count / maxPoints;
        for (var i = 0; i < maxPoints; i++)
        {
            var start = (int)(i * bucketSize);
            var end = Math.Min(raw.Count, (int)((i + 1) * bucketSize));
            if (end <= start) end = start + 1;
            if (start >= raw.Count) break;

            var count = end - start;
            double sumIn = 0, sumOut = 0, sumLoad = 0, sumW = 0, sumFreq = 0, sumBv = 0, sumBp = 0, sumRt = 0, sumTemp = 0;
            int tempCount = 0;
            for (var j = start; j < end; j++)
            {
                var r = raw[j];
                sumIn += r.InputVoltage;
                sumOut += r.OutputVoltage;
                sumLoad += r.LoadPercent;
                sumW += r.EstimatedWatts;
                sumFreq += r.InputFrequency;
                sumBv += r.BatteryVoltage;
                sumBp += r.BatteryPercent;
                sumRt += r.EstimatedRuntimeMinutes;
                if (r.TemperatureCelsius.HasValue)
                {
                    sumTemp += r.TemperatureCelsius.Value;
                    tempCount++;
                }
            }

            var mid = raw[start + (count / 2)];
            result.Add(mid with
            {
                InputVoltage = Math.Round(sumIn / count, 1),
                OutputVoltage = Math.Round(sumOut / count, 1),
                LoadPercent = (int)Math.Round(sumLoad / count),
                EstimatedWatts = Math.Round(sumW / count, 1),
                InputFrequency = Math.Round(sumFreq / count, 2),
                BatteryVoltage = Math.Round(sumBv / count, 2),
                BatteryPercent = Math.Round(sumBp / count, 1),
                EstimatedRuntimeMinutes = Math.Round(sumRt / count, 1),
                TemperatureCelsius = tempCount > 0 ? Math.Round(sumTemp / tempCount, 1) : null
            });
        }
        return result;
    }

    public void ExportCsv(string filePath)
    {
        if (SelectedRange == "Live")
        {
            _database.ExportTelemetryCsv(filePath, CurrentSeries);
            return;
        }
        var (from, to) = GetSelectedUtcBounds();
        _database.ExportTelemetryCsv(filePath, from, to);
    }
}
