using MicAnalyzer.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace MicAnalyzer.Converters;

/// <summary>Converts session color index to WPF Color.</summary>
public class IndexToColorConverter : IValueConverter
{
    private static readonly Color[] Colors =
    [
        Color.FromRgb(76,  201, 240),  // 0  #4CC9F0
        Color.FromRgb(247,  37, 133),  // 1  #F72585
        Color.FromRgb(127, 224, 160),  // 2  #7FE0A0
        Color.FromRgb(255, 179,  71),  // 3  #FFB347
        Color.FromRgb(189, 151, 244),  // 4  #BD97F4
        Color.FromRgb(255, 107, 107),  // 5  #FF6B6B
        Color.FromRgb( 67, 229, 160),  // 6  #43E5A0
        Color.FromRgb(255, 215,   0),  // 7  #FFD700
        Color.FromRgb(126, 184, 247),  // 8  #7EB8F7
        Color.FromRgb(255, 159, 212),  // 9  #FF9FD4
        Color.FromRgb(168, 255, 120),  // 10 #A8FF78
        Color.FromRgb(255, 160, 122),  // 11 #FFA07A
        Color.FromRgb( 64, 224, 208),  // 12 #40E0D0
        Color.FromRgb(221, 160, 221),  // 13 #DDA0DD
        Color.FromRgb(240, 230, 140),  // 14 #F0E68C
        Color.FromRgb(135, 206, 235),  // 15 #87CEEB
    ];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int idx) return Colors[idx % Colors.Length];
        return Colors[0];
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => DependencyProperty.UnsetValue;
}

/// <summary>Shows/hides Farina or Wiener parameter panels.</summary>
public class MethodToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is DeconvolutionMethod method && parameter is string expected)
        {
            bool match = method.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase);
            return match ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => DependencyProperty.UnsetValue;
}

/// <summary>
/// Converts linear Hz value to log10 for a slider (and back).
/// Slider range should be set to log10(minHz) to log10(maxHz).
/// </summary>
public class LogFrequencyConverter : IValueConverter
{
    // Hz → log10(Hz)  for slider
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is double hz && hz > 0)
            return Math.Log10(hz);
        return 0.0;
    }

    // log10(Hz) → Hz  from slider
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is double logHz)
            return Math.Pow(10, logHz);
        return 1000.0;
    }
}

/// <summary>null → Collapsed, not-null → Visible.</summary>
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value == null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => DependencyProperty.UnsetValue;
}

/// <summary>Shows/hides any panel by comparing an enum value's ToString() with the ConverterParameter string.</summary>
public class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value != null && parameter is string expected)
        {
            bool match = value.ToString()!.Equals(expected, StringComparison.OrdinalIgnoreCase);
            return match ? Visibility.Visible : Visibility.Collapsed;
        }
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c) => DependencyProperty.UnsetValue;
}

/// <summary>Inverts a bool – True → False, False → True.</summary>
public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is bool b ? !b : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => value is bool b ? !b : DependencyProperty.UnsetValue;
}

/// <summary>Inverts a bool and converts to Visibility – True → Collapsed, False → Visible.</summary>
public class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => value is Visibility v ? v != Visibility.Visible : DependencyProperty.UnsetValue;
}

/// <summary>
/// Two-way converter for binding an int property to a RadioButton's IsChecked.
/// ConverterParameter is the int value this radio represents.
/// Convert:     int == param  → true
/// ConvertBack: true          → param  (false → DependencyProperty.UnsetValue so other buttons are left alone)
/// </summary>
public class IntEqualsConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is int i && p != null && int.TryParse(p.ToString(), out int target) && i == target;

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
    {
        if (value is bool b && b && p != null && int.TryParse(p.ToString(), out int target))
            return target;
        return DependencyProperty.UnsetValue;
    }
}
