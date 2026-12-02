using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using HytaleQA.Core.Models;

namespace HytaleQA.App.Converters;

public sealed class SeverityForegroundConverter : IValueConverter
{
    public static readonly SeverityForegroundConverter Instance = new();

    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#F06A6A"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#E3A84B"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#84A9D6"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IssueSeverity severity
            ? severity switch
            {
                IssueSeverity.Error => ErrorBrush,
                IssueSeverity.Warning => WarningBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityBackgroundConverter : IValueConverter
{
    public static readonly SeverityBackgroundConverter Instance = new();

    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#2A1416"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#261E11"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#141E2B"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IssueSeverity severity
            ? severity switch
            {
                IssueSeverity.Error => ErrorBrush,
                IssueSeverity.Warning => WarningBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityBorderConverter : IValueConverter
{
    public static readonly SeverityBorderConverter Instance = new();

    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#5C2428"));
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.Parse("#57411E"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#29405C"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IssueSeverity severity
            ? severity switch
            {
                IssueSeverity.Error => ErrorBrush,
                IssueSeverity.Warning => WarningBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SeverityTagConverter : IValueConverter
{
    public static readonly SeverityTagConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IssueSeverity severity
            ? severity switch
            {
                IssueSeverity.Error => "Error",
                IssueSeverity.Warning => "Warning",
                _ => "Info"
            }
            : "Info";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class GateBrushConverter : IValueConverter
{
    public static readonly GateBrushConverter Instance = new();

    private static readonly IBrush PassFg = new SolidColorBrush(Color.Parse("#54B87E"));
    private static readonly IBrush PassBg = new SolidColorBrush(Color.Parse("#112419"));
    private static readonly IBrush PassBorder = new SolidColorBrush(Color.Parse("#234F35"));

    private static readonly IBrush FailFg = new SolidColorBrush(Color.Parse("#F06A6A"));
    private static readonly IBrush FailBg = new SolidColorBrush(Color.Parse("#2A1416"));
    private static readonly IBrush FailBorder = new SolidColorBrush(Color.Parse("#5C2428"));

    private static readonly IBrush InfoFg = new SolidColorBrush(Color.Parse("#E3A84B"));
    private static readonly IBrush InfoBg = new SolidColorBrush(Color.Parse("#261E11"));
    private static readonly IBrush InfoBorder = new SolidColorBrush(Color.Parse("#57411E"));

    private static readonly IBrush IdleFg = new SolidColorBrush(Color.Parse("#9E9EA8"));
    private static readonly IBrush IdleBg = new SolidColorBrush(Color.Parse("#1B1B1F"));
    private static readonly IBrush IdleBorder = new SolidColorBrush(Color.Parse("#2E2E35"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value as string ?? "Idle";
        var role = parameter as string ?? "fg";

        return (state, role) switch
        {
            ("Passed", "fg") => PassFg,
            ("Passed", "bg") => PassBg,
            ("Passed", "border") => PassBorder,
            ("Failed", "fg") => FailFg,
            ("Failed", "bg") => FailBg,
            ("Failed", "border") => FailBorder,
            ("Log", "fg") => InfoFg,
            ("Log", "bg") => InfoBg,
            ("Log", "border") => InfoBorder,
            (_, "bg") => IdleBg,
            (_, "border") => IdleBorder,
            _ => IdleFg
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
