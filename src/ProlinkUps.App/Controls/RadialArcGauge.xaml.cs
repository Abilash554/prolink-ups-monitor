using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace ProlinkUps.App.Controls;

public partial class RadialArcGauge : System.Windows.Controls.UserControl
{
    private const double CenterX = 49.0;
    private const double CenterY = 48.0;
    private const double Radius = 38.0;
    private const double StartAngleDeg = 145.0;
    private const double TotalSweepDeg = 250.0;

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(RadialArcGauge),
            new PropertyMetadata(0.0, OnTargetValueChanged));

    public static readonly DependencyProperty AnimatedValueProperty =
        DependencyProperty.Register(nameof(AnimatedValue), typeof(double), typeof(RadialArcGauge),
            new PropertyMetadata(0.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty SubLabelProperty =
        DependencyProperty.Register(nameof(SubLabel), typeof(string), typeof(RadialArcGauge),
            new PropertyMetadata("LOAD", OnVisualPropertyChanged));

    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(RadialArcGauge),
            new PropertyMetadata(new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)), OnVisualPropertyChanged));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double AnimatedValue
    {
        get => (double)GetValue(AnimatedValueProperty);
        set => SetValue(AnimatedValueProperty, value);
    }

    public string SubLabel
    {
        get => (string)GetValue(SubLabelProperty);
        set => SetValue(SubLabelProperty, value);
    }

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public RadialArcGauge()
    {
        InitializeComponent();
        TrackPath.Data = BuildArcGeometry(StartAngleDeg, TotalSweepDeg);
        Loaded += (_, _) => Redraw();
    }

    private static void OnTargetValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RadialArcGauge gauge)
            return;

        var target = Math.Clamp((double)e.NewValue, 0.0, 100.0);
        if (!gauge.IsLoaded)
        {
            gauge.AnimatedValue = target;
            return;
        }

        var anim = new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(380),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        gauge.BeginAnimation(AnimatedValueProperty, anim);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RadialArcGauge gauge)
            gauge.Redraw();
    }

    private void Redraw()
    {
        var pct = Math.Clamp(AnimatedValue, 0.0, 100.0);
        var sweep = Math.Max(2.0, TotalSweepDeg * (pct / 100.0));

        var brush = AccentBrush ?? Brushes.DeepSkyBlue;
        ValueArcPath.Stroke = brush;
        GlowArcPath.Stroke = brush;
        EndDot.Stroke = brush;

        var geom = BuildArcGeometry(StartAngleDeg, sweep);
        ValueArcPath.Data = geom;
        GlowArcPath.Data = geom;

        var endPoint = PolarToCartesian(StartAngleDeg + sweep);
        Canvas.SetLeft(EndDot, endPoint.X - EndDot.Width / 2.0);
        Canvas.SetTop(EndDot, endPoint.Y - EndDot.Height / 2.0);

        ValueText.Text = $"{Math.Round(pct):F0}%";
        SubLabelText.Text = SubLabel;
    }

    private static StreamGeometry BuildArcGeometry(double startDeg, double sweepDeg)
    {
        var start = PolarToCartesian(startDeg);
        var end = PolarToCartesian(startDeg + sweepDeg);
        var isLargeArc = sweepDeg > 180.0;

        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.ArcTo(end, new System.Windows.Size(Radius, Radius), 0, isLargeArc, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
        }
        geom.Freeze();
        return geom;
    }

    private static Point PolarToCartesian(double angleDeg)
    {
        var rad = angleDeg * Math.PI / 180.0;
        return new Point(CenterX + Radius * Math.Cos(rad), CenterY + Radius * Math.Sin(rad));
    }
}
