using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ProlinkUps.App.Converters;

internal static class ThemeBrushHelper
{
    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static SolidColorBrush Solid(string hex)
    {
        var b = new SolidColorBrush(Parse(hex));
        b.Freeze();
        return b;
    }

    public static SolidColorBrush Tinted(string hex, byte alpha)
    {
        var c = Parse(hex);
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Collapsed;
}

public sealed class PowerModeToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var hex = value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => p.EmeraldHex,
                UpsPowerMode.AvrBoostBuck => p.AmberHex,
                UpsPowerMode.OnBattery => p.RedHex,
                UpsPowerMode.Fault => p.RedHex,
                UpsPowerMode.Testing => p.CyanHex,
                _ => p.SlateHex
            }
            : p.SlateHex;
        return ThemeBrushHelper.Solid(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PowerModeToSoftBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var hex = value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => p.EmeraldHex,
                UpsPowerMode.AvrBoostBuck => p.AmberHex,
                UpsPowerMode.OnBattery => p.RedHex,
                UpsPowerMode.Fault => p.RedHex,
                UpsPowerMode.Testing => p.CyanHex,
                _ => p.SlateHex
            }
            : p.SlateHex;
        return ThemeBrushHelper.Tinted(hex, p.IsLight ? (byte)32 : (byte)38);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PowerModeToBorderBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var hex = value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => p.EmeraldHex,
                UpsPowerMode.AvrBoostBuck => p.AmberHex,
                UpsPowerMode.OnBattery => p.RedHex,
                UpsPowerMode.Fault => p.RedHex,
                UpsPowerMode.Testing => p.CyanHex,
                _ => p.SlateHex
            }
            : p.SlateHex;
        return ThemeBrushHelper.Tinted(hex, 110);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PowerModeToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var hex = value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => p.EmeraldHex,
                UpsPowerMode.AvrBoostBuck => p.AmberHex,
                UpsPowerMode.OnBattery => p.RedHex,
                UpsPowerMode.Fault => p.RedHex,
                UpsPowerMode.Testing => p.CyanHex,
                _ => p.SlateHex
            }
            : p.SlateHex;
        return ThemeBrushHelper.Parse(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryPercentToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var pct = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        if (pct >= 50) return ThemeBrushHelper.Solid(p.EmeraldHex);
        if (pct >= 25) return ThemeBrushHelper.Solid(p.AmberHex);
        return ThemeBrushHelper.Solid(p.RedHex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LoadPercentToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var pct = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        if (pct < 60) return ThemeBrushHelper.Solid(p.CyanHex);
        if (pct < 80) return ThemeBrushHelper.Solid(p.AmberHex);
        return ThemeBrushHelper.Solid(p.RedHex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = ThemeManager.CurrentPalette;
        var hex = value is EventSeverity sev
            ? sev switch
            {
                EventSeverity.Critical => p.RedHex,
                EventSeverity.Warning => p.AmberHex,
                _ => p.CyanHex
            }
            : p.CyanHex;
        return ThemeBrushHelper.Solid(hex);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ThemeModeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AppThemeMode mode
            ? ThemeManager.GetThemeDisplayName(mode)
            : value?.ToString() ?? string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StringEqualsToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter?.ToString() ?? System.Windows.Data.Binding.DoNothing : System.Windows.Data.Binding.DoNothing;
}

public sealed class EnumEqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EnumEqualsToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is true && parameter != null && targetType.IsEnum)
            return Enum.Parse(targetType, parameter.ToString()!, ignoreCase: true);
        return System.Windows.Data.Binding.DoNothing;
    }
}
