using Microsoft.UI.Xaml.Data;
using NetMonitor.Core.Localization;

namespace NetMonitor.App.Converters;

/// <summary>
/// Display-boundary translation for bindings whose value originates in Core:
/// device kinds, event codes and stored event details. Core keeps producing
/// English (heuristics, SQLite history and tests depend on it); this converter
/// maps the value to Spanish right before it renders, and is a no-op in English.
/// </summary>
public sealed class LocalizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
        => value is string text ? CoreText.T(text) : value!;

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => value!;
}
