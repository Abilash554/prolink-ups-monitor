using System.Windows;
using System.Windows.Controls;
using ProlinkUps.App.Helpers;
using ProlinkUps.App.ViewModels;
using ScottPlot;

namespace ProlinkUps.App.Views;

public partial class ChartsHistoryPage : Page
{
    private readonly ChartsHistoryViewModel _vm;
    private ScottPlot.Plottables.Crosshair? _crosshair;
    private double[] _xsCache = [];

    public ChartsHistoryPage(ChartsHistoryViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        _vm.SeriesUpdated += RenderChart;
        Loaded += (_, _) =>
        {
            _vm.LoadData();
            RenderChart();
        };
    }

    private void RenderChart()
    {
        var rows = _vm.CurrentSeries;
        var plt = HistoryPlot.Plot;
        plt.Clear();
        _crosshair = null;

        if (rows.Count == 0)
        {
            _xsCache = [];
            ChartStyler.ApplyFluentTheme(plt, showRightAxis: false);
            plt.Title("No telemetry samples recorded for this range yet");
            HistoryPlot.Refresh();
            return;
        }

        plt.Title("");
        _xsCache = rows.Select(r => r.Timestamp.LocalDateTime.ToOADate()).ToArray();
        var markerSize = rows.Count <= 25 ? 4.5f : 0f;

        if (_vm.ShowInputVoltage)
            ChartStyler.AddStyledSeries(plt, _xsCache, rows.Select(r => r.InputVoltage).ToArray(), "Input V", "#10B981", rightAxis: false, fillArea: true, markerSize: markerSize);

        if (_vm.ShowOutputVoltage)
            ChartStyler.AddStyledSeries(plt, _xsCache, rows.Select(r => r.OutputVoltage).ToArray(), "Output V", "#A78BFA", rightAxis: false, fillArea: false, markerSize: markerSize);

        if (_vm.ShowEstimatedWatts)
            ChartStyler.AddStyledSeries(plt, _xsCache, rows.Select(r => r.EstimatedWatts).ToArray(), "Est. Output (W)", "#F472B6", rightAxis: false, fillArea: false, markerSize: markerSize);

        if (_vm.ShowLoadPercent)
            ChartStyler.AddStyledSeries(plt, _xsCache, rows.Select(r => (double)r.LoadPercent).ToArray(), "Load %", "#38BDF8", rightAxis: true, fillArea: true, markerSize: markerSize);

        if (_vm.ShowBatteryVoltage)
            ChartStyler.AddStyledSeries(plt, _xsCache, rows.Select(r => r.BatteryVoltage).ToArray(), "Battery V", "#F59E0B", rightAxis: true, fillArea: false, markerSize: markerSize);

        // Subtle hover crosshair (hidden until mouse moves over chart)
        _crosshair = plt.Add.Crosshair(0, 0);
        _crosshair.IsVisible = false;
        _crosshair.HorizontalLine.IsVisible = false;
        _crosshair.LineColor = ScottPlot.Color.FromHex("#94A3B8").WithAlpha(0.55);
        _crosshair.LinePattern = LinePattern.Dashed;

        plt.Axes.DateTimeTicksBottom();
        ChartStyler.ApplyFluentTheme(plt, showRightAxis: _vm.ShowLoadPercent || _vm.ShowBatteryVoltage);

        plt.Axes.Left.Label.Text = _vm.ShowEstimatedWatts ? "Voltage (V) / Power (W)" : "AC Voltage (V)";
        plt.Axes.Right.Label.Text = "Load (%) / Battery (V)";
        plt.ShowLegend(Alignment.UpperLeft);
        plt.Axes.AutoScale();

        if (rows.Count == 1)
        {
            var t0 = rows[0].Timestamp.LocalDateTime;
            plt.Axes.SetLimitsX(t0.AddMinutes(-2).ToOADate(), t0.AddMinutes(2).ToOADate());
        }

        HistoryPlot.Refresh();
    }

    private void HistoryPlot_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var rows = _vm.CurrentSeries;
        if (rows.Count == 0 || _xsCache.Length != rows.Count || _crosshair == null)
            return;

        var pos = e.GetPosition(HistoryPlot);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(HistoryPlot);
        var pixel = new Pixel((float)(pos.X * dpi.DpiScaleX), (float)(pos.Y * dpi.DpiScaleY));
        var coords = HistoryPlot.Plot.GetCoordinates(pixel);

        // Binary search nearest sample timestamp
        var idx = Array.BinarySearch(_xsCache, coords.X);
        if (idx < 0)
        {
            idx = ~idx;
            if (idx >= rows.Count) idx = rows.Count - 1;
            else if (idx > 0 && Math.Abs(_xsCache[idx - 1] - coords.X) < Math.Abs(_xsCache[idx] - coords.X))
                idx--;
        }

        var sample = rows[idx];
        HoverReadoutText.Text =
            $"{sample.Timestamp.LocalDateTime:yyyy-MM-dd HH:mm:ss}   •   " +
            $"In: {sample.InputVoltage:F1}V   •   Out: {sample.OutputVoltage:F1}V   •   " +
            $"Load: {sample.LoadPercent}% (~{sample.EstimatedWatts:F0}W)   •   " +
            $"Batt: {sample.BatteryVoltage:F1}V ({sample.BatteryPercent:F0}%)";

        _crosshair.IsVisible = true;
        _crosshair.X = _xsCache[idx];
        HistoryPlot.Refresh();
    }

    private void ResetZoom_Click(object sender, RoutedEventArgs e)
    {
        HistoryPlot.Plot.Axes.AutoScale();
        HistoryPlot.Refresh();
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"prolink_ups_telemetry_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            _vm.ExportCsv(dlg.FileName);
            System.Windows.MessageBox.Show("Telemetry CSV exported successfully.", "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
