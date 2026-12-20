using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ChurchLive.App.ViewModels;

namespace ChurchLive.App;

/// <summary>Maps <see cref="Health"/> to the status dot colours (green / amber / red / grey).</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        Health.Ok => Application.Current.Resources["GreenBrush"],
        Health.Warning => Application.Current.Resources["AmberBrush"],
        Health.Error => Application.Current.Resources["RedBrush"],
        _ => Application.Current.Resources["OffBrush"],
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>True when both bound values are equal (used to highlight the active transition duration).</summary>
public sealed class EqualityMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        => values.Length == 2 && Equals(values[0], values[1]);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class SecondsLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double d ? d.ToString("0.0", CultureInfo.InvariantCulture) + "s" : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
