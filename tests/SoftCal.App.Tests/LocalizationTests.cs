using System.Collections;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using SoftCal.App.Localization;
using Xunit;

namespace SoftCal.App.Tests;

/// <summary>The on-screen text: every key in every language, the same placeholders, and no key used that is missing.</summary>
public sealed partial class LocalizationTests
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr");

    public static TheoryData<string> Translations => [.. Loc.SupportedLanguages.Where(l => l != "en")];

    private static Dictionary<string, string> Entries(CultureInfo culture)
    {
        var set = Loc.Set(culture) ?? throw new InvalidOperationException($"No resources for '{culture.Name}'.");
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in set)
        {
            entries[(string)entry.Key] = (string)entry.Value!;
        }

        return entries;
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_english_text_has_a_translation_and_back(string language)
    {
        var english = Entries(CultureInfo.InvariantCulture);
        var translated = Entries(CultureInfo.GetCultureInfo(language));

        english.Should().NotBeEmpty();
        translated.Keys.Should().BeEquivalentTo(english.Keys);
        translated.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Translations_keep_the_placeholders(string language)
    {
        var english = Entries(CultureInfo.InvariantCulture);
        var translated = Entries(CultureInfo.GetCultureInfo(language));
        var mismatched = english
            .Where(e => !Placeholders(e.Value).SetEquals(Placeholders(translated[e.Key])))
            .Select(e => e.Key)
            .ToList();

        mismatched.Should().BeEmpty();
    }

    [Fact]
    public void Every_key_used_in_the_app_exists()
    {
        var known = Entries(CultureInfo.InvariantCulture).Keys.ToHashSet(StringComparer.Ordinal);
        var app = Path.Combine(RepositoryRoot(), "src", "SoftCal.App");
        var used = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => UsedKey().Matches(File.ReadAllText(f)).Select(m => m.Groups["key"].Value))
            .ToHashSet(StringComparer.Ordinal);

        used.Should().NotBeEmpty();
        used.Where(k => !known.Contains(k)).Should().BeEmpty();
    }

    [Fact]
    public void Turkish_is_shown_by_default()
    {
        Loc.Lookup("Main_NextButton_Content", Turkish).Should().Be("İleri");
        Loc.Lookup("Main_NextButton_Content", CultureInfo.InvariantCulture).Should().Be("Next");
    }

    [Theory]
    [InlineData(null, null, "tr")]
    [InlineData("en", null, "en")]
    [InlineData("EN-us", null, "en")]
    [InlineData(null, "en", "en")]
    [InlineData("fr", "en", "en")]
    [InlineData("de-AT", "en", "de")]
    [InlineData("tr", "en", "tr")]
    [InlineData("  ", "xx", "tr")]
    public void The_language_comes_from_the_environment_then_the_file(string? environment, string? file, string expected) =>
        Loc.Choose(environment, file).Should().Be(expected);

    [Theory]
    [InlineData("HDR is on.", "HDR açık.")]
    [InlineData("The grayscale color filter is on.", "Gri tonlama renk filtresi açık.")]
    [InlineData("The NVIDIA overlay is running and may show a pop-up when measuring starts.", "NVIDIA katmanı çalışıyor ve ölçüm başlarken açılır pencere gösterebilir.")]
    [InlineData("Text the app has no translation for.", "Text the app has no translation for.")]
    public void Engine_texts_are_shown_in_turkish(string english, string turkish) =>
        Loc.FromEnglish(english).Should().Be(turkish);

    /// <summary>The pre-measurement checks are made in English by SoftCal.Windows; each text they can show needs an
    /// <c>En_</c> resource, or it would reach the Turkish UI in English.</summary>
    [Fact]
    public void Every_preflight_text_has_a_translation()
    {
        string[] areas = ["Night light", "Color filters", "Power", "Overlays", "Calibration loader", "Calibration curve"];
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "SoftCal.Windows", "OsState", "WindowsColorState.cs"));
        var texts = Literal().Matches(source)
            .Select(m => Interpolation().Replace(m.Groups["text"].Value, "grayscale"))
            .Where(t => t.Contains(' ', StringComparison.Ordinal) && char.IsUpper(t[0]) && !areas.Contains(t) && !t.StartsWith("ms-settings", StringComparison.Ordinal))
            .Where(t => !t.StartsWith('[') && !t.Contains('{', StringComparison.Ordinal) && !t.Contains("→", StringComparison.Ordinal)) // A '{' left means a nested quote cut the literal; the color filter text is checked above.
            .ToList();

        texts.Should().HaveCountGreaterThan(20);
        texts.Where(t => Loc.FromEnglish(t) == t).Should().BeEmpty();
    }

    [Theory]
    [InlineData("SoftCal'ın yükleyicisi SoftCal'dan önce, SoftCal'da.", "Monimatch'in yükleyicisi Monimatch'ten önce, Monimatch'te.")]
    [InlineData(@"Open SoftCal Camera; kept in Pictures\SoftCal by SoftCal.", @"Open SoftCal Camera; kept in Pictures\SoftCal by Monimatch.")]
    public void People_see_the_product_name_and_the_names_of_other_things_stay(string text, string shown) =>
        Loc.Named(text).Should().Be(shown);

    [Theory]
    [InlineData("Raise Brightness to 60 (now 50): codes 0–6 still look the same as black.",
        "Parlaklık ayarını 60 değerine yükselt (şu an 50): 0–6 kodları hâlâ siyahla aynı görünüyor.")]
    [InlineData("Lower Contrast to 50 (now 75): the brightest steps merge in red and blue, so highlight detail is lost.",
        "Kontrast ayarını 50 değerine düşür (şu an 75): en parlak basamaklar birbirine karışıyor (kırmızı ve mavi kanalında), bu yüzden parlak tonlardaki ayrıntı kayboluyor.")]
    [InlineData("Lower Contrast to 50 (now 75): the brightest steps merge, so highlight detail is lost.",
        "Kontrast ayarını 50 değerine düşür (şu an 75): en parlak basamaklar birbirine karışıyor, bu yüzden parlak tonlardaki ayrıntı kayboluyor.")]
    [InlineData("Set Gamma to Gamma 3 so SoftCal can measure it (2 of 5).", "Monimatch ölçebilsin diye Gama ayarını Gamma 3 yap (2/5).")]
    [InlineData("Now matches LS24AG32x; it was greener (14 % less red, 22 % less blue).",
        "Artık LS24AG32x ile eşleşiyor; önceden daha yeşil (%14 daha az kırmızı, %22 daha az mavi) idi.")]
    [InlineData("Now matches LS24AG32x; it was warmer (the same red, 3 % more blue). Set in the User mode.",
        "Artık LS24AG32x ile eşleşiyor; önceden daha sıcak (aynı kırmızı, %3 daha fazla mavi) idi. Kullanıcı modunda ayarlandı.")]
    [InlineData("Codes 0–6 look the same as black, and none of these settings lifts them.",
        "0–6 kodları siyahla aynı görünüyor ve bu ayarların hiçbiri onları ayırmıyor.")]
    [InlineData("Codes 0–6 look the same as black, and none of these settings lifts them, so they were put back.",
        "0–6 kodları siyahla aynı görünüyor ve bu ayarların hiçbiri onları ayırmıyor; bu yüzden geri alındılar.")]
    [InlineData("Highlights still clip at Contrast 40, so Contrast was put back to 75: check the monitor's color mode and the graphics card's range.",
        "Kontrast 40 değerinde parlak tonlar hâlâ kırpılıyor; bu yüzden Kontrast ayarı 75 değerine geri alındı: monitörün renk modunu ve ekran kartının aralığını kontrol et.")]
    [InlineData("Color temperature (R / G / B)", "Renk sıcaklığı (R / G / B)")]
    [InlineData("Put the camera back on the demo monitor: rest it flat against the screen, anywhere inside the outlined area.",
        "Kamerayı yeniden demo monitör ekranına koy: çerçeveli alanın içinde herhangi bir yere, ekrana düz yasla.")]
    public void Advisor_sentences_are_shown_in_turkish(string english, string turkish) =>
        Loc.FromEnglish(english).Should().Be(turkish);

    /// <summary>The advisor's fixed sentences (those with nothing filled in) each need an <c>En_</c> resource, or they
    /// would reach the Turkish result screen in English. Sentences with values are covered by the examples above.</summary>
    [Theory]
    [InlineData("SoftCal.Core", "Advisor", "OsdAdvisor.cs")]
    [InlineData("SoftCal.Core", "Advisor", "SettingsResult.cs")]
    [InlineData("SoftCal.Core", "Advisor", "WhiteMatch.cs")]
    public void Every_fixed_advisor_sentence_has_a_translation(string project, string folder, string file)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", project, folder, file));
        var sentences = FixedSentence().Matches(source)
            .Where(m => !IsLogLine(source, m.Index))
            .Select(m => m.Groups["text"].Value)
            .ToList();

        sentences.Should().NotBeEmpty();
        sentences.Where(t => Loc.FromEnglish(t) == t).Should().BeEmpty();
    }

    /// <summary>The Advanced screens (full report, Windows calibration file, phone link, measuring from a photo): every
    /// fixed sentence the engine shows there, errors included (a phone that does not answer is shown as it is), has an
    /// <c>En_</c> resource. A photo file's format details (a damaged JPEG segment…) stay English after a translated lead.</summary>
    [Theory]
    [InlineData("SoftCal.Core", "Analysis", "DisplayAnalysis.cs", 470)]
    [InlineData("SoftCal.App", "Services", "CalibrationInstaller.cs", 0)]
    [InlineData("SoftCal.Instruments.Phone", "", "PhoneInstrument.cs", 0)]
    [InlineData("SoftCal.Remote", "", "PhoneClient.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "PhotoInspector.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "PhotoImport.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "PhotoSeries.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "CardReader.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "PhotoTone.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "ScreenMatch.cs", 0)]
    [InlineData("SoftCal.Imaging", "", "PairMatch.cs", 0)]
    public void Every_fixed_advanced_screen_sentence_has_a_translation(string project, string folder, string file, int fromLine)
    {
        var lines = File.ReadAllLines(Path.Combine(RepositoryRoot(), "src", project, folder, file));
        var source = string.Join('\n', lines.Skip(fromLine));
        var sentences = FixedSentence().Matches(source)
            .Where(m => !IsProgrammingError(source, m.Index))
            .Select(m => m.Groups["text"].Value)
            .ToList();

        sentences.Should().NotBeEmpty();
        sentences.Where(t => Loc.FromEnglish(t) == t).Should().BeEmpty();
    }

    private static bool IsProgrammingError(string source, int index)
    {
        var start = source.LastIndexOf('\n', index) + 1;
        var line = source[start..index];
        return line.Contains("ArgumentException(", StringComparison.Ordinal) || line.Contains("InvalidOperationException(", StringComparison.Ordinal)
            || line.Contains("PhotoFormatException(", StringComparison.Ordinal)
            || line.Contains("///", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("The graphics card holds the calibration curves (largest difference 12 of 65535). Windows gives apps SoftCal's profile for this display. SoftCal's loader is running, and starts at every sign-in.",
        "Ekran kartında kalibrasyon eğrileri yüklü (en büyük fark 65535'te 12). Windows bu ekran için uygulamalara Monimatch'in profilini veriyor. Monimatch'in yükleyicisi çalışıyor ve her oturum açılışında başlıyor.")]
    [InlineData("Turned on 'Use my settings for this device' for it, so Windows gives apps your profile instead of the system's sRGB.icm.",
        "Bu ekran için 'Bu cihaz için ayarlarımı kullan' açıldı; Windows artık uygulamalara sistemin sRGB.icm profili yerine senin profilini veriyor.")]
    [InlineData("The brightest steps merge in red (from code 250) and blue (from code 248): near-whites take a tint (contrast, or that channel's RGB gain, too high).",
        "En parlak basamaklar kırmızı (250. koddan) ve mavi (248. koddan) kanallarında birleşiyor: beyaza yakın tonlar renk alıyor (kontrast ya da o kanalın RGB kazancı çok yüksek).")]
    [InlineData("Mid-grays are greenish compared with white (4% channel imbalance at code 128).",
        "Orta griler beyaza göre yeşilimsi (128. kodda kanal dengesizliği 4%).")]
    [InlineData("gamma 2.2, neutral grays", "gama 2.2, nötr griler")]
    [InlineData("own tone, grays as they are", "kendi tonu, griler olduğu gibi")]
    [InlineData("bluish (3.1%)", "mavimsi (3.1%)")]
    [InlineData("codes 0–5", "0–5 kodları")]
    [InlineData("The phone did not finish pairing: The phone closed the link.", "Telefon eşleşmeyi bitirmedi: Telefon bağlantıyı kapattı.")]
    [InlineData("Only 2 of the card's 4 corner marks were found: the whole screen must be in the picture.",
        "Kartın 4 köşe işaretinden yalnızca 2 tanesi bulundu: ekranın tamamı fotoğrafa girmeli.")]
    [InlineData("The patch 'lines 1:7 left' is clipped (too bright for the exposure): lower the exposure.",
        "'lines 1:7 left' karesi kırpılmış (bu pozlama için fazla parlak): pozlamayı düşür.")]
    [InlineData("At 6.3 % of white's light the screen is darker than the card's grays reach (its gamma is above 3.0 there).",
        "Beyaz ışığın %6.3 düzeyinde ekran, kartın grilerinden daha karanlık (orada gaması 3.0 değerinin üstünde).")]
    [InlineData("The phone's processing is not known: the gamma is 2.20 if the phone follows the sRGB curve, and between 1.97 and 2.53 for other usual curves; a strongly processed photo can be further off. A ProRAW photo measures it.",
        "Telefonun işleme biçimi bilinmiyor: telefon sRGB eğrisini izliyorsa gama 2.20, başka olağan eğrilerde 1.97 ile 2.53 arası; çok işlenmiş bir fotoğrafta daha da sapabilir. ProRAW fotoğrafla ölçülür.")]
    [InlineData("The pixels could not be read: The DNG uses a compression SoftCal does not read.",
        "Pikseller okunamadı: The DNG uses a compression SoftCal does not read.")]
    public void Advanced_screen_sentences_are_shown_in_turkish(string english, string turkish) =>
        Loc.FromEnglishSentences(english).Should().Be(turkish);

    /// <summary>Lines written only to the measurement log (kept in English, under Details) or thrown as programming
    /// errors are not shown on the result screen.</summary>
    private static bool IsLogLine(string source, int index)
    {
        var start = source.LastIndexOf('\n', index) + 1;
        var line = source[start..index];
        return line.Contains("log?.", StringComparison.Ordinal) || line.Contains("Exception(", StringComparison.Ordinal);
    }

    // A whole sentence in plain quotes (not interpolated): a capital letter, words, a final period.
    [GeneratedRegex(@"(?<![\$\w])""(?<text>[A-Z][^""{}\\]* [^""{}\\]*\.)""")]
    private static partial Regex FixedSentence();

    [GeneratedRegex(@"\$?""(?<text>[^""\\]*)""")]
    private static partial Regex Literal();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Interpolation();

    private static HashSet<string> Placeholders(string text) =>
        [.. Placeholder().Matches(text).Select(m => m.Value)];

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SoftColorCalibrator.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found above the test's folder.");
    }

    [GeneratedRegex(@"\{\d+(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"(?:\{loc:Tr\s+|Loc\.[TF]\(\s*"")(?<key>[A-Za-z0-9_]+)")]
    private static partial Regex UsedKey();
}
