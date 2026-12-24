using System.Windows;
using System.Windows.Controls;
using ProlinkUps.App.Helpers;
using ProlinkUps.App.Services;
using ProlinkUps.App.ViewModels;
using ScottPlot;

namespace ProlinkUps.App.Views;

public partial class ChartsHistoryPage : Page
{
    private readonly ChartsHistoryViewModel _vm;
    private ScottPlot.Plottables.Crosshair? _powerCrosshair;
    private double[] _xsCache = [];

    public ChartsHistoryPage(ChartsHistoryViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        ChartStyler.DisableMouseWheelZoom(PowerPlot);
        ChartStyler.DisableMouseWheelZoom(VoltagePlot);
        ChartStyler.DisableMouseWheelZoom(BatteryLoadPlot);

        _vm.SeriesUpdated += RenderAllCharts;
        ThemeManager.ThemeChanged += OnThemeChanged;
        Loaded += (_, _) =>
        {
            SyncRootGridHeight();
            _vm.LoadData();
        };
    }

    private void HistoryScroll_SizeChanged(object sender, SizeChangedEventArgs e) => SyncRootGridHeight();

    private void SyncRootGridHeight()
    {
        var avail = HistoryScroll.ActualHeight;
        if (avail > 0)
        {
            var verticalMargin = RootGrid.Margin.Top + RootGrid.Margin.Bottom;
            var target = Math.Floor(avail - verticalMargin);
            RootGrid.Height = Math.Max(660.0, target);
        }
    }

    private void OnThemeChanged(ThemePalette _)
    {
        Dispatcher.BeginInvoke(RenderAllCharts);
    }

    private void RenderAllCharts()
    {
        var rows = _vm.CurrentSeries;
        _xsCache = rows.Select(r => r.Timestamp.LocalDateTime.ToOADate()).ToArray();
        var markerSize = rows.Count <= 25 ? 4.5f : 0f;

        RenderPowerChart(rows, markerSize);
        RenderVoltageChart(rows, markerSize);
        RenderBatteryLoadChart(rows, markerSize);
    }

    private void RenderPowerChart(IReadOnlyList<Core.Models.TelemetryRecord> rows, float markerSize)
    {
        var plt = PowerPlot.Plot;
        var palette = ChartStyler.Palette;
        plt.Clear();
        _powerCrosshair = null;

        if (rows.Count == 0)
        {
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
            plt.Title("No power consumption samples recorded yet");
            PowerPlot.Refresh();
            return;
        }

        plt.Title("");
        var watts = rows.Select(r => r.EstimatedWatts).ToArray();
        ChartStyler.AddStyledSeries(plt, _xsCache, watts, "Output Power (W)", palette.CyanHex, rightAxis: false, fillArea: true, markerSize: markerSize);

        // Dashed Average Power reference line
        var avgLine = plt.Add.HorizontalLine(_vm.AverageWatts);
        avgLine.Color = ScottPlot.Color.FromHex(palette.VioletHex).WithAlpha(0.85);
        avgLine.LineWidth = 1.6f;
        avgLine.LinePattern = LinePattern.Dashed;
        avgLine.LegendText = $"Avg ({_vm.AverageWatts:F0} W)";

        // Dotted Peak Power reference line
        var peakLine = plt.Add.HorizontalLine(_vm.MaxWatts);
        peakLine.Color = ScottPlot.Color.FromHex(palette.AmberHex).WithAlpha(0.8);
        peakLine.LineWidth = 1.4f;
        peakLine.LinePattern = LinePattern.Dotted;
        peakLine.LegendText = $"Peak ({_vm.MaxWatts:F0} W)";

        // Hover crosshair
        _powerCrosshair = plt.Add.Crosshair(0, 0);
        _powerCrosshair.IsVisible = false;
        _powerCrosshair.HorizontalLine.IsVisible = false;
        _powerCrosshair.LineColor = ScottPlot.Color.FromHex(palette.ChartCrosshairHex).WithAlpha(0.65);
        _powerCrosshair.LinePattern = LinePattern.Dashed;

        ChartStyler.ConfigureSmartDateTimeAxis(plt, rows[0].Timestamp.LocalDateTime, rows[^1].Timestamp.LocalDateTime);
        ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
        plt.Axes.Left.Label.Text = "Power (W)";
        plt.ShowLegend(Alignment.UpperLeft);
        plt.Axes.Margins(horizontal: 0);
        plt.Axes.AutoScale();

        var maxY = Math.Max(100.0, Math.Max(_vm.MaxWatts, watts.Max()) * 1.2);
        plt.Axes.SetLimitsY(0, maxY, plt.Axes.Left);

        if (rows.Count == 1)
        {
            var t0 = rows[0].Timestamp.LocalDateTime;
            plt.Axes.SetLimitsX(t0.AddMinutes(-2).ToOADate(), t0.AddMinutes(2).ToOADate());
        }
        else if (_xsCache[^1] > _xsCache[0])
        {
            plt.Axes.SetLimitsX(_xsCache[0], _xsCache[^1]);
        }

        PowerPlot.Refresh();
    }

    private void RenderVoltageChart(IReadOnlyList<Core.Models.TelemetryRecord> rows, float markerSize)
    {
        var plt = VoltagePlot.Plot;
        var palette = ChartStyler.Palette;
        plt.Clear();

        if (rows.Count == 0)
        {
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
            plt.Title("No voltage samples yet");
            VoltagePlot.Refresh();
            return;
        }

        plt.Title("");
        var inV = rows.Select(r => r.InputVoltage).ToArray();
        var outV = rows.Select(r => r.OutputVoltage).ToArray();

        ChartStyler.AddStyledSeries(plt, _xsCache, inV, "Input V", palette.EmeraldHex, rightAxis: false, fillArea: true, markerSize: markerSize);
        ChartStyler.AddStyledSeries(plt, _xsCache, outV, "Output V", palette.VioletHex, rightAxis: false, fillArea: false, markerSize: markerSize);

        ChartStyler.ConfigureSmartDateTimeAxis(plt, rows[0].Timestamp.LocalDateTime, rows[^1].Timestamp.LocalDateTime);
        ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
        plt.Axes.Left.Label.Text = "Voltage (V)";
        plt.ShowLegend(Alignment.UpperLeft);
        plt.Axes.Margins(horizontal: 0);
        plt.Axes.AutoScale();

        var minV = Math.Min(inV.Min(), outV.Min());
        var maxV = Math.Max(inV.Max(), outV.Max());
        var pad = Math.Max(6.0, (maxV - minV) * 0.35);
        plt.Axes.SetLimitsY(Math.Max(0, minV - pad), maxV + pad, plt.Axes.Left);

        if (rows.Count == 1)
        {
            var t0 = rows[0].Timestamp.LocalDateTime;
            plt.Axes.SetLimitsX(t0.AddMinutes(-2).ToOADate(), t0.AddMinutes(2).ToOADate());
        }
        else if (_xsCache[^1] > _xsCache[0])
        {
            plt.Axes.SetLimitsX(_xsCache[0], _xsCache[^1]);
        }

        VoltagePlot.Refresh();
    }

    private void RenderBatteryLoadChart(IReadOnlyList<Core.Models.TelemetryRecord> rows, float markerSize)
    {
        var plt = BatteryLoadPlot.Plot;
        var palette = ChartStyler.Palette;
        plt.Clear();

        if (rows.Count == 0)
        {
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: true);
            plt.Title("No battery/load samples yet");
            BatteryLoadPlot.Refresh();
            return;
        }

        plt.Title("");
        var battV = rows.Select(r => r.BatteryVoltage).ToArray();
        var load = rows.Select(r => (double)r.LoadPercent).ToArray();

        ChartStyler.AddStyledSeries(plt, _xsCache, battV, "Battery (V)", palette.AmberHex, rightAxis: false, fillArea: false, markerSize: markerSize);
        ChartStyler.AddStyledSeries(plt, _xsCache, load, "Load (%)", palette.CyanHex, rightAxis: true, fillArea: true, markerSize: markerSize);

        ChartStyler.ConfigureSmartDateTimeAxis(plt, rows[0].Timestamp.LocalDateTime, rows[^1].Timestamp.LocalDateTime);
        ChartStyler.ApplyFluentTheme(plt, showRightAxis: true);
        plt.Axes.Left.Label.Text = "Battery (V)";
        plt.Axes.Right.Label.Text = "Load (%)";
        plt.ShowLegend(Alignment.UpperLeft);
        plt.Axes.Margins(horizontal: 0);
        plt.Axes.AutoScale();

        var minB = battV.Min();
        var maxB = battV.Max();
        var bPad = Math.Max(1.0, (maxB - minB) * 0.35);
        plt.Axes.SetLimitsY(Math.Max(0, minB - bPad), maxB + bPad, plt.Axes.Left);
        plt.Axes.SetLimitsY(0, Math.Min(105, Math.Max(40, load.Max() + 15)), plt.Axes.Right);

        if (rows.Count == 1)
        {
            var t0 = rows[0].Timestamp.LocalDateTime;
            plt.Axes.SetLimitsX(t0.AddMinutes(-2).ToOADate(), t0.AddMinutes(2).ToOADate());
        }
        else if (_xsCache[^1] > _xsCache[0])
        {
            plt.Axes.SetLimitsX(_xsCache[0], _xsCache[^1]);
        }

        BatteryLoadPlot.Refresh();
    }

    private void PowerPlot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var rows = _vm.CurrentSeries;
        if (rows.Count == 0 || _xsCache.Length != rows.Count || _powerCrosshair == null)
            return;

        var pos = e.GetPosition(PowerPlot);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(PowerPlot);
        var pixel = new Pixel((float)(pos.X * dpi.DpiScaleX), (float)(pos.Y * dpi.DpiScaleY));
        var coords = PowerPlot.Plot.GetCoordinates(pixel);

        var idx = Array.BinarySearch(_xsCache, coords.X);
        if (idx < 0)
        {
            idx = ~idx;
            if (idx >= rows.Count) idx = rows.Count - 1;
            else if (idx > 0 && Math.Abs(_xsCache[idx - 1] - coords.X) < Math.Abs(_xsCache[idx] - coords.X))
                idx--;
        }

        var sample = rows[idx];
        PowerHoverReadout.Text =
            $"{sample.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss}   •   " +
            $"Power: ~{sample.EstimatedWatts:F0} W ({sample.LoadPercent}% load)   •   " +
            $"In: {sample.InputVoltage:F1}V  /  Out: {sample.OutputVoltage:F1}V   •   " +
            $"Battery: {sample.BatteryVoltage:F1}V ({sample.BatteryPercent:F0}%)";

        _powerCrosshair.IsVisible = true;
        _powerCrosshair.X = _xsCache[idx];
        PowerPlot.Refresh();
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e) => RenderAllCharts();

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"prolink_ups_power_history_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                _vm.ExportCsv(dlg.FileName);
                System.Windows.MessageBox.Show("Power & telemetry CSV exported successfully.", "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Failed to export CSV:\n{ex.Message}", "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
