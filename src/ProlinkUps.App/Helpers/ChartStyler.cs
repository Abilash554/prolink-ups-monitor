using ScottPlot;
using Wpf.Ui.Appearance;

namespace ProlinkUps.App.Helpers;

/// <summary>
/// Applies consistent, high-contrast Fluent dark/light styling to ScottPlot 5 charts,
/// ensuring axis tick labels, legends, gridlines, and translucent area fills look crisp.
/// </summary>
public static class ChartStyler
{
    public static bool IsLightTheme => ApplicationThemeManager.GetAppTheme() == ApplicationTheme.Light;

    public static void ApplyFluentTheme(Plot plt, bool showRightAxis = true)
    {
        var light = IsLightTheme;

        var figBg = ScottPlot.Color.FromHex(light ? "#F8FAFC" : "#18181B");
        var dataBg = ScottPlot.Color.FromHex(light ? "#FFFFFF" : "#1E1E24");
        var textCol = ScottPlot.Color.FromHex(light ? "#334155" : "#D4D4D8");
        var mutedCol = ScottPlot.Color.FromHex(light ? "#94A3B8" : "#52525B");
        var gridCol = ScottPlot.Color.FromHex(light ? "#E2E8F0" : "#2D2D35");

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
        plt.Axes.Top.TickLabelStyle.IsVisible = false;

        plt.Axes.Title.Label.ForeColor = textCol;
        plt.Axes.Title.Label.FontSize = 13;
        plt.Axes.Title.Label.Bold = true;

        // Sleek themed legend (fixes default white box on dark theme)
        plt.Legend.BackgroundColor = ScottPlot.Color.FromHex(light ? "#FFFFFF" : "#24242B").WithAlpha(0.92);
        plt.Legend.OutlineColor = ScottPlot.Color.FromHex(light ? "#CBD5E1" : "#3F3F46");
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
            s.FillYColor = color.WithAlpha(IsLightTheme ? 0.14 : 0.16);
        }

        if (rightAxis)
            s.Axes.YAxis = plt.Axes.Right;

        return s;
    }
}
