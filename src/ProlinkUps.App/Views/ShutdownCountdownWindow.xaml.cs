using System.Windows;
using ProlinkUps.Core.Services;
using Wpf.Ui.Controls;

namespace ProlinkUps.App.Views;

public partial class ShutdownCountdownWindow : FluentWindow
{
    private readonly AutoShutdownService _autoShutdown;

    public ShutdownCountdownWindow(AutoShutdownService autoShutdown, ShutdownCountdownState initialState)
    {
        InitializeComponent();
        _autoShutdown = autoShutdown;
        UpdateState(initialState);
    }

    public void UpdateState(ShutdownCountdownState state)
    {
        HeaderText.Text = $"Scheduled System {state.Action}";
        DryRunBadge.Visibility = state.IsDryRun ? Visibility.Visible : Visibility.Collapsed;
        CountdownText.Text = $"{state.RemainingSeconds} s";
        ReasonText.Text = state.Reason;
    }

    private void Postpone_Click(object sender, RoutedEventArgs e)
    {
        _autoShutdown.PostponeCountdown(5);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _autoShutdown.CancelCountdown();
        Close();
    }
}
