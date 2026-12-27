using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GamingVpnOptimizer.Core.Models;

namespace GamingVpnOptimizer.App.Services;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool b = value switch
        {
            bool bv => bv,
            int iv => iv > 0,
            null => false,
            _ => true
        };
        bool invert = string.Equals(parameter?.ToString(), "Invert", StringComparison.OrdinalIgnoreCase);
        if (invert) b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v == Visibility.Visible;
}

public sealed class HealthToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Excellent = new(Color.FromRgb(16, 185, 129)); // Green
    private static readonly SolidColorBrush Good = new(Color.FromRgb(59, 130, 246));      // Blue
    private static readonly SolidColorBrush Average = new(Color.FromRgb(245, 158, 11));   // Yellow
    private static readonly SolidColorBrush Poor = new(Color.FromRgb(239, 68, 68));       // Red
    private static readonly SolidColorBrush Unknown = new(Color.FromRgb(107, 114, 128));  // Gray

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ServerHealthStatus.Excellent => Excellent,
        ServerHealthStatus.Good => Good,
        ServerHealthStatus.Average => Average,
        ServerHealthStatus.Poor => Poor,
        _ => Unknown
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ConnectionStateToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Connected = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Busy = new(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush Failed = new(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush Idle = new(Color.FromRgb(107, 114, 128));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        ConnectionState.Connected => Connected,
        ConnectionState.Scanning or ConnectionState.Connecting or ConnectionState.Verifying or ConnectionState.Reconnecting => Busy,
        ConnectionState.Failed => Failed,
        _ => Idle
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class RegionStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Allowed = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Restricted = new(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush Unknown = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Unverified = new(Color.FromRgb(107, 114, 128));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        RegionAccessStatus.Allowed => Allowed,
        RegionAccessStatus.Restricted => Restricted,
        RegionAccessStatus.Unknown => Unknown,
        _ => Unverified
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class VerificationStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Tested = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Implemented = new(Color.FromRgb(59, 130, 246));
    private static readonly SolidColorBrush External = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush Unsupported = new(Color.FromRgb(148, 163, 184));
    private static readonly SolidColorBrush Failed = new(Color.FromRgb(239, 68, 68));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        FeatureVerificationStatus.Tested => Tested,
        FeatureVerificationStatus.Implemented => Implemented,
        FeatureVerificationStatus.RequiresExternalConfiguration => External,
        FeatureVerificationStatus.Unsupported => Unsupported,
        _ => Failed
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeriesToPointsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var points = new PointCollection();
        if (value is not IEnumerable<double> series)
            return points;

        var list = series.ToList();
        if (list.Count < 2)
            return points;

        double width = 620;
        double height = 120;
        string? p = parameter?.ToString();
        if (string.Equals(p, "Mini", StringComparison.OrdinalIgnoreCase))
        {
            width = 180;
            height = 34;
        }
        else if (!string.IsNullOrWhiteSpace(p) && p.Contains(','))
        {
            var parts = p.Split(',');
            if (parts.Length == 2 && double.TryParse(parts[0], out double pw) && double.TryParse(parts[1], out double ph))
            {
                width = pw;
                height = ph;
            }
        }
        double max = Math.Max(10.0, list.Max() * 1.15);
        double stepX = width / (list.Count - 1);

        for (int i = 0; i < list.Count; i++)
        {
            double x = i * stepX;
            double y = height - (Math.Clamp(list[i], 0, max) / max * (height - 10)) - 5;
            points.Add(new Point(x, y));
        }

        return points;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeriesToAreaPointsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var points = new PointCollection();
        if (value is not IEnumerable<double> series)
            return points;

        var list = series.ToList();
        if (list.Count < 2)
            return points;

        double width = 620;
        double height = 120;
        string? p = parameter?.ToString();
        if (string.Equals(p, "Mini", StringComparison.OrdinalIgnoreCase))
        {
            width = 180;
            height = 34;
        }
        else if (!string.IsNullOrWhiteSpace(p) && p.Contains(','))
        {
            var parts = p.Split(',');
            if (parts.Length == 2 && double.TryParse(parts[0], out double pw) && double.TryParse(parts[1], out double ph))
            {
                width = pw;
                height = ph;
            }
        }
        double max = Math.Max(10.0, list.Max() * 1.15);
        double stepX = width / (list.Count - 1);

        points.Add(new Point(0, height));
        for (int i = 0; i < list.Count; i++)
        {
            double x = i * stepX;
            double y = height - (Math.Clamp(list[i], 0, max) / max * (height - 10)) - 5;
            points.Add(new Point(x, y));
        }
        points.Add(new Point(width, height));

        return points;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class SeriesMaxLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string unit = parameter?.ToString() ?? "ms";
        if (value is not IEnumerable<double> series)
            return $"— {unit}";

        var list = series.ToList();
        if (list.Count == 0)
            return $"— {unit}";

        double peak = Math.Max(1.0, list.Max());
        return $"Peak: {peak:F1} {unit}";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StringEqualsToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Active = new(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush Inactive = new(Color.FromRgb(75, 85, 99));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string actual = value?.ToString() ?? string.Empty;
        string expected = parameter?.ToString() ?? string.Empty;
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) ? Active : Inactive;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

