using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace KoraIsland.Core;

/// <summary>A language detector's best guess, with its probability from 0 to 1.</summary>
public sealed record LanguageGuess(string Code, double Probability);

/// <summary>Why a copied clip is not translated on its own. <see cref="None"/> means it is.</summary>
public enum TranslationSkip { None, NotProse, TooLong, Unsure, Unsupported, AlreadyTarget }

public enum ChineseScript { Unknown, Simplified, Traditional }

/// <summary>Decides which copied text is worth translating: foreign prose, not links, code, numbers or secrets.</summary>
public static partial class TranslationGate
{
    public const int MaxAutoLength = 2000, MaxManualLength = 6000;
    /// <summary>Below this detector probability a clip waits for the Translate button.</summary>
    public const double MinConfidence = 0.6;
    private const string CodeSymbols = "{}[]();=<>`|\\$*";

    // Characters that differ between the two scripts, in pairs: simplified, then traditional.
    private const string Simplified = "们这个说时国会来对为后发过还没么样经现学车书长门问间见东电话让认语读写边点开关买卖钱银专业义务头题实应该";
    private const string Traditional = "們這個說時國會來對為後發過還沒麼樣經現學車書長門問間見東電話讓認語讀寫邊點開關買賣錢銀專業義務頭題實應該";

    /// <summary>The model's context, in tokens; the server is started with it.</summary>
    public const int ContextTokens = 16384;

    /// <summary>
    /// Room for a reply a good deal longer than the text, within what's left of the context after the text itself,
    /// counted generously at two tokens a character (Chinese and Japanese can approach one each).
    /// </summary>
    public static int MaxReplyTokens(string text)
    {
        int left = ContextTokens - text.Length * 2 - 256;
        return Math.Clamp(text.Length * 2 + 64, 128, Math.Max(512, left));
    }

    public static TranslationSkip Check(string text, LanguageGuess? guess, TranslationLanguage target)
    {
        var clean = (text ?? "").Trim();
        if (!LooksLikeProse(clean)) return TranslationSkip.NotProse;
        if (clean.Length > MaxAutoLength) return TranslationSkip.TooLong;
        if (guess is null || guess.Probability < MinConfidence) return TranslationSkip.Unsure;
        if (TranslationLanguages.Find(guess.Code) is not { } source) return TranslationSkip.Unsupported;
        if (source.IsChinese && target.IsChinese)
            return Script(clean) switch
            {
                ChineseScript.Simplified => target.Code == "zh-Hans" ? TranslationSkip.AlreadyTarget : TranslationSkip.None,
                ChineseScript.Traditional => target.Code == "zh-Hant" ? TranslationSkip.AlreadyTarget : TranslationSkip.None,
                _ => TranslationSkip.AlreadyTarget,
            };
        return source.Code == target.Code ? TranslationSkip.AlreadyTarget : TranslationSkip.None;
    }

    /// <summary>The Translate button works on any text clip that has words in it and fits the model.</summary>
    public static TranslationSkip CheckManual(string text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Count(char.IsLetter) == 0) return TranslationSkip.NotProse;
        return clean.Length > MaxManualLength ? TranslationSkip.TooLong : TranslationSkip.None;
    }

    public static ChineseScript Script(string text)
    {
        int simplified = text.Count(c => Simplified.Contains(c) && !Traditional.Contains(c));
        int traditional = text.Count(c => Traditional.Contains(c) && !Simplified.Contains(c));
        return simplified == traditional ? ChineseScript.Unknown : simplified > traditional ? ChineseScript.Simplified : ChineseScript.Traditional;
    }

    /// <summary>Words meant for people: not a link, path, address, code, number, key or password.</summary>
    public static bool LooksLikeProse(string text)
    {
        if (text.Length == 0 || Link().IsMatch(text) || Email().IsMatch(text) || PathLike().IsMatch(text)) return false;
        var visible = text.Where(c => !char.IsWhiteSpace(c)).ToArray();
        int letters = visible.Count(char.IsLetter);
        int dense = visible.Count(IsDenseScript);
        if (letters < (dense > 0 ? 2 : 3) || letters < visible.Length * 0.5) return false;
        int symbols = visible.Count(c => CodeSymbols.Contains(c));
        if (symbols >= 2 && symbols >= visible.Length * 0.08) return false;
        bool oneToken = !text.Any(char.IsWhiteSpace);
        if (oneToken && dense == 0 && LooksLikeToken(text)) return false;
        return true;
    }

    /// <summary>A single word with digits, symbols or inner capitals: an ID, key, identifier or password.</summary>
    private static bool LooksLikeToken(string word) =>
        (word.Length >= 8 && word.Any(char.IsDigit))
        || word.Any(c => c is '_' or '#' or '@' or '!' or '%' or '&')
        || word.Skip(1).Any(char.IsUpper) && word.Any(char.IsLower);

    /// <summary>Writing without spaces between words, where two characters can already be a word.</summary>
    private static bool IsDenseScript(char c) =>
        c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '가' and <= '힯' or >= '฀' and <= '๿';

    [GeneratedRegex(@"^(\w+://|www\.)\S*$|^\S*://\S*$", RegexOptions.IgnoreCase)] private static partial Regex Link();
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")] private static partial Regex Email();
    [GeneratedRegex(@"^([A-Za-z]:[\\/]|\\\\|[/~][^\s]*$)")] private static partial Regex PathLike();
}
