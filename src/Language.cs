using System.Globalization;

namespace CueBar;

/// <summary>Die App spricht die Anzeigesprache von Windows: Deutsch bei deutschem Windows, sonst Englisch.</summary>
public static class Language
{
    static readonly bool German = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    public static string T(string english, string german) => German ? german : english;
}
