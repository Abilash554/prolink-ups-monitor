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
    [ObservableProperty] private bool _showInputVoltage = true;
    [ObservableProperty] private bool _showOutputVoltage = true;
    [ObservableProperty] private bool _showLoadPercent = true;
    [ObservableProperty] private bool _showEstimatedWatts = false;
    [ObservableProperty] private bool _showBatteryVoltage = true;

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
        _monitor.TelemetryUpdated += OnLiveTelemetry;
        _monitor.HistorySampleRecorded += () =>
        {
            if (SelectedRange != "Live")
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(LoadData);
        };
        LoadData();
    }

    partial void OnSelectedRangeChanged(string value) => LoadData();
    partial void OnShowInputVoltageChanged(bool value) => SeriesUpdated?.Invoke();
    partial void OnShowOutputVoltageChanged(bool value) => SeriesUpdated?.Invoke();
    partial void OnShowLoadPercentChanged(bool value) => SeriesUpdated?.Invoke();
    partial void OnShowEstimatedWattsChanged(bool value) => SeriesUpdated?.Invoke();
    partial void OnShowBatteryVoltageChanged(bool value) => SeriesUpdated?.Invoke();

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

        if (SelectedRange == "Live")
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(LoadData);
        }
    }

    [RelayCommand]
    public void LoadData()
    {
        IReadOnlyList<TelemetryRecord> rows;
        if (SelectedRange == "Live")
        {
            lock (_livePoints)
            {
                rows = _livePoints.ToArray();
            }
        }
        else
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
            rows = _database.QueryTelemetry(to - span, to, maxPoints: 2000);
        }

        CurrentSeries = rows;
        PointCount = rows.Count;

        if (rows.Count > 0)
        {
            InputStatsText = $"Min {rows.Min(r => r.InputVoltage):F1}V  |  Avg {rows.Average(r => r.InputVoltage):F1}V  |  Max {rows.Max(r => r.InputVoltage):F1}V";
            LoadStatsText = $"Min {rows.Min(r => r.LoadPercent)}% (~{rows.Min(r => r.EstimatedWatts):F0}W)  |  Avg {rows.Average(r => r.LoadPercent):F0}%  |  Max {rows.Max(r => r.LoadPercent)}% (~{rows.Max(r => r.EstimatedWatts):F0}W)";
            BatteryStatsText = $"Min {rows.Min(r => r.BatteryVoltage):F1}V  |  Avg {rows.Average(r => r.BatteryVoltage):F1}V  |  Max {rows.Max(r => r.BatteryVoltage):F1}V";
        }
        else
        {
            InputStatsText = "No samples recorded for range yet";
            LoadStatsText = "--";
            BatteryStatsText = "--";
        }

        SeriesUpdated?.Invoke();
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
            _ => TimeSpan.FromHours(24)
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
