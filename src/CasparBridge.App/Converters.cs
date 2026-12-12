using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CasparBridge.App.ViewModels;
using CasparBridge.Core.Config;

namespace CasparBridge.App;

/// <summary><see cref="Health"/> → theme brush (Ok, Warn, Error, Off).</summary>
public sealed class HealthBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.FindResource(value switch
        {
            Health.Ok => "Ok",
            Health.Warning => "Warn",
            Health.Error => "Error",
            _ => "Off",
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool → brush: true → the resource named in ConverterParameter (default "Ok"), false → "Off".</summary>
public sealed class FlagBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.FindResource(value is true ? parameter as string ?? "Ok" : "Off");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool → brush for text: true → the resource named in ConverterParameter, false → normal text colour.</summary>
public sealed class HighlightBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.FindResource(value is true ? parameter as string ?? "Error" : "Fg");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Visible when the value is a non-empty string or a non-empty collection (or true); collapsed otherwise.</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            string s => string.IsNullOrWhiteSpace(s),
            int n => n == 0,
            bool b => !b,
            null => true,
            _ => false,
        } ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary><see cref="DmxProtocol"/> → "sACN" / "Art-Net".</summary>
public sealed class ProtocolNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            DmxProtocol.Sacn => "sACN",
            DmxProtocol.ArtNet => "Art-Net",
            _ => value?.ToString() ?? "",
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}