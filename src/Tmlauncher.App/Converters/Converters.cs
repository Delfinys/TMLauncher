using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Tmlauncher.Core.Logging;

namespace Tmlauncher.App.Converters;

/// <summary>true → Collapsed, false → Visible.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Collapsed;
}

/// <summary>Пустая строка → Collapsed; Invert=true — наоборот.</summary>
public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var empty = string.IsNullOrWhiteSpace(value as string);
        var visible = Invert ? empty : !empty;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>null → Collapsed; Invert=true — наоборот.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var visible = value is null;
        if (Invert) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Показывает иллюстрацию, только если картинка загружена и доступная ширина не меньше порога.
/// values[0] — ImageSource (null?), values[1] — ActualWidth контейнера (double).
/// </summary>
public sealed class HeroMediaVisibilityConverter : IMultiValueConverter
{
    public double MinWidth { get; set; } = 860;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var hasImage = values.Length > 0 && values[0] is not null;
        var width = values.Length > 1 && values[1] is double d ? d : 0d;
        return hasImage && width >= MinWidth ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool → одна из двух кистей.</summary>
public sealed class BoolToBrushConverter : IValueConverter
{
    public Brush TrueBrush { get; set; } = Brushes.LimeGreen;
    public Brush FalseBrush { get; set; } = Brushes.Gray;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? TrueBrush : FalseBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Размер файла в человекочитаемом виде.</summary>
public sealed class BytesToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var bytes = value switch
        {
            long l => l,
            int i => i,
            _ => 0L
        };

        if (bytes <= 0) return "—";
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {units[unit]}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>12345 → 12.3K.</summary>
public sealed class CompactNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var number = value switch
        {
            long l => l,
            int i => i,
            _ => 0L
        };

        return number switch
        {
            >= 1_000_000 => $"{number / 1_000_000.0:0.#}M",
            >= 1_000 => $"{number / 1_000.0:0.#}K",
            _ => number.ToString(culture)
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Уровень лога → цвет строки.</summary>
public sealed class LogLevelToBrushConverter : IValueConverter
{
    public Brush InfoBrush { get; set; } = Brushes.Gainsboro;
    public Brush WarnBrush { get; set; } = Brushes.Goldenrod;
    public Brush ErrorBrush { get; set; } = Brushes.IndianRed;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is LogLevel level
            ? level switch
            {
                LogLevel.Warn => WarnBrush,
                LogLevel.Error => ErrorBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
