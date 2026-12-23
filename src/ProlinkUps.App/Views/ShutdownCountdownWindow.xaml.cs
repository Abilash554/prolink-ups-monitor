using System.ComponentModel;
using System.Windows;
using ProlinkUps.Core.Services;
using Wpf.Ui.Controls;

namespace ProlinkUps.App.Views;

public partial class ShutdownCountdownWindow : FluentWindow
{
    private readonly AutoShutdownService _autoShutdown;
    private bool _closedByService;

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
        CountdownText.Text = $"{state.RemainingSeconds}s";
        ReasonText.Text = state.Reason;
    }

    public void CloseFromService()
    {
        _closedByService = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closedByService && _autoShutdown.IsCountdownActive)
        {
            _closedByService = true;
            _autoShutdown.CancelCountdown("Warning window closed by user.");
        }
        base.OnClosing(e);
    }

    private void Postpone_Click(object sender, RoutedEventArgs e)
    {
        _closedByService = true;
        _autoShutdown.PostponeCountdown(5);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _closedByService = true;
        _autoShutdown.CancelCountdown();
        Close();
    }
}
