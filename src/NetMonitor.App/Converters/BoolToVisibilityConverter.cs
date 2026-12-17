using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace NetMonitor.App.Converters;

/// <summary>
/// bool -&gt; Visibility, with an optional inversion for "show when false" cases such
/// as an empty-state message. WinUI ships no built-in converter for this.
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var flag = value is true;
        if (Invert)
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        var visible = value is Visibility.Visible;
        return Invert ? !visible : visible;
    }
}
