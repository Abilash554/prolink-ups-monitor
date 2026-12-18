using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ProlinkUps.Core.Models;
using Color = System.Windows.Media.Color;

namespace ProlinkUps.App.Controls;

public partial class PowerFlowDiagram : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty PowerModeProperty =
        DependencyProperty.Register(nameof(PowerMode), typeof(UpsPowerMode), typeof(PowerFlowDiagram),
            new PropertyMetadata(UpsPowerMode.Disconnected, OnStateChanged));

    public static readonly DependencyProperty InputVoltageProperty =
        DependencyProperty.Register(nameof(InputVoltage), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty InputFrequencyProperty =
        DependencyProperty.Register(nameof(InputFrequency), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty OutputVoltageProperty =
        DependencyProperty.Register(nameof(OutputVoltage), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty LoadPercentProperty =
        DependencyProperty.Register(nameof(LoadPercent), typeof(int), typeof(PowerFlowDiagram),
            new PropertyMetadata(0, OnStateChanged));

    public static readonly DependencyProperty EstimatedWattsProperty =
        DependencyProperty.Register(nameof(EstimatedWatts), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty BatteryVoltageProperty =
        DependencyProperty.Register(nameof(BatteryVoltage), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty BatteryPercentProperty =
        DependencyProperty.Register(nameof(BatteryPercent), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty EstimatedRuntimeMinutesProperty =
        DependencyProperty.Register(nameof(EstimatedRuntimeMinutes), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty BatteryBankLabelProperty =
        DependencyProperty.Register(nameof(BatteryBankLabel), typeof(string), typeof(PowerFlowDiagram),
            new PropertyMetadata("24V Battery Bank (2×12V 8.2Ah)", OnStateChanged));

    public UpsPowerMode PowerMode
    {
        get => (UpsPowerMode)GetValue(PowerModeProperty);
        set => SetValue(PowerModeProperty, value);
    }

    public double InputVoltage
    {
        get => (double)GetValue(InputVoltageProperty);
        set => SetValue(InputVoltageProperty, value);
    }

    public double InputFrequency
    {
        get => (double)GetValue(InputFrequencyProperty);
        set => SetValue(InputFrequencyProperty, value);
    }

    public double OutputVoltage
    {
        get => (double)GetValue(OutputVoltageProperty);
        set => SetValue(OutputVoltageProperty, value);
    }

    public int LoadPercent
    {
        get => (int)GetValue(LoadPercentProperty);
        set => SetValue(LoadPercentProperty, value);
    }

    public double EstimatedWatts
    {
        get => (double)GetValue(EstimatedWattsProperty);
        set => SetValue(EstimatedWattsProperty, value);
    }

    public double BatteryVoltage
    {
        get => (double)GetValue(BatteryVoltageProperty);
        set => SetValue(BatteryVoltageProperty, value);
    }

    public double BatteryPercent
    {
        get => (double)GetValue(BatteryPercentProperty);
        set => SetValue(BatteryPercentProperty, value);
    }

    public double EstimatedRuntimeMinutes
    {
        get => (double)GetValue(EstimatedRuntimeMinutesProperty);
        set => SetValue(EstimatedRuntimeMinutesProperty, value);
    }

    public string BatteryBankLabel
    {
        get => (string)GetValue(BatteryBankLabelProperty);
        set => SetValue(BatteryBankLabelProperty, value);
    }

    public PowerFlowDiagram()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateVisuals();
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PowerFlowDiagram diagram)
            diagram.UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        AcVoltageText.Text = $"{InputVoltage:F1} V";
        AcFreqText.Text = $"{InputFrequency:F1} Hz";
        LoadOutputText.Text = $"{OutputVoltage:F1} V";
        LoadPowerText.Text = $"{LoadPercent}%  •  ~{EstimatedWatts:F0} W";
        BatteryBankTitleText.Text = string.IsNullOrWhiteSpace(BatteryBankLabel) ? "Battery Bank" : BatteryBankLabel;
        BatteryVoltageText.Text = $"{BatteryVoltage:F1} V ({BatteryPercent:F0}%)";
        BatteryRuntimeText.Text = $"~{EstimatedRuntimeMinutes:F0} min est.";

        var emerald = Color.FromRgb(16, 185, 129);
        var amber = Color.FromRgb(245, 158, 11);
        var red = Color.FromRgb(239, 68, 68);
        var sky = Color.FromRgb(56, 189, 248);
        var slate = Color.FromRgb(100, 116, 139);

        switch (PowerMode)
        {
            case UpsPowerMode.Online:
                CoreModeText.Text = "AC Online";
                CoreSubText.Text = "Normal Line-Interactive";
                BatteryStatusText.Text = BatteryPercent >= 99 ? "Float Charged (100%)" : "Charging from AC";
                InverterCard.BorderBrush = new SolidColorBrush(emerald);
                AnimateLine(AcToInverterLine, emerald, forward: true, active: true);
                AnimateLine(InverterToLoadLine, emerald, forward: true, active: true);
                AnimateLine(BatteryToInverterLine, sky, forward: true, active: true);
                break;

            case UpsPowerMode.AvrBoostBuck:
                CoreModeText.Text = "AVR Active";
                CoreSubText.Text = InputVoltage < OutputVoltage ? "Boost Regulation" : "Buck Regulation";
                BatteryStatusText.Text = "Standby / Float";
                InverterCard.BorderBrush = new SolidColorBrush(amber);
                AnimateLine(AcToInverterLine, amber, forward: true, active: true);
                AnimateLine(InverterToLoadLine, emerald, forward: true, active: true);
                AnimateLine(BatteryToInverterLine, sky, forward: true, active: true);
                break;

            case UpsPowerMode.OnBattery:
                CoreModeText.Text = "On Battery";
                CoreSubText.Text = "Inverter Supplying Load";
                BatteryStatusText.Text = "DISCHARGING";
                InverterCard.BorderBrush = new SolidColorBrush(red);
                AnimateLine(AcToInverterLine, slate, forward: true, active: false);
                AnimateLine(InverterToLoadLine, red, forward: true, active: true);
                AnimateLine(BatteryToInverterLine, red, forward: false, active: true);
                break;

            case UpsPowerMode.Testing:
                CoreModeText.Text = "Self-Test";
                CoreSubText.Text = "Testing Battery Under Load";
                BatteryStatusText.Text = "Discharging (Test)";
                InverterCard.BorderBrush = new SolidColorBrush(sky);
                AnimateLine(AcToInverterLine, slate, forward: true, active: false);
                AnimateLine(InverterToLoadLine, sky, forward: true, active: true);
                AnimateLine(BatteryToInverterLine, sky, forward: false, active: true);
                break;

            case UpsPowerMode.Fault:
                CoreModeText.Text = "UPS Fault";
                CoreSubText.Text = "Check UPS Hardware";
                BatteryStatusText.Text = "Fault Condition";
                InverterCard.BorderBrush = new SolidColorBrush(red);
                AnimateLine(AcToInverterLine, red, forward: true, active: false);
                AnimateLine(InverterToLoadLine, red, forward: true, active: false);
                AnimateLine(BatteryToInverterLine, red, forward: true, active: false);
                break;

            default:
                CoreModeText.Text = "Disconnected";
                CoreSubText.Text = "Waiting for USB HID";
                BatteryStatusText.Text = "No Telemetry";
                InverterCard.BorderBrush = new SolidColorBrush(slate);
                AnimateLine(AcToInverterLine, slate, forward: true, active: false);
                AnimateLine(InverterToLoadLine, slate, forward: true, active: false);
                AnimateLine(BatteryToInverterLine, slate, forward: true, active: false);
                break;
        }
    }

    private static void AnimateLine(Line line, Color color, bool forward, bool active)
    {
        line.Stroke = new SolidColorBrush(color);
        if (!active)
        {
            line.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            line.Opacity = 0.35;
            return;
        }

        line.Opacity = 1.0;
        var anim = new DoubleAnimation
        {
            From = forward ? 10 : 0,
            To = forward ? 0 : 10,
            Duration = TimeSpan.FromSeconds(0.8),
            RepeatBehavior = RepeatBehavior.Forever
        };
        line.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
    }
}
