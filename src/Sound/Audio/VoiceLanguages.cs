using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace OotModStudio.Sound.Audio;

/// The spoken languages of the game's voice banks (NV_<code>_Custom_*; the eight the game ships), and which of them the audio editor lists: the
/// app language's own, plus the ones switched on. A sound that is in no language's bank is always listed.
public static class VoiceLanguages
{
    static readonly string[] AppLanguages = ["en", "ja", "fr", "de", "es", "it", "ko", "zh-Hans", "zh-Hant"];

    /// The game's code, then its name in each of <see cref="AppLanguages"/>.
    static readonly (string Code, string[] Names)[] Table =
    [
        ("USen", ["English (US)", "英語（アメリカ）", "Anglais (États-Unis)", "Englisch (USA)", "Inglés (EE. UU.)", "Inglese (USA)", "영어(미국)", "英语（美国）", "英語（美國）"]),
        ("JPja", ["Japanese", "日本語", "Japonais", "Japanisch", "Japonés", "Giapponese", "일본어", "日语", "日語"]),
        ("EUfr", ["French (France)", "フランス語（フランス）", "Français (France)", "Französisch (Frankreich)", "Francés (Francia)", "Francese (Francia)", "프랑스어(프랑스)", "法语（法国）", "法語（法國）"]),
        ("EUde", ["German", "ドイツ語", "Allemand", "Deutsch", "Alemán", "Tedesco", "독일어", "德语", "德語"]),
        ("EUes", ["Spanish (Spain)", "スペイン語（スペイン）", "Espagnol (Espagne)", "Spanisch (Spanien)", "Español (España)", "Spagnolo (Spagna)", "스페인어(스페인)", "西班牙语（西班牙）", "西班牙語（西班牙）"]),
        ("USes", ["Spanish (Latin America)", "スペイン語（中南米）", "Espagnol (Amérique latine)", "Spanisch (Lateinamerika)", "Español (Latinoamérica)", "Spagnolo (America Latina)", "스페인어(라틴 아메리카)", "西班牙语（拉丁美洲）", "西班牙語（拉丁美洲）"]),
        ("EUit", ["Italian", "イタリア語", "Italien", "Italienisch", "Italiano", "Italiano", "이탈리아어", "意大利语", "義大利語"]),
        ("USpt", ["Portuguese (Brazil)", "ポルトガル語（ブラジル）", "Portugais (Brésil)", "Portugiesisch (Brasilien)", "Portugués (Brasil)", "Portoghese (Brasile)", "포르투갈어(브라질)", "葡萄牙语（巴西）", "葡萄牙語（巴西）"]),
    ];
    static readonly string[] Titles = ["Voice languages", "音声の言語", "Langues des voix", "Sprachausgabe", "Idiomas de las voces", "Lingue delle voci", "음성 언어", "语音语言", "語音語言"];

    public static IReadOnlyList<string> All { get; } = Table.Select(t => t.Code).ToArray();

    static int Column(string appLanguage) => Math.Max(0, Array.IndexOf(AppLanguages, appLanguage));
    public static string Name(string code, string appLanguage) => Table.FirstOrDefault(t => t.Code == code).Names?[Column(appLanguage)] ?? code;
    public static string Title(string appLanguage) => Titles[Column(appLanguage)];

    /// The voice languages that go with an app language: always listed while it is picked.
    public static IReadOnlyList<string> Of(string appLanguage) => appLanguage switch
    {
        "ja" => ["JPja"], "fr" => ["EUfr"], "de" => ["EUde"], "es" => ["EUes", "USes"], "it" => ["EUit"],
        _ => ["USen"],   // English, and the app languages the game has no voices in (Korean, Chinese)
    };

    static volatile HashSet<string>? _shown;

    /// The languages listed from now on; null: every language (the command line, and before the window says).
    public static void Show(IEnumerable<string>? codes) => _shown = codes?.ToHashSet(StringComparer.Ordinal);

    static readonly ConcurrentDictionary<string, string> Banks = new(StringComparer.Ordinal);

    /// A bank's language code, "" for a bank of no language.
    public static string CodeOfBank(string bankPath) =>
        Banks.GetOrAdd(bankPath, p => Regex.Match(AudioCatalog.BankName(p), "^NV_([A-Z]{2}[a-z]{2})_Custom_") is { Success: true } m ? m.Groups[1].Value : "");

    public static bool Shows(AudioEntry e)
    {
        if (_shown is not { } shown) return true;
        bool spoken = false;
        foreach (var bank in e.Banks)
        {
            string code = CodeOfBank(bank);
            if (code.Length == 0 || shown.Contains(code)) return true;
            spoken = true;
        }
        return !spoken;
    }
}
