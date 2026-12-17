using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace KoraIsland.Core;

/// <summary>How far to trust a finished translation.</summary>
public enum TranslationQuality { Good, Check, ShortPhrase }

public static class TranslationConfidence
{
    /// <summary>
    /// Any one word the model was this unsure of (a log probability) marks the whole translation for a check, as does a
    /// low average. These thresholds were set with the earlier 4B model. Confident mistakes,
    /// such as an idiom taken literally, are not caught; this is a hint, not a guarantee.
    /// </summary>
    public const double WeakToken = -2.5;
    /// <summary>An average log probability below this marks it too.</summary>
    public const double WeakMean = -0.35;

    public static TranslationQuality Assess(string source, IReadOnlyList<double> logprobs)
    {
        if (IsShort(source)) return TranslationQuality.ShortPhrase;
        if (logprobs.Count == 0) return TranslationQuality.Check;
        return logprobs.Min() < WeakToken || logprobs.Average() < WeakMean ? TranslationQuality.Check : TranslationQuality.Good;
    }

    /// <summary>One or two words, which can mean several things without a sentence around them.</summary>
    private static bool IsShort(string source)
    {
        var text = source.Trim();
        int dense = text.Count(c => c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '가' and <= '힯');
        if (dense > 0) return text.Count(char.IsLetter) <= 4;
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter));
        return words <= 2 && text.Count(char.IsLetter) <= 16;
    }
}

public static class TranslationPrompt
{
    public static string Build(string text, TranslationLanguage? source, TranslationLanguage target)
    {
        var from = source is null ? "文本" : $"{ModelLanguage(source)}文本";
        return $"请将以下{from}翻译为{ModelLanguage(target)}，直接输出翻译结果，不要进行任何解释。\n\n{text.Trim()}";
    }

    private static string ModelLanguage(TranslationLanguage language) => language.Code switch
    {
        "en" => "英语", "es" => "西班牙语", "fr" => "法语", "de" => "德语", "it" => "意大利语",
        "pt" => "葡萄牙语", "nl" => "荷兰语", "pl" => "波兰语", "ru" => "俄语", "uk" => "乌克兰语",
        "tr" => "土耳其语", "ar" => "阿拉伯语", "hi" => "印地语", "zh-Hans" => "简体中文", "zh-Hant" => "繁体中文",
        "ja" => "日语", "ko" => "韩语", "vi" => "越南语", "id" => "印尼语", "th" => "泰语",
        _ => language.Name,
    };

    /// <summary>The translation alone: an empty or unfinished thinking block is dropped.</summary>
    public static string Clean(string reply)
    {
        var text = reply ?? "";
        int end = text.IndexOf("</think>", StringComparison.Ordinal);
        if (end >= 0) text = text[(end + "</think>".Length)..];
        else if (text.TrimStart().StartsWith("<think>", StringComparison.Ordinal)) return "";
        return text.Trim();
    }
}

public enum TranslationStatus { Working, Done, Failed }

public sealed record ClipTranslation(string ClipId, string Source, string Target, TranslationStatus Status,
    string Text = "", TranslationQuality Quality = TranslationQuality.Good, string Error = "");

/// <summary>Translations of clips by clip ID. Each change returns a new book; memory only, like the clips.</summary>
public sealed class TranslationBook
{
    public static readonly TranslationBook Empty = new(ImmutableDictionary<string, ClipTranslation>.Empty);
    private readonly ImmutableDictionary<string, ClipTranslation> _items;
    private TranslationBook(ImmutableDictionary<string, ClipTranslation> items) => _items = items;

    public ClipTranslation? Get(string clipId) => _items.GetValueOrDefault(clipId);
    public TranslationBook Start(string clipId, string source, string target) =>
        new(_items.SetItem(clipId, new ClipTranslation(clipId, source, target, TranslationStatus.Working)));
    public TranslationBook Finish(string clipId, string text, TranslationQuality quality) =>
        Get(clipId) is { } t ? new(_items.SetItem(clipId, t with { Status = TranslationStatus.Done, Text = text, Quality = quality, Error = "" })) : this;
    public TranslationBook Fail(string clipId, string error) =>
        Get(clipId) is { } t ? new(_items.SetItem(clipId, t with { Status = TranslationStatus.Failed, Error = error })) : this;
    public TranslationBook Remove(string clipId) => _items.ContainsKey(clipId) ? new(_items.Remove(clipId)) : this;
    /// <summary>Drops translations of clips that are gone.</summary>
    public TranslationBook Keep(IEnumerable<string> clipIds)
    {
        var live = clipIds.ToHashSet(StringComparer.Ordinal);
        return _items.Keys.All(live.Contains) ? this : new(_items.Where(x => live.Contains(x.Key)).ToImmutableDictionary());
    }
}

/// <summary>
/// The selected text being translated from the shortcut, shown on the island while the words stream in and
/// afterwards. Each step returns a new value.
/// </summary>
public sealed record LiveTranslation(string Original, string Source, string Target, TranslationStatus Status,
    string Text = "", TranslationQuality Quality = TranslationQuality.Good, string Error = "")
{
    public const string ShortcutAction = "TranslateSelection";
    /// <summary>Offered when translation is set up and nothing else uses it yet.</summary>
    public const string DefaultShortcut = "Ctrl+Alt+T";

    public static LiveTranslation Start(string original, string source, string target) => new(original, source, target, TranslationStatus.Working);
    public LiveTranslation Stream(string textSoFar) => this with { Text = textSoFar };
    public LiveTranslation Finish(string text, TranslationQuality quality) => this with { Status = TranslationStatus.Done, Text = text, Quality = quality };
    public LiveTranslation Fail(string error) => this with { Status = TranslationStatus.Failed, Error = error };
    /// <summary>From and to, such as "ES → EN"; just the target when the source language wasn't clear.</summary>
    public string Label => (TranslationLanguages.Find(Source)?.Short is { } from ? from + " → " : "→ ") + TranslationLanguages.Find(Target)?.Short;
}
