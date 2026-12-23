using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ProlinkUps.App.Controls;

public partial class PowerFlowDiagram : System.Windows.Controls.UserControl
{
    private enum SceneVariant { OnlineDark, BatteryDark, OnlineLight }

    private static readonly BitmapImage ImgOnlineDark = LoadPackImage("pack://application:,,,/Assets/scene-online-dark.png");
    private static readonly BitmapImage ImgBatteryDark = LoadPackImage("pack://application:,,,/Assets/scene-battery-dark.png");
    private static readonly BitmapImage ImgOnlineLight = LoadPackImage("pack://application:,,,/Assets/scene-online-light.png");

    private SceneVariant? _currentScene;
    private UpsPowerMode? _lastAnimatedMode;
    private bool _lastAnimatedLight;

    #region DependencyProperties

    public static readonly DependencyProperty PowerModeProperty =
        DependencyProperty.Register(nameof(PowerMode), typeof(UpsPowerMode), typeof(PowerFlowDiagram),
            new PropertyMetadata(UpsPowerMode.Disconnected, OnStateChanged));

    public static readonly DependencyProperty InputVoltageProperty =
        DependencyProperty.Register(nameof(InputVoltage), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty InputFrequencyProperty =
        DependencyProperty.Register(nameof(InputFrequency), typeof(double), typeof(PowerFlowDiagram),
            new PropertyMetadata(0.0, OnStateChanged));

    public static readonly DependencyProperty EstimatedInputWattsProperty =
        DependencyProperty.Register(nameof(EstimatedInputWatts), typeof(double), typeof(PowerFlowDiagram),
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

    public static readonly DependencyProperty EstimatedVAProperty =
        DependencyProperty.Register(nameof(EstimatedVA), typeof(double), typeof(PowerFlowDiagram),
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
            new PropertyMetadata("24V Bank (2×12V 8.2Ah)", OnStateChanged));

    public static readonly DependencyProperty ModelNameProperty =
        DependencyProperty.Register(nameof(ModelName), typeof(string), typeof(PowerFlowDiagram),
            new PropertyMetadata("PRO1201SFCU", OnStateChanged));

    public static readonly DependencyProperty RatedCapacityLabelProperty =
        DependencyProperty.Register(nameof(RatedCapacityLabel), typeof(string), typeof(PowerFlowDiagram),
            new PropertyMetadata("1200 VA / 720 W", OnStateChanged));

    public static readonly DependencyProperty ActionFeedbackProperty =
        DependencyProperty.Register(nameof(ActionFeedback), typeof(string), typeof(PowerFlowDiagram),
            new PropertyMetadata(string.Empty, OnStateChanged));

    public UpsPowerMode PowerMode { get => (UpsPowerMode)GetValue(PowerModeProperty); set => SetValue(PowerModeProperty, value); }
    public double InputVoltage { get => (double)GetValue(InputVoltageProperty); set => SetValue(InputVoltageProperty, value); }
    public double InputFrequency { get => (double)GetValue(InputFrequencyProperty); set => SetValue(InputFrequencyProperty, value); }
    public double EstimatedInputWatts { get => (double)GetValue(EstimatedInputWattsProperty); set => SetValue(EstimatedInputWattsProperty, value); }
    public double OutputVoltage { get => (double)GetValue(OutputVoltageProperty); set => SetValue(OutputVoltageProperty, value); }
    public int LoadPercent { get => (int)GetValue(LoadPercentProperty); set => SetValue(LoadPercentProperty, value); }
    public double EstimatedWatts { get => (double)GetValue(EstimatedWattsProperty); set => SetValue(EstimatedWattsProperty, value); }
    public double EstimatedVA { get => (double)GetValue(EstimatedVAProperty); set => SetValue(EstimatedVAProperty, value); }
    public double BatteryVoltage { get => (double)GetValue(BatteryVoltageProperty); set => SetValue(BatteryVoltageProperty, value); }
    public double BatteryPercent { get => (double)GetValue(BatteryPercentProperty); set => SetValue(BatteryPercentProperty, value); }
    public double EstimatedRuntimeMinutes { get => (double)GetValue(EstimatedRuntimeMinutesProperty); set => SetValue(EstimatedRuntimeMinutesProperty, value); }
    public string BatteryBankLabel { get => (string)GetValue(BatteryBankLabelProperty); set => SetValue(BatteryBankLabelProperty, value); }
    public string ModelName { get => (string)GetValue(ModelNameProperty); set => SetValue(ModelNameProperty, value); }
    public string RatedCapacityLabel { get => (string)GetValue(RatedCapacityLabelProperty); set => SetValue(RatedCapacityLabelProperty, value); }
    public string ActionFeedback { get => (string)GetValue(ActionFeedbackProperty); set => SetValue(ActionFeedbackProperty, value); }

    #endregion

    public PowerFlowDiagram()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            StartAnchorHaloPulse();
            UpdateVisuals(forceFlowRestart: true);
        };
        ThemeManager.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private static BitmapImage LoadPackImage(string uri)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.UriSource = new Uri(uri, UriKind.Absolute);
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private void OnThemeChanged(ThemePalette _)
    {
        Dispatcher.BeginInvoke(() => UpdateVisuals(forceFlowRestart: true));
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PowerFlowDiagram diagram)
            diagram.UpdateVisuals(forceFlowRestart: false);
    }

    private void StartAnchorHaloPulse()
    {
        var pulse = new DoubleAnimation
        {
            From = 0.22,
            To = 0.72,
            Duration = TimeSpan.FromSeconds(1.8),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        HaloAc.BeginAnimation(OpacityProperty, pulse);
        HaloUps.BeginAnimation(OpacityProperty, pulse);
        HaloBatt.BeginAnimation(OpacityProperty, pulse);
        HaloLoad.BeginAnimation(OpacityProperty, pulse);

        var padPulse = new DoubleAnimation
        {
            From = 0.20,
            To = 0.65,
            Duration = TimeSpan.FromSeconds(2.2),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        UpsFloorPadGlow.BeginAnimation(OpacityProperty, padPulse);
    }

    private void UpdateVisuals(bool forceFlowRestart)
    {
        var palette = ThemeManager.CurrentPalette;
        var isLight = palette.IsLight;
        var isBatteryAlert = PowerMode is UpsPowerMode.OnBattery or UpsPowerMode.Fault;

        var emerald = ParseColor(palette.EmeraldHex);
        var cyan = ParseColor(palette.CyanHex);
        var amber = ParseColor(palette.AmberHex);
        var red = ParseColor(palette.RedHex);
        var slate = ParseColor(palette.SlateHex);
        var bgColor = ParseColor(palette.AppCanvasHex);

        // 1. Update 4-Edge Seamless Canvas Vignette Masks
        UpdateEdgeFades(bgColor);

        // 2. Select exact Figma 3D Scene Asset & Pixel-Locked Conduit Geometries
        var targetScene = isLight
            ? SceneVariant.OnlineLight
            : (isBatteryAlert ? SceneVariant.BatteryDark : SceneVariant.OnlineDark);

        if (_currentScene != targetScene)
        {
            _currentScene = targetScene;
            SceneImage.Source = targetScene switch
            {
                SceneVariant.OnlineLight => ImgOnlineLight,
                SceneVariant.BatteryDark => ImgBatteryDark,
                _ => ImgOnlineDark
            };
            ApplySceneGeometries(targetScene);
            forceFlowRestart = true;
        }

        // 3. Update Live Telemetry HUD Readouts
        FeedbackText.Text = ActionFeedback ?? string.Empty;
        HudUpsTitleText.Text = ShortModelName(ModelName);
        HudUpsRatedVal.Text = string.IsNullOrWhiteSpace(RatedCapacityLabel) ? "1200 VA / 720 W" : RatedCapacityLabel;

        HudAcVoltageText.Text = $"{InputVoltage:F1} V";
        HudAcRow1Label.Text = isBatteryAlert ? "Status" : "Frequency";
        HudAcRow1Val.Text = isBatteryAlert ? "Utility Lost" : $"{InputFrequency:F1} Hz";
        HudAcWattsVal.Text = isBatteryAlert ? "0 W" : $"~{EstimatedInputWatts:F0} W";

        HudLoadWattsText.Text = $"~{EstimatedWatts:F0} W";
        HudLoadVoltVal.Text = isBatteryAlert ? $"{OutputVoltage:F1} V (Inv)" : $"{OutputVoltage:F1} V";
        HudLoadMetaVal.Text = $"{LoadPercent}% · ~{EstimatedVA:F0} VA";

        HudBattVoltageText.Text = $"{BatteryVoltage:F1} V";
        HudBattMetaVal.Text = $"{BatteryPercent:F0}% · ~{EstimatedRuntimeMinutes:F0} min";

        // 4. Semantic Status Styling per PowerMode
        Color acCol, upsCol, battCol, loadCol;
        bool acFlowActive, battFlowActive, pcFlowActive, auxFlowActive;
        bool battFlowToUps = false;
        double flowSeconds = LoadPercent >= 65 ? 0.85 : (LoadPercent >= 35 ? 1.1 : 1.35);

        switch (PowerMode)
        {
            case UpsPowerMode.Online:
                TopologyChipText.Text = "Normal Line-Interactive · Bypass";
                HudUpsStateText.Text = "Online";
                HudUpsModeVal.Text = "Pass-Through";
                HudBattStateVal.Text = BatteryPercent >= 99 ? "Float Charged" : "Charging from AC";
                acCol = emerald; upsCol = emerald; battCol = cyan; loadCol = cyan;
                acFlowActive = true; battFlowActive = true; pcFlowActive = true; auxFlowActive = true;
                battFlowToUps = false;
                break;

            case UpsPowerMode.AvrBoostBuck:
                var boost = InputVoltage < OutputVoltage;
                TopologyChipText.Text = boost ? "AVR Boost Regulation Active" : "AVR Buck Regulation Active";
                HudUpsStateText.Text = "AVR Active";
                HudUpsModeVal.Text = boost ? "Boost Reg." : "Buck Reg.";
                HudBattStateVal.Text = "Standby / Float";
                acCol = amber; upsCol = amber; battCol = cyan; loadCol = emerald;
                acFlowActive = true; battFlowActive = true; pcFlowActive = true; auxFlowActive = true;
                battFlowToUps = false;
                break;

            case UpsPowerMode.OnBattery:
                TopologyChipText.Text = "Inverter Supplying Load";
                HudUpsStateText.Text = "Battery";
                HudUpsModeVal.Text = $"Inverter {OutputVoltage:F0}V";
                HudBattStateVal.Text = "DISCHARGING";
                acCol = slate; upsCol = red; battCol = red; loadCol = red;
                acFlowActive = false; battFlowActive = true; pcFlowActive = true; auxFlowActive = true;
                battFlowToUps = true;
                flowSeconds = 0.85;
                break;

            case UpsPowerMode.Testing:
                TopologyChipText.Text = "Battery Self-Test Under Load";
                HudUpsStateText.Text = "Self-Test";
                HudUpsModeVal.Text = "Test Inverter";
                HudBattStateVal.Text = "Discharging (Test)";
                acCol = slate; upsCol = cyan; battCol = cyan; loadCol = cyan;
                acFlowActive = false; battFlowActive = true; pcFlowActive = true; auxFlowActive = true;
                battFlowToUps = true;
                flowSeconds = 0.9;
                break;

            case UpsPowerMode.Fault:
                TopologyChipText.Text = "UPS Hardware Fault Detected";
                HudUpsStateText.Text = "Fault";
                HudUpsModeVal.Text = "Check Hardware";
                HudBattStateVal.Text = "Fault Condition";
                acCol = red; upsCol = red; battCol = red; loadCol = red;
                acFlowActive = false; battFlowActive = false; pcFlowActive = false; auxFlowActive = false;
                break;

            default:
                TopologyChipText.Text = "Waiting for USB HID Telemetry";
                HudUpsStateText.Text = "Offline";
                HudUpsModeVal.Text = "Disconnected";
                HudBattStateVal.Text = "No Telemetry";
                acCol = slate; upsCol = slate; battCol = slate; loadCol = slate;
                acFlowActive = false; battFlowActive = false; pcFlowActive = false; auxFlowActive = false;
                break;
        }

        // Apply Semantic Brushes to HUD Callouts, Leader Lines & Pins
        ApplyCalloutTheme(HudAcCard, HudAcDot, HudAcVoltageText, LeaderAc, PinAc, HaloAc, acCol, isBatteryAlert ? 0.25 : 0.45);
        ApplyCalloutTheme(HudUpsCard, HudUpsDot, HudUpsStateText, LeaderUps, PinUps, HaloUps, upsCol, 0.50);
        ApplyCalloutTheme(HudBattCard, HudBattDot, HudBattVoltageText, LeaderBatt, PinBatt, HaloBatt, battCol, 0.48);
        ApplyCalloutTheme(HudLoadCard, HudLoadDot, HudLoadWattsText, LeaderLoad, PinLoad, HaloLoad, loadCol, 0.48);

        HudBattStateVal.Foreground = new SolidColorBrush(PowerMode == UpsPowerMode.OnBattery ? red : (PowerMode == UpsPowerMode.Online ? emerald : battCol));
        TopologyChipDot.Fill = new SolidColorBrush(upsCol);
        TopologyChip.BorderBrush = new SolidColorBrush(Color.FromArgb(110, upsCol.R, upsCol.G, upsCol.B));
        UpsFloorPadGlow.Stroke = new SolidColorBrush(upsCol);

        // 5. Update Flowing Conduit Animations (avoid restarting animation every poll if mode didn't change)
        if (forceFlowRestart || _lastAnimatedMode != PowerMode || _lastAnimatedLight != isLight)
        {
            _lastAnimatedMode = PowerMode;
            _lastAnimatedLight = isLight;

            var brightAc = BrightenCore(acCol, isLight);
            var brightBatt = BrightenCore(battCol, isLight);
            var brightLoad = BrightenCore(loadCol, isLight);

            ConfigureConduit(AcToUpsGlow, AcToUpsCore, acCol, brightAc, acFlowActive, forward: true, flowSeconds);
            ConfigureConduit(UpsToBattGlow, UpsToBattCore, battCol, brightBatt, battFlowActive, forward: !battFlowToUps, flowSeconds * 1.05);
            ConfigureConduit(UpsToPcGlow, UpsToPcCore, loadCol, brightLoad, pcFlowActive, forward: true, flowSeconds * 0.92);
            ConfigureConduit(AuxBusGlow, AuxBusCore, loadCol, brightLoad, auxFlowActive, forward: true, flowSeconds * 1.12);
        }
    }

    private void ApplySceneGeometries(SceneVariant variant)
    {
        // SceneLayer sits at Canvas.Left=102, Canvas.Top=6 inside 1580x780 StageCanvas.
        // So any (sx, sy) inside 1376x768 maps to (sx + 102, sy + 6) in StageCanvas for leader lines!
        const double ox = 102.0;
        const double oy = 6.0;

        if (variant == SceneVariant.OnlineDark)
        {
            SetPath(AcToUpsGlow, AcToUpsCore, "M 320,268 L 320,322 L 384,361 L 519,283 L 556,304");
            SetPath(UpsToBattGlow, UpsToBattCore, "M 575,451 L 400,552 L 466,590");
            SetPath(UpsToPcGlow, UpsToPcCore, "M 762,424 L 1002,562 L 1030,545");
            SetPath(AuxBusGlow, AuxBusCore, "M 638,608 L 856,481");
            UpsFloorPadGlow.Data = Geometry.Parse("M 555,375 L 502,406 L 646,490 L 892,349 L 838,318");

            // Leader lines start flush on HUD card edges (Ac right=322, Ups left=1220, Batt right=346, Load top=598)
            SetLeader(LeaderAc, PinAc, HaloAc, $"M 322,202 L 384,202 L {330 + ox},{184 + oy}", 330 + ox, 184 + oy);
            SetLeader(LeaderUps, PinUps, HaloUps, $"M 1220,104 L 910,104 L {700 + ox},{178 + oy}", 700 + ox, 178 + oy);
            SetLeader(LeaderBatt, PinBatt, HaloBatt, $"M 346,662 L 502,662 L {495 + ox},{578 + oy}", 495 + ox, 578 + oy);
            SetLeader(LeaderLoad, PinLoad, HaloLoad, $"M 1340,598 L 1340,544 L {1046 + ox},{480 + oy}", 1046 + ox, 480 + oy);
        }
        else if (variant == SceneVariant.BatteryDark)
        {
            SetPath(AcToUpsGlow, AcToUpsCore, "M 320,260 L 320,340 L 180,430");
            SetPath(UpsToBattGlow, UpsToBattCore, "M 776,412 L 852,455 L 622,588");
            SetPath(UpsToPcGlow, UpsToPcCore, "M 786,406 L 912,478 L 955,454");
            SetPath(AuxBusGlow, AuxBusCore, "M 604,648 L 698,704 L 1012,522");
            UpsFloorPadGlow.Data = Geometry.Parse("M 568,342 L 486,392 L 646,486 L 914,330 L 840,288");

            SetLeader(LeaderAc, PinAc, HaloAc, $"M 322,202 L 384,202 L {330 + ox},{175 + oy}", 330 + ox, 175 + oy);
            SetLeader(LeaderUps, PinUps, HaloUps, $"M 1220,104 L 910,104 L {700 + ox},{185 + oy}", 700 + ox, 185 + oy);
            SetLeader(LeaderBatt, PinBatt, HaloBatt, $"M 346,662 L 516,662 L {512 + ox},{578 + oy}", 512 + ox, 578 + oy);
            SetLeader(LeaderLoad, PinLoad, HaloLoad, $"M 1340,598 L 1340,544 L {1040 + ox},{480 + oy}", 1040 + ox, 480 + oy);
        }
        else // SceneVariant.OnlineLight
        {
            SetPath(AcToUpsGlow, AcToUpsCore, "M 358,255 L 358,285 L 402,312 L 354,342 L 538,448 L 588,420");
            SetPath(UpsToBattGlow, UpsToBattCore, "M 588,420 L 456,506 L 566,574");
            SetPath(UpsToPcGlow, UpsToPcCore, "M 760,418 L 888,494 L 888,508 L 966,554 L 1002,532");
            SetPath(AuxBusGlow, AuxBusCore, "M 760,418 L 888,494");
            UpsFloorPadGlow.Data = Geometry.Parse("M 578,358 L 526,390 L 656,466 L 876,338 L 824,308");

            SetLeader(LeaderAc, PinAc, HaloAc, $"M 322,202 L 392,202 L {348 + ox},{175 + oy}", 348 + ox, 175 + oy);
            SetLeader(LeaderUps, PinUps, HaloUps, $"M 1220,104 L 906,104 L {696 + ox},{178 + oy}", 696 + ox, 178 + oy);
            SetLeader(LeaderBatt, PinBatt, HaloBatt, $"M 346,662 L 620,662 L {630 + ox},{588 + oy}", 630 + ox, 588 + oy);
            SetLeader(LeaderLoad, PinLoad, HaloLoad, $"M 1340,598 L 1340,544 L {1026 + ox},{480 + oy}", 1026 + ox, 480 + oy);
        }
    }

    private static void SetPath(Path glow, Path core, string data)
    {
        var geom = Geometry.Parse(data);
        glow.Data = geom;
        core.Data = geom;
    }

    private static void SetLeader(Path leader, Ellipse pin, Ellipse halo, string pathData, double cx, double cy)
    {
        leader.Data = Geometry.Parse(pathData);
        Canvas.SetLeft(pin, cx - pin.Width / 2.0);
        Canvas.SetTop(pin, cy - pin.Height / 2.0);
        Canvas.SetLeft(halo, cx - halo.Width / 2.0);
        Canvas.SetTop(halo, cy - halo.Height / 2.0);
    }

    private static void ConfigureConduit(Path glow, Path core, Color glowColor, Color coreColor, bool active, bool forward, double seconds)
    {
        glow.Stroke = new SolidColorBrush(glowColor);
        core.Stroke = new SolidColorBrush(coreColor);

        if (!active)
        {
            glow.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            core.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            glow.Visibility = Visibility.Collapsed;
            core.Visibility = Visibility.Collapsed;
            return;
        }

        glow.Visibility = Visibility.Visible;
        core.Visibility = Visibility.Visible;

        var dashCycle = 34.0;
        var anim = new DoubleAnimation
        {
            From = forward ? dashCycle : 0.0,
            To = forward ? 0.0 : dashCycle,
            Duration = TimeSpan.FromSeconds(seconds),
            RepeatBehavior = RepeatBehavior.Forever
        };
        glow.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
        core.BeginAnimation(Shape.StrokeDashOffsetProperty, anim);
    }

    private static void ApplyCalloutTheme(Border card, Ellipse dot, TextBlock valueText, Path leader, Ellipse pin, Ellipse halo, Color accent, double borderAlpha)
    {
        var solid = new SolidColorBrush(accent);
        var rim = new SolidColorBrush(Color.FromArgb((byte)(borderAlpha * 255), accent.R, accent.G, accent.B));
        card.BorderBrush = rim;
        dot.Fill = solid;
        valueText.Foreground = solid;
        leader.Stroke = solid;
        pin.Fill = solid;
        halo.Stroke = solid;
    }

    private void UpdateEdgeFades(Color bg)
    {
        var opaque = Color.FromArgb(255, bg.R, bg.G, bg.B);
        var clear = Color.FromArgb(0, bg.R, bg.G, bg.B);

        FadeLeft.Fill = new LinearGradientBrush(opaque, clear, new Point(0, 0.5), new Point(1, 0.5));
        FadeRight.Fill = new LinearGradientBrush(clear, opaque, new Point(0, 0.5), new Point(1, 0.5));
        FadeTop.Fill = new LinearGradientBrush(opaque, clear, new Point(0.5, 0), new Point(0.5, 1));
        FadeBottom.Fill = new LinearGradientBrush(clear, opaque, new Point(0.5, 0), new Point(0.5, 1));
    }

    private static Color BrightenCore(Color c, bool isLight)
    {
        if (isLight)
            return c;
        return Color.FromRgb(
            (byte)Math.Min(255, c.R + 95),
            (byte)Math.Min(255, c.G + 95),
            (byte)Math.Min(255, c.B + 95));
    }

    private static string ShortModelName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "PRO1201SFCU";
        var parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[^1] : name.Trim();
    }

    private static Color ParseColor(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex);
}
