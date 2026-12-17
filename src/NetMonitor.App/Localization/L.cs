using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace NetMonitor.App.Localization;

/// <summary>
/// Access to the UI strings in <c>Strings/{en-US,es}/Resources.resw</c>.
///
/// XAML text uses x:Uid against the same file; this class is for the strings
/// that live in C# (ViewModel status messages). The language is fixed before
/// the first <see cref="ResourceLoader"/> is created (App applies
/// ApplicationLanguages in its constructor), so one loader is enough.
///
/// Uses MRT Core: the UWP <c>Windows.ApplicationModel.Resources</c> loader
/// does not work in an unpackaged WinUI 3 app.
/// </summary>
internal static class L
{
    private static ResourceLoader? _loader;

    private static ResourceLoader Loader => _loader ??= new ResourceLoader();

    /// <summary>
    /// Localized string by key. Throws if the key is missing from the PRI; the
    /// parity tests keep both .resw files in sync with every key used here.
    /// </summary>
    public static string Get(string key) => Loader.GetString(key);

    /// <summary>Localized format string applied to the given arguments.</summary>
    public static string Format(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
