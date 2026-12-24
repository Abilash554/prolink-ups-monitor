using System.Globalization;
using System.Windows;
using System.Windows.Input;
using ProlinkUps.App.Services;
using ScottPlot;
using ScottPlot.Interactivity.UserActionResponses;
using ScottPlot.WPF;

namespace ProlinkUps.App.Helpers;

/// <summary>
/// Applies cohesive, theme-synchronized styling to all ScottPlot 5 charts,
/// reading exact surface, grid, axis, legend, and series colors from <see cref="ThemeManager"/>.
/// </summary>
public static class ChartStyler
{
    public static bool IsLightTheme => ThemeManager.CurrentPalette.IsLight;

    public static ThemePalette Palette => ThemeManager.CurrentPalette;

    /// <summary>
    /// Configures a clean bottom DateTime axis whose tick labels omit redundant full dates
    /// for intra-day / short-window ranges and adds right padding so edge ticks never clip.
    /// </summary>
    public static void ConfigureSmartDateTimeAxis(Plot plt, DateTime startLocal, DateTime endLocal)
    {
        var axis = plt.Axes.DateTimeTicksBottom();
        if (axis.TickGenerator is not ScottPlot.TickGenerators.DateTimeAutomatic tickGen)
            return;

        var span = endLocal - startLocal;
        var crossesDay = startLocal.Date != endLocal.Date;

        if (span.TotalMinutes <= 20)
        {
            tickGen.LabelFormatter = dt => dt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }
        else if (!crossesDay && span.TotalHours <= 24)
        {
            tickGen.LabelFormatter = dt => dt.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else
        {
            tickGen.LabelFormatter = dt => dt.ToString("MMM dd\nHH:mm", CultureInfo.InvariantCulture);
        }
    }

    public static void ApplyFluentTheme(Plot plt, bool showRightAxis = true)
    {
        var p = ThemeManager.CurrentPalette;

        var figBg = ScottPlot.Color.FromHex(p.ChartFigureBgHex);
        var dataBg = ScottPlot.Color.FromHex(p.ChartDataBgHex);
        var textCol = ScottPlot.Color.FromHex(p.ChartTextHex);
        var mutedCol = ScottPlot.Color.FromHex(p.ChartMutedHex);
        var gridCol = ScottPlot.Color.FromHex(p.ChartGridHex);

        plt.FigureBackground.Color = figBg;
        plt.DataBackground.Color = dataBg;

        plt.Grid.MajorLineColor = gridCol;
        plt.Grid.MajorLineWidth = 1;
        plt.Grid.XAxisStyle.IsVisible = true;
        plt.Grid.YAxisStyle.IsVisible = true;

        // Style all axes AFTER DateTimeTicksBottom() has been configured so bottom tick colors stick
        plt.Axes.Color(mutedCol);
        StyleAxis(plt.Axes.Bottom, textCol, mutedCol);
        StyleAxis(plt.Axes.Left, textCol, mutedCol);
        StyleAxis(plt.Axes.Right, textCol, mutedCol);
        StyleAxis(plt.Axes.Top, textCol, mutedCol);

        plt.Axes.Right.IsVisible = showRightAxis;
        // Reserve right margin even when right axis is hidden so the rightmost X-axis tick label is never clipped
        if (!showRightAxis)
            plt.Axes.Right.MinimumSize = 26;
        else
            plt.Axes.Right.MinimumSize = 0;

        plt.Axes.Top.TickLabelStyle.IsVisible = false;

        plt.Axes.Title.Label.ForeColor = textCol;
        plt.Axes.Title.Label.FontSize = 13;
        plt.Axes.Title.Label.Bold = true;

        plt.Legend.BackgroundColor = ScottPlot.Color.FromHex(p.ChartLegendBgHex).WithAlpha(0.94);
        plt.Legend.OutlineColor = ScottPlot.Color.FromHex(p.ChartLegendOutlineHex);
        plt.Legend.FontColor = textCol;
        plt.Legend.FontSize = 11.5f;
        plt.Legend.ShadowColor = ScottPlot.Colors.Transparent;
        plt.Legend.Orientation = ScottPlot.Orientation.Horizontal;
    }

    private static void StyleAxis(IAxis axis, ScottPlot.Color textCol, ScottPlot.Color frameCol)
    {
        axis.FrameLineStyle.Color = frameCol;
        axis.FrameLineStyle.Width = 1;
        axis.MajorTickStyle.Color = frameCol;
        axis.MinorTickStyle.Color = frameCol;
        axis.TickLabelStyle.ForeColor = textCol;
        axis.TickLabelStyle.FontSize = 11;
        axis.Label.ForeColor = textCol;
        axis.Label.FontSize = 11.5f;
    }

    public static ScottPlot.Plottables.Scatter AddStyledSeries(
        Plot plt,
        double[] xs,
        double[] ys,
        string label,
        string hexColor,
        bool rightAxis = false,
        bool fillArea = true,
        float markerSize = 0)
    {
        var color = ScottPlot.Color.FromHex(hexColor);
        var s = plt.Add.Scatter(xs, ys);
        s.LegendText = label;
        s.Color = color;
        s.LineWidth = 2.4f;
        s.MarkerSize = markerSize;
        s.MarkerShape = MarkerShape.FilledCircle;
        s.Smooth = false;

        if (fillArea)
        {
            s.FillY = true;
            s.FillYColor = color.WithAlpha(IsLightTheme ? 0.14 : 0.18);
        }

        if (rightAxis)
            s.Axes.YAxis = plt.Axes.Right;

        return s;
    }

    /// <summary>
    /// Disables all mouse/keyboard pan, zoom, and menu interaction on a read-only live chart,
    /// while forwarding mouse wheel scrolling to the parent container so page scrolling never gets trapped.
    /// </summary>
    public static void DisableAllInteraction(WpfPlot plot)
    {
        plot.UserInputProcessor.Disable();
        plot.PreviewMouseWheel -= ForwardMouseWheelToParent;
        plot.PreviewMouseWheel += ForwardMouseWheelToParent;
    }

    /// <summary>
    /// Removes scroll-wheel zooming from a chart and forwards wheel events to the parent ScrollViewer
    /// so scrolling the page never accidentally zooms charts.
    /// </summary>
    public static void DisableMouseWheelZoom(WpfPlot plot)
    {
        plot.UserInputProcessor.RemoveAll<MouseWheelZoom>();
        plot.PreviewMouseWheel -= ForwardMouseWheelToParent;
        plot.PreviewMouseWheel += ForwardMouseWheelToParent;
    }

    private static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not FrameworkElement element || element.Parent is not UIElement parent)
            return;

        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };
        parent.RaiseEvent(forwarded);
    }
}
