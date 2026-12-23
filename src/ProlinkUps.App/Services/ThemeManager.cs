using System.Windows;
using ProlinkUps.Core.Models;
using Wpf.Ui.Appearance;

namespace ProlinkUps.App.Services;

public sealed record ThemePalette(
    AppThemeMode EffectiveTheme,
    bool IsLight,
    string AppCanvasHex,
    string ChartFigureBgHex,
    string ChartDataBgHex,
    string ChartTextHex,
    string ChartMutedHex,
    string ChartGridHex,
    string ChartLegendBgHex,
    string ChartLegendOutlineHex,
    string ChartCrosshairHex,
    string EmeraldHex,
    string CyanHex,
    string VioletHex,
    string AmberHex,
    string RedHex,
    string SlateHex);

/// <summary>
/// Centralizes application theme switching across WPF-UI chrome, custom DynamicResource token dictionaries,
/// ScottPlot 5 charts, 3D PowerFlowDiagram, radial gauges, and modal windows.
/// </summary>
public static class ThemeManager
{
    private const string ThemeDictionaryPrefix = "Themes/Theme.";

    private static readonly ThemePalette DarkPalette = new(
        EffectiveTheme: AppThemeMode.Dark,
        IsLight: false,
        AppCanvasHex: "#080B0F",
        ChartFigureBgHex: "#11161D",
        ChartDataBgHex: "#0B1016",
        ChartTextHex: "#94A3B8",
        ChartMutedHex: "#64748B",
        ChartGridHex: "#1C242F",
        ChartLegendBgHex: "#161D26",
        ChartLegendOutlineHex: "#293545",
        ChartCrosshairHex: "#94A3B8",
        EmeraldHex: "#10B981",
        CyanHex: "#38BDF8",
        VioletHex: "#A78BFA",
        AmberHex: "#F59E0B",
        RedHex: "#EF4444",
        SlateHex: "#64748B");

    private static readonly ThemePalette LightPalette = new(
        EffectiveTheme: AppThemeMode.Light,
        IsLight: true,
        AppCanvasHex: "#F1F5F9",
        ChartFigureBgHex: "#FFFFFF",
        ChartDataBgHex: "#F8FAFC",
        ChartTextHex: "#475569",
        ChartMutedHex: "#94A3B8",
        ChartGridHex: "#E2E8F0",
        ChartLegendBgHex: "#FFFFFF",
        ChartLegendOutlineHex: "#CBD5E1",
        ChartCrosshairHex: "#64748B",
        EmeraldHex: "#059669",
        CyanHex: "#0284C7",
        VioletHex: "#7C3AED",
        AmberHex: "#D97706",
        RedHex: "#DC2626",
        SlateHex: "#64748B");

    private static readonly ThemePalette GraphiteAmberPalette = new(
        EffectiveTheme: AppThemeMode.EmeraldDark,
        IsLight: false,
        AppCanvasHex: "#0A0B0E",
        ChartFigureBgHex: "#14161B",
        ChartDataBgHex: "#0F1116",
        ChartTextHex: "#9CA3AF",
        ChartMutedHex: "#6B7280",
        ChartGridHex: "#232730",
        ChartLegendBgHex: "#1B1E25",
        ChartLegendOutlineHex: "#343A47",
        ChartCrosshairHex: "#FBBF24",
        EmeraldHex: "#F59E0B",
        CyanHex: "#38BDF8",
        VioletHex: "#A78BFA",
        AmberHex: "#F59E0B",
        RedHex: "#EF4444",
        SlateHex: "#6B7280");

    private static readonly ThemePalette MidnightSlatePalette = new(
        EffectiveTheme: AppThemeMode.MidnightSlate,
        IsLight: false,
        AppCanvasHex: "#080D18",
        ChartFigureBgHex: "#101828",
        ChartDataBgHex: "#0B1222",
        ChartTextHex: "#94A3B8",
        ChartMutedHex: "#64748B",
        ChartGridHex: "#1E2D4A",
        ChartLegendBgHex: "#162136",
        ChartLegendOutlineHex: "#2E456E",
        ChartCrosshairHex: "#7DD3FC",
        EmeraldHex: "#10B981",
        CyanHex: "#38BDF8",
        VioletHex: "#818CF8",
        AmberHex: "#F59E0B",
        RedHex: "#F43F5E",
        SlateHex: "#64748B");

    public static AppThemeMode RequestedMode { get; private set; } = AppThemeMode.Dark;
    public static ThemePalette CurrentPalette { get; private set; } = DarkPalette;

    public static event Action<ThemePalette>? ThemeChanged;

    public static AppThemeMode ResolveEffectiveTheme(AppThemeMode mode) =>
        mode == AppThemeMode.System
            ? (ApplicationThemeManager.GetSystemTheme() == SystemTheme.Light ? AppThemeMode.Light : AppThemeMode.Dark)
            : mode;

    public static ThemePalette GetPalette(AppThemeMode effectiveTheme) => effectiveTheme switch
    {
        AppThemeMode.Light => LightPalette,
        AppThemeMode.EmeraldDark => GraphiteAmberPalette,
        AppThemeMode.MidnightSlate => MidnightSlatePalette,
        _ => DarkPalette
    };

    public static string GetThemeDisplayName(AppThemeMode mode) => mode switch
    {
        AppThemeMode.System => "System Default",
        AppThemeMode.Dark => "Obsidian Emerald (Dark)",
        AppThemeMode.Light => "Daylight Mint (Light)",
        AppThemeMode.EmeraldDark => "Graphite Amber (Dark)",
        AppThemeMode.MidnightSlate => "Midnight Slate (Dark)",
        _ => mode.ToString()
    };

    public static void ApplyTheme(AppThemeMode mode)
    {
        RequestedMode = mode;
        var effective = ResolveEffectiveTheme(mode);
        var palette = GetPalette(effective);
        CurrentPalette = palette;

        var wpfUiTheme = palette.IsLight ? ApplicationTheme.Light : ApplicationTheme.Dark;
        var accentColor = effective switch
        {
            AppThemeMode.Light => System.Windows.Media.Color.FromRgb(5, 150, 105),
            AppThemeMode.EmeraldDark => System.Windows.Media.Color.FromRgb(245, 158, 11),
            AppThemeMode.MidnightSlate => System.Windows.Media.Color.FromRgb(56, 189, 248),
            _ => System.Windows.Media.Color.FromRgb(16, 185, 129)
        };

        // Update accent FIRST, then apply WPF-UI theme, then re-apply accent & swap custom tokens
        // so WPF-UI Primary buttons and ToggleSwitches never lag by one theme switch.
        ApplicationAccentColorManager.Apply(accentColor, wpfUiTheme);
        ApplicationThemeManager.Apply(wpfUiTheme, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);
        ApplicationAccentColorManager.Apply(accentColor, wpfUiTheme);

        SwapThemeDictionary(effective);
        ThemeChanged?.Invoke(palette);
    }

    private static void SwapThemeDictionary(AppThemeMode effective)
    {
        var app = System.Windows.Application.Current;
        if (app == null)
            return;

        var uriString = effective switch
        {
            AppThemeMode.Light => "Themes/Theme.Light.xaml",
            AppThemeMode.EmeraldDark => "Themes/Theme.EmeraldDark.xaml",
            AppThemeMode.MidnightSlate => "Themes/Theme.MidnightSlate.xaml",
            _ => "Themes/Theme.Dark.xaml"
        };

        var merged = app.Resources.MergedDictionaries;
        var existingIndex = -1;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var src = merged[i].Source?.OriginalString;
            if (!string.IsNullOrEmpty(src) && src.Contains(ThemeDictionaryPrefix, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                merged.RemoveAt(i);
            }
        }

        var dict = new ResourceDictionary
        {
            Source = new Uri(uriString, UriKind.Relative)
        };

        if (existingIndex >= 0 && existingIndex <= merged.Count)
            merged.Insert(existingIndex, dict);
        else
            merged.Add(dict);
    }
}
