using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ProlinkUps.App.Services;
using ProlinkUps.Core.Models;
using Color = System.Windows.Media.Color;

namespace ProlinkUps.App.Converters;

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
    private static readonly SolidColorBrush Emerald = Freeze(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Amber = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Red = Freeze(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush Sky = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush Slate = Freeze(Color.FromRgb(100, 116, 139));

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => Emerald,
                UpsPowerMode.AvrBoostBuck => Amber,
                UpsPowerMode.OnBattery => Red,
                UpsPowerMode.Fault => Red,
                UpsPowerMode.Testing => Sky,
                _ => Slate
            }
            : Slate;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class PowerModeToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is UpsPowerMode mode
            ? mode switch
            {
                UpsPowerMode.Online => Color.FromRgb(16, 185, 129),
                UpsPowerMode.AvrBoostBuck => Color.FromRgb(245, 158, 11),
                UpsPowerMode.OnBattery => Color.FromRgb(239, 68, 68),
                UpsPowerMode.Fault => Color.FromRgb(239, 68, 68),
                UpsPowerMode.Testing => Color.FromRgb(56, 189, 248),
                _ => Color.FromRgb(100, 116, 139)
            }
            : Color.FromRgb(100, 116, 139);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BatteryPercentToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Emerald = Freeze(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Amber = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Red = Freeze(Color.FromRgb(239, 68, 68));

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var pct = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        if (pct >= 50) return Emerald;
        if (pct >= 25) return Amber;
        return Red;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LoadPercentToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Sky = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush Amber = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Red = Freeze(Color.FromRgb(239, 68, 68));

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var pct = System.Convert.ToDouble(value ?? 0, CultureInfo.InvariantCulture);
        if (pct < 60) return Sky;
        if (pct < 80) return Amber;
        return Red;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush InfoBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush WarnBrush = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush CritBrush = Freeze(Color.FromRgb(239, 68, 68));

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is EventSeverity sev
            ? sev switch
            {
                EventSeverity.Critical => CritBrush,
                EventSeverity.Warning => WarnBrush,
                _ => InfoBrush
            }
            : InfoBrush;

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
