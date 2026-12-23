using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ProlinkUps.App.ViewModels;

namespace ProlinkUps.App.Views;

public partial class EventsPage : Page
{
    private readonly EventsViewModel _vm;

    public EventsPage(EventsViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += (_, _) => _vm.Refresh();
    }

    private void ExportEvents_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"prolink_ups_events_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                _vm.ExportCsv(dlg.FileName);
                System.Windows.MessageBox.Show("Events CSV exported successfully.", "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Failed to export CSV:\n{ex.Message}", "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void ClearEvents_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "Are you sure you want to permanently clear all recorded UPS events?",
            "Clear Event Log",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
            _vm.ClearAllCommand.Execute(null);
    }
}
