using System.ComponentModel;
using System.Windows;
using ProlinkUps.App.ViewModels;
using ProlinkUps.App.Views;
using ProlinkUps.Core.Services;
using Wpf.Ui.Controls;

namespace ProlinkUps.App;

public partial class MainWindow : FluentWindow
{
    private readonly SettingsService _settings;

    public bool AllowClose { get; set; }

    public MainWindow(
        MainWindowViewModel vm,
        IServiceProvider serviceProvider,
        SettingsService settings)
    {
        InitializeComponent();
        _settings = settings;
        DataContext = vm;

        RootNavigation.SetServiceProvider(serviceProvider);
        Loaded += (_, _) =>
        {
            RootNavigation.Navigate(typeof(DashboardPage));
            vm.RefreshViewPowerConflict();
        };
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && _settings.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
