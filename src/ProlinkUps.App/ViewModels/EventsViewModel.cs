using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProlinkUps.Core.Models;
using ProlinkUps.Core.Services;

namespace ProlinkUps.App.ViewModels;

public sealed partial class EventsViewModel : ObservableObject
{
    private readonly HistoryDatabase _database;
    private readonly UpsMonitorService _monitor;

    [ObservableProperty] private string _selectedSeverityFilter = "All";
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private int _totalEvents;
    [ObservableProperty] private int _powerOutages;
    [ObservableProperty] private int _avrActivations;
    [ObservableProperty] private int _selfTests;
    [ObservableProperty] private int _commDrops;

    public ObservableCollection<UpsEvent> Events { get; } = [];
    public IReadOnlyList<string> SeverityFilters { get; } = ["All", "Info", "Warning", "Critical"];

    public EventsViewModel(HistoryDatabase database, UpsMonitorService monitor)
    {
        _database = database;
        _monitor = monitor;
        _monitor.EventRecorded += _ => Dispatch(Refresh);
        Refresh();
    }

    partial void OnSelectedSeverityFilterChanged(string value) => Refresh();
    partial void OnSearchTextChanged(string value) => Refresh();

    [RelayCommand]
    public void Refresh()
    {
        EventSeverity? sev = SelectedSeverityFilter switch
        {
            "Info" => EventSeverity.Info,
            "Warning" => EventSeverity.Warning,
            "Critical" => EventSeverity.Critical,
            _ => null
        };

        var items = _database.QueryEvents(sev, SearchText, limit: 500);
        Events.Clear();
        foreach (var e in items)
            Events.Add(e);

        var stats = _database.GetEventStats();
        TotalEvents = stats.TotalEvents;
        PowerOutages = stats.PowerOutages;
        AvrActivations = stats.AvrActivations;
        SelfTests = stats.SelfTests;
        CommDrops = stats.CommDrops;
    }

    [RelayCommand]
    private void ClearAll()
    {
        _database.ClearEvents();
        Refresh();
    }

    public void ExportCsv(string filePath) => _database.ExportEventsCsv(filePath);

    private static void Dispatch(Action action)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess())
            action();
        else
            d.BeginInvoke(action);
    }
}
