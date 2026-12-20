using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using ChurchLive.App.ViewModels;

namespace ChurchLive.App;

/// <summary>Maps <see cref="Health"/> to the status dot colours (green / amber / red / grey).</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    public static readonly HealthToBrushConverter Instance = new();

    private static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#22C55E"));
    private static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly IBrush Error = new SolidColorBrush(Color.Parse("#EF4444"));
    private static readonly IBrush Off = new SolidColorBrush(Color.Parse("#5B626C"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        Health.Ok => Ok,
        Health.Warning => Warning,
        Health.Error => Error,
        _ => Off,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
