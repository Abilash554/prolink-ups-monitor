using System.Windows;
using System.Windows.Controls;
using ProlinkUps.App.ViewModels;
using ProlinkUps.Core.Models;

namespace ProlinkUps.App.Views;

public partial class ControlsSchedulePage : Page
{
    private readonly ControlsScheduleViewModel _vm;

    public ControlsSchedulePage(ControlsScheduleViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
    }

    private async void TestUntilLow_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "Test Until Low (TL) switches the UPS onto battery until the battery reaches low-voltage cutoff.\n\nOnly run this if you are sure your battery is healthy. Continue?",
            "Confirm Deep Battery Test",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
            await _vm.StartTestUntilLowCommand.ExecuteAsync(null);
    }

    private async void ShutdownUps_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            $"Are you sure you want to command the UPS to turn off output power in {_vm.ShutdownOffMinutes:F1} minute(s)?\n\nAll devices plugged into the UPS will lose power.",
            "Confirm UPS Shutdown",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
            await _vm.ExecuteShutdownUpsAsync();
    }

    private async void ShutdownRestoreUps_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            $"Are you sure you want to turn off UPS output in {_vm.ShutdownOffMinutes:F1} min and restore after {_vm.RestoreDelayMinutes} min?",
            "Confirm UPS Shutdown & Reboot",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
            await _vm.ExecuteShutdownAndRestoreAsync();
    }

    private void ScheduleCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: ScheduledTaskItem item })
            _vm.ToggleScheduleEnabled(item);
    }
}
