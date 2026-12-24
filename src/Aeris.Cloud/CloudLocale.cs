using System.Globalization;

namespace Aeris.Cloud;

public static class CloudLocale
{
    static volatile bool isRussian =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

    public static bool IsRussian
    {
        get => isRussian;
        set => isRussian = value;
    }

    internal static string T(string ru, string en) => isRussian ? ru : en;
}
