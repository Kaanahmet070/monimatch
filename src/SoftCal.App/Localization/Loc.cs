using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows.Markup;

namespace SoftCal.App.Localization;

/// <summary>
/// The app's on-screen text. Turkish is the default language; English is the neutral fallback that every key must have
/// (Strings.resx), so a key missing from a translation still shows readable text. The language is chosen once at start:
/// the <c>SOFTCAL_LANG</c> environment variable, else the first line of <c>language.txt</c> in the app's data folder,
/// else Turkish. Only the UI culture changes: numbers in measurement data stay culture-invariant.
/// </summary>
internal static partial class Loc
{
    public const string DefaultLanguage = "tr";

    /// <summary>The name people see. The texts, the code and the data folders keep the original project's name, SoftCal:
    /// what an earlier version installed must still be found, and its phone app is still called SoftCal Camera.</summary>
    public const string ProductName = "Monimatch";

    public static readonly IReadOnlyList<string> SupportedLanguages = ["tr", "en", "de", "es"];

    /// <summary>A language's own name for itself: "Türkçe", "Deutsch".</summary>
    public static string NativeName(string language)
    {
        var culture = CultureInfo.GetCultureInfo(language);
        return culture.TextInfo.ToUpper(culture.NativeName[0]) + culture.NativeName[1..];
    }

    private static readonly ResourceManager Resources = new("SoftCal.App.Localization.Strings", typeof(Loc).Assembly);

    /// <summary>The language the UI uses, e.g. "tr" or "en".</summary>
    public static string Language { get; private set; } = DefaultLanguage;

    /// <summary>The culture of <see cref="Language"/>, for on-screen text and the numbers in it.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(DefaultLanguage);

    /// <summary>Picks the language and sets the UI culture of this and every later thread.</summary>
    public static void Initialize(string? environmentValue, string? languageFile)
    {
        Language = Choose(environmentValue, ReadFirstLine(languageFile));
        Culture = CultureInfo.GetCultureInfo(Language);
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    /// <summary>The first supported language among the environment value and the file's, else the default.</summary>
    internal static string Choose(string? environmentValue, string? fileValue)
    {
        foreach (var candidate in new[] { environmentValue, fileValue })
        {
            var normalized = candidate?.Trim().ToLowerInvariant();
            if (normalized is not null && normalized.Length >= 2 && SupportedLanguages.Contains(normalized[..2]))
            {
                return normalized[..2];
            }
        }

        return DefaultLanguage;
    }

    /// <summary>The text for <paramref name="key"/> in the UI language; the key itself in brackets if no resource has it
    /// (a test keeps that from shipping).</summary>
    public static string T(string key) => Lookup(key, Culture) is { } text ? Named(text) : $"[{key}]";

    /// <summary>The text with <see cref="ProductName"/> for "SoftCal", except in "SoftCal Camera" and in folder names.
    /// Turkish suffixes follow the last vowel and the hard ending of the name: SoftCal'dan, Monimatch'ten.</summary>
    internal static string Named(string text) =>
        OriginalName().Replace(text, m => ProductName + (m.Groups[1].Success ? "'" + Suffix(m.Groups[1].Value) : string.Empty));

    private static string Suffix(string afterSoftCal) => afterSoftCal switch
    {
        "ın" => "in",
        "ınkini" => "inkini",
        "ı" => "i",
        "a" => "e",
        "da" => "te",
        "dan" => "ten",
        _ => afterSoftCal,
    };

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\\\w])SoftCal(?! Camera|[\w.])(?:'(\w+))?|(?<![\\\w])SoftCal(?=\.(?:\s|$))")]
    private static partial System.Text.RegularExpressions.Regex OriginalName();

    /// <summary>The text for <paramref name="key"/> in a given culture, or null.</summary>
    internal static string? Lookup(string key, CultureInfo culture) => Resources.GetString(key, culture);

    /// <summary>The text for <paramref name="key"/> with {0}, {1}… filled in, numbers formatted for the UI language.</summary>
    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>The text with its first letter capitalized by the UI language's rules ("ı" → "I", "i" → "İ" in Turkish).</summary>
    public static string Capitalized(string text) =>
        string.IsNullOrEmpty(text) ? text : Culture.TextInfo.ToUpper(text[0]) + text[1..];

    internal static ResourceSet? Set(CultureInfo culture) => Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false);

    /// <summary>
    /// Text made in English by the engine (SoftCal.Core, SoftCal.Windows: kept English for logs, reports and their tests),
    /// shown in the UI language. Every resource whose key starts with <c>En_</c> holds such an English text, exactly, as its
    /// neutral value; a {0}… in it matches any text there, carried into the translation. Text with no such resource is
    /// shown as it is.
    /// </summary>
    public static string FromEnglish(string? english)
    {
        if (string.IsNullOrEmpty(english) || Language == "en")
        {
            return Named(english ?? string.Empty);
        }

        foreach (var (key, pattern) in EnglishPatterns.Value)
        {
            if (pattern.Match(english) is { Success: true } match)
            {
                return F(key, [.. match.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).Select(g => (object?)FromEnglish(g.Value))]);
            }
        }

        return english;
    }

    /// <summary>
    /// <see cref="FromEnglish"/> for a message made of several sentences joined by spaces (e.g. a calibration check):
    /// first as a whole, then sentence by sentence (a sentence ends with "." before a capital or a quote).
    /// </summary>
    public static string FromEnglishSentences(string? english)
    {
        var whole = FromEnglish(english);
        if (!ReferenceEquals(whole, english) || string.IsNullOrEmpty(english) || Language == "en")
        {
            return whole;
        }

        return string.Join(" ", SentenceBreak().Split(english).Select(FromEnglish));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=\.) (?=['A-Z])")]
    private static partial System.Text.RegularExpressions.Regex SentenceBreak();

    private static readonly Lazy<List<(string Key, System.Text.RegularExpressions.Regex Pattern)>> EnglishPatterns = new(() =>
    {
        var patterns = new List<(string, System.Text.RegularExpressions.Regex)>();
        foreach (System.Collections.DictionaryEntry entry in Set(CultureInfo.InvariantCulture)!)
        {
            if (entry.Key is string key && key.StartsWith("En_", StringComparison.Ordinal) && entry.Value is string english)
            {
                // "The {0} color filter is on." → ^The (.*?) color filter is on\.$
                var regex = System.Text.RegularExpressions.Regex.Replace(
                    System.Text.RegularExpressions.Regex.Escape(english).Replace(@"\{", "{", StringComparison.Ordinal),
                    @"\{\d+\}",
                    "(.*?)");
                patterns.Add((key, new System.Text.RegularExpressions.Regex("^" + regex + "$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)));
            }
        }

        // Exact texts before templates, longer templates before shorter, so the most specific one wins.
        return [.. patterns.OrderBy(p => p.Item2.ToString().Contains("(.*?)", StringComparison.Ordinal)).ThenByDescending(p => p.Item2.ToString().Length)];
    });

    private static string? ReadFirstLine(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.ReadLines(path).FirstOrDefault() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>On-screen text in XAML: <c>Text="{loc:Tr Main_Measure}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
