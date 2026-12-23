using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Extensions.DependencyInjection;
using ProlinkUps.App.ViewModels;
using ProlinkUps.App.Views;
using ProlinkUps.Core.Services;
using Wpf.Ui.Controls;

namespace ProlinkUps.App;

public partial class MainWindow : FluentWindow
{
    private readonly IServiceProvider _serviceProvider;
    private readonly SettingsService _settings;

    public bool AllowClose { get; set; }

    public MainWindow(
        MainWindowViewModel vm,
        IServiceProvider serviceProvider,
        SettingsService settings)
    {
        InitializeComponent();
        _serviceProvider = serviceProvider;
        _settings = settings;
        DataContext = vm;

        ClampInitialBoundsToWorkArea();

        Loaded += (_, _) =>
        {
            NavigateTo<DashboardPage>();
            vm.RefreshViewPowerConflict();
        };
    }

    private void ClampInitialBoundsToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Width > 0 && workArea.Height > 0)
        {
            if (MinWidth > workArea.Width)
                MinWidth = Math.Max(640, workArea.Width - 16);
            if (MinHeight > workArea.Height)
                MinHeight = Math.Max(460, workArea.Height - 16);

            Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 24));
            Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 24));
        }
    }

    private void NavigateTo<TPage>() where TPage : FrameworkElement
    {
        var page = _serviceProvider.GetRequiredService<TPage>();
        if (ReferenceEquals(ContentFrame.Content, page))
            return;

        ContentFrame.Navigate(page);
        AnimatePageEntrance(page);
    }

    private static void AnimatePageEntrance(FrameworkElement page)
    {
        if (page.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            page.RenderTransform = translate;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease };
        var slide = new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };

        page.BeginAnimation(OpacityProperty, fade);
        translate.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void NavDashboard_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<DashboardPage>(); }
    private void NavHistory_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<ChartsHistoryPage>(); }
    private void NavControls_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<ControlsSchedulePage>(); }
    private void NavAutoShutdown_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<AutoShutdownPage>(); }
    private void NavEvents_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<EventsPage>(); }
    private void NavDiagnostics_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<DiagnosticsPage>(); }
    private void NavSettings_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) NavigateTo<SettingsPage>(); }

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
