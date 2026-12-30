using System.Globalization;
using System.Text;

namespace FuFuVrm;

/// <summary>
/// Rule-based mapping from Mandarin pinyin finals to the five VRM lip-sync vowel morph keys
/// (<c>aa</c> / <c>ih</c> / <c>ou</c> / <c>ee</c> / <c>oh</c>).
/// </summary>
/// <remarks>
/// This is a pronunciation spelling table only: it uses no models, no dictionary files, and performs no
/// speech recognition (no ASR). It maps the main vowel (韵腹) of an orthographic pinyin final to the nearest
/// VRM vowel morph: a→aa, o→oh, e→ee, i→ih, u/ü→ou. Tone digits (0-5), combining tone marks, <c>v</c>/<c>u:</c>
/// spellings and the y/w zero-initial spellings are normalized before lookup. A track built with this table
/// is still an estimate unless the caller supplied explicit time + phoneme annotations.
/// </remarks>
public static class SpeechPinyin
{
    public const string VowelAa = "aa";
    public const string VowelIh = "ih";
    public const string VowelOu = "ou";
    public const string VowelEe = "ee";
    public const string VowelOh = "oh";

    private static readonly string[] VrmVowels = [VowelAa, VowelIh, VowelOu, VowelEe, VowelOh];

    private static readonly string[] Initials =
    [
        "zh", "ch", "sh",
        "b", "p", "m", "f", "d", "t", "n", "l", "g", "k", "h", "j", "q", "x", "r", "z", "c", "s"
    ];

    // Orthographic y/w spellings -> underlying final.
    private static readonly Dictionary<string, string> ZeroInitialRewrite = new(StringComparer.Ordinal)
    {
        ["yi"] = "i", ["ya"] = "ia", ["ye"] = "ie", ["yao"] = "iao", ["you"] = "iou",
        ["yan"] = "ian", ["yin"] = "in", ["yang"] = "iang", ["ying"] = "ing", ["yong"] = "iong",
        ["yo"] = "io",
        ["yu"] = "ü", ["yü"] = "ü", ["yue"] = "üe", ["yüe"] = "üe",
        ["yuan"] = "üan", ["yüan"] = "üan", ["yun"] = "ün", ["yün"] = "ün",
        ["wu"] = "u", ["wa"] = "ua", ["wo"] = "uo", ["wai"] = "uai", ["wei"] = "uei",
        ["wan"] = "uan", ["wen"] = "uen", ["wang"] = "uang", ["weng"] = "ueng"
    };

    // Final -> main vowel (韵腹) letter; ü is preserved because j/q/x + u is rewritten to ü before lookup.
    private static readonly Dictionary<string, char> FinalMainVowel = new(StringComparer.Ordinal)
    {
        ["a"] = 'a', ["o"] = 'o', ["e"] = 'e', ["i"] = 'i', ["u"] = 'u', ["ü"] = 'ü',
        ["ai"] = 'a', ["ei"] = 'e', ["ao"] = 'a', ["ou"] = 'o',
        ["an"] = 'a', ["en"] = 'e', ["ang"] = 'a', ["eng"] = 'e', ["ong"] = 'o', ["er"] = 'e',
        ["ia"] = 'a', ["ie"] = 'e', ["iao"] = 'a', ["iou"] = 'o', ["iu"] = 'o',
        ["ian"] = 'a', ["in"] = 'i', ["iang"] = 'a', ["ing"] = 'i', ["iong"] = 'o', ["io"] = 'o',
        ["ua"] = 'a', ["uo"] = 'o', ["uai"] = 'a', ["uei"] = 'e', ["ui"] = 'e',
        ["uan"] = 'a', ["uen"] = 'e', ["un"] = 'e', ["uang"] = 'a', ["ueng"] = 'e',
        ["üe"] = 'e', ["üan"] = 'a', ["ün"] = 'ü', ["ue"] = 'e'
    };

    /// <summary>Gets the five VRM lip-sync vowel morph keys in a stable order.</summary>
    public static IReadOnlyList<string> VrmVowelKeys => VrmVowels;

    /// <summary>Gets whether <paramref name="key"/> is one of the five VRM vowel morph keys.</summary>
    public static bool IsVrmVowel(string? key) => key is not null && Array.IndexOf(VrmVowels, key) >= 0;

    /// <summary>
    /// Maps a pinyin syllable (e.g. <c>ni3</c>, <c>hǎo</c>, <c>lv4</c>, <c>jun1</c>) to a VRM vowel key.
    /// </summary>
    public static bool TryMapSyllable(string? pinyin, out string vrmVowel, out string final)
    {
        vrmVowel = string.Empty;
        final = string.Empty;
        var normalized = Normalize(pinyin);
        if (normalized.Length == 0) return false;

        if (!TryExtractFinal(normalized, out var extracted)) return false;
        if (!FinalMainVowel.TryGetValue(extracted, out var letter)) return false;

        var mapped = MapLetter(letter);
        if (mapped is null) return false;

        final = extracted;
        vrmVowel = mapped;
        return true;
    }

    /// <summary>Maps a pinyin syllable or bare final to a VRM vowel key, or <c>null</c> when unmappable.</summary>
    public static string? MapSyllable(string? pinyin) =>
        TryMapSyllable(pinyin, out var vowel, out _) ? vowel : null;

    /// <summary>Maps a bare pinyin final (or full syllable) to a VRM vowel key, or <c>null</c> when unmappable.</summary>
    public static string? MapFinal(string? final)
    {
        var normalized = Normalize(final);
        if (normalized.Length == 0) return null;
        if (ZeroInitialRewrite.TryGetValue(normalized, out var rewritten)) normalized = rewritten;
        return FinalMainVowel.TryGetValue(normalized, out var letter) ? MapLetter(letter) : null;
    }

    private static string? MapLetter(char letter) => letter switch
    {
        'a' => VowelAa,
        'o' => VowelOh,
        'e' => VowelEe,
        'i' => VowelIh,
        'u' or 'ü' => VowelOu,
        _ => null
    };

    private static bool TryExtractFinal(string normalized, out string final)
    {
        final = string.Empty;
        if (ZeroInitialRewrite.TryGetValue(normalized, out var rewritten))
        {
            final = rewritten;
            return FinalMainVowel.ContainsKey(final);
        }

        var remainder = normalized;
        foreach (var initial in Initials)
        {
            // Longest-first ordering: the first matching initial (zh/ch/sh before z/c/s...) wins.
            if (normalized.Length > initial.Length && normalized.StartsWith(initial, StringComparison.Ordinal))
            {
                remainder = normalized[initial.Length..];
                if (initial is "j" or "q" or "x" && remainder.Length > 0 && remainder[0] == 'u')
                    remainder = "ü" + remainder[1..];
                break;
            }
        }

        if (remainder.Length == 0 || !FinalMainVowel.ContainsKey(remainder)) return false;
        final = remainder;
        return true;
    }

    private static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        // Fold NFD combining tone marks (e.g. "a" + U+0304) to precomposed NFC first,
        // while preserving diaeresis on 'ü' (u + U+0308).
        var decomposed = input.Trim().ToLowerInvariant().Replace("u:", "ü").Replace('v', 'ü')
            .Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        for (var i = 0; i < decomposed.Length; i++)
        {
            var ch = decomposed[i];
            if (ch is >= '0' and <= '5') continue; // tone digits
            if (char.IsWhiteSpace(ch)) continue;
            if (ch == '\u0308')
            {
                if (builder.Length > 0 && builder[^1] == 'u') builder[^1] = 'ü';
                continue;
            }
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(FoldToneMark(ch));
        }
        return builder.ToString();
    }

    private static char FoldToneMark(char ch) => ch switch
    {
        'ā' or 'á' or 'ǎ' or 'à' => 'a',
        'ō' or 'ó' or 'ǒ' or 'ò' => 'o',
        'ē' or 'é' or 'ě' or 'è' or 'ê' => 'e',
        'ī' or 'í' or 'ǐ' or 'ì' => 'i',
        'ū' or 'ú' or 'ǔ' or 'ù' => 'u',
        'ǖ' or 'ǘ' or 'ǚ' or 'ǜ' or 'ü' => 'ü',
        'ń' or 'ň' or 'ǹ' => 'n',
        'ḿ' => 'm',
        _ => ch
    };
}
