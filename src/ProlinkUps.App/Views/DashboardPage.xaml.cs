using System.Windows;
using System.Windows.Controls;
using ProlinkUps.App.Helpers;
using ProlinkUps.App.Services;
using ProlinkUps.App.ViewModels;
using ScottPlot;

namespace ProlinkUps.App.Views;

public partial class DashboardPage : Page
{
    private readonly DashboardViewModel _vm;

    public DashboardPage(DashboardViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        ChartStyler.DisableAllInteraction(LiveSparklinePlot);

        _vm.SparklineUpdated += UpdatePlot;
        ThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) =>
        {
            SyncRootGridHeight();
            UpdatePlot();
        };
    }

    private void DashboardScroll_SizeChanged(object sender, SizeChangedEventArgs e) => SyncRootGridHeight();

    private void SyncRootGridHeight()
    {
        // Fit cleanly inside the viewport on standard/fullscreen displays without triggering a spurious
        // vertical scrollbar (subtract RootGrid's own vertical Margin so ExtentHeight <= ViewportHeight).
        // Only enable scrolling when the viewport shrinks below the comfortable minimum height (e.g. 200% scaling).
        var avail = DashboardScroll.ActualHeight;
        if (avail > 0)
        {
            var verticalMargin = RootGrid.Margin.Top + RootGrid.Margin.Bottom;
            var target = Math.Floor(avail - verticalMargin);
            RootGrid.Height = Math.Max(618.0, target);
        }
    }

    private void OnThemeChanged(ThemePalette _)
    {
        Dispatcher.BeginInvoke(UpdatePlot);
    }

    private void UpdatePlot()
    {
        var points = _vm.SparklinePoints;
        var plt = LiveSparklinePlot.Plot;
        var palette = ChartStyler.Palette;
        plt.Clear();

        if (points.Count >= 1)
        {
            plt.Title("");

            var xs = points.Select(p => p.Timestamp.ToOADate()).ToArray();
            var inV = points.Select(p => p.InputVoltage).ToArray();
            var load = points.Select(p => (double)p.LoadPercent).ToArray();
            var markerSize = points.Count <= 3 ? 6f : 0f;

            ChartStyler.AddStyledSeries(plt, xs, inV, "Input Voltage (V)", palette.EmeraldHex, rightAxis: false, fillArea: true, markerSize: markerSize);
            ChartStyler.AddStyledSeries(plt, xs, load, "Output Load (%)", palette.CyanHex, rightAxis: true, fillArea: true, markerSize: markerSize);

            ChartStyler.ConfigureSmartDateTimeAxis(plt, points[0].Timestamp, points[^1].Timestamp);
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: true);

            plt.Axes.Left.Label.Text = "Voltage (V)";
            plt.Axes.Right.Label.Text = "Load (%)";
            plt.ShowLegend(Alignment.UpperLeft);

            plt.Axes.Margins(horizontal: 0);
            plt.Axes.AutoScale();

            // Clean, stable Y-axis padding so minor fluctuations don't look overly jagged
            var minV = inV.Min();
            var maxV = inV.Max();
            var vPad = Math.Max(6.0, (maxV - minV) * 0.35);
            plt.Axes.SetLimitsY(Math.Max(0, minV - vPad), maxV + vPad, plt.Axes.Left);

            var maxLoad = Math.Max(40.0, load.Max() + 15.0);
            plt.Axes.SetLimitsY(0, Math.Min(105.0, maxLoad), plt.Axes.Right);

            if (points.Count == 1)
            {
                var t0 = points[0].Timestamp;
                plt.Axes.SetLimitsX(t0.AddSeconds(-30).ToOADate(), t0.AddSeconds(30).ToOADate());
            }
            else if (xs[^1] > xs[0])
            {
                plt.Axes.SetLimitsX(xs[0], xs[^1]);
            }
        }
        else
        {
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
            plt.Title("Waiting for live samples...");
        }

        LiveSparklinePlot.Refresh();
    }
}
