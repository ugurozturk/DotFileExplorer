using System.Globalization;

namespace DotFileExplorer;

internal static class TextFormat
{
    public static string Format(string template, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, template, arguments);

    public static string Count(string singular, string plural, int count) =>
        Format(count == 1 ? singular : plural, count);

    public static string Count(string singular, string plural, int count, int changed) =>
        Format(count == 1 ? singular : plural, count, changed);
}
