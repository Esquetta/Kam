using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using System;
using System.Globalization;

namespace SmartVoiceAgent.Ui.Converters;

internal static class OneWayConverter
{
    public static object ConvertBackNoOp() => BindingOperations.DoNothing;
}

/// <summary>
/// Converts bool to a brush from resources based on parameter format "trueResource|falseResource"
/// </summary>
public class BoolToStatusBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isTrue = value is bool b && b;
        
        if (parameter is string param && param.Contains('|'))
        {
            var parts = param.Split('|', 2);
            var resourceKey = isTrue ? parts[0] : parts[1];

            if (TryGetBrushResource(resourceKey, out var brush))
            {
                return brush;
            }
        }

        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return OneWayConverter.ConvertBackNoOp();
    }

    private static bool TryGetBrushResource(string resourceKey, out IBrush brush)
    {
        brush = Brushes.Transparent;
        var application = global::Avalonia.Application.Current;

        if (application?.TryGetResource(resourceKey, application.ActualThemeVariant, out var resource) != true)
        {
            return false;
        }

        if (resource is IBrush resourceBrush)
        {
            brush = resourceBrush;
            return true;
        }

        if (resource is Color color)
        {
            brush = new SolidColorBrush(color);
            return true;
        }

        return false;
    }
}

/// <summary>
/// Converts string to bool - returns true if string is not null or empty
/// </summary>
public class StringIsNotNullOrEmptyConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return !string.IsNullOrWhiteSpace(value?.ToString());
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return OneWayConverter.ConvertBackNoOp();
    }
}

/// <summary>
/// Converts bool to opacity value based on parameter format "trueValue|falseValue"
/// </summary>
public class BoolToOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isTrue = value is bool b && b;
        
        if (parameter is string param && param.Contains('|'))
        {
            var parts = param.Split('|');
            var valueToParse = isTrue ? parts[0] : parts[1];
            if (double.TryParse(valueToParse, out var result))
                return result;
        }
        
        return isTrue ? 1.0 : 0.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return OneWayConverter.ConvertBackNoOp();
    }
}

/// <summary>
/// Compares a string value to a parameter and returns true if they are equal
/// </summary>
public class StringEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value?.ToString()?.Equals(parameter?.ToString(), StringComparison.OrdinalIgnoreCase) ?? false;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return OneWayConverter.ConvertBackNoOp();
    }
}
