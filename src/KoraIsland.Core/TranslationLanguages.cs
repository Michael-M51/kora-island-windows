using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KoraIsland.Core;

/// <summary>A language the translator offers, with its display and native names.</summary>
public sealed record TranslationLanguage(string Code, string Name, string Native)
{
    public bool IsChinese => Code.StartsWith("zh", StringComparison.Ordinal);
    /// <summary>The short label on a translated clip, such as ES or ZH.</summary>
    public string Short => (IsChinese ? "zh" : Code).ToUpperInvariant();
}

public static class TranslationLanguages
{
    public static readonly IReadOnlyList<TranslationLanguage> All = new TranslationLanguage[]
    {
        new("en", "English", "English"), new("es", "Spanish", "Español"), new("fr", "French", "Français"),
        new("de", "German", "Deutsch"), new("it", "Italian", "Italiano"), new("pt", "Portuguese", "Português"),
        new("nl", "Dutch", "Nederlands"), new("pl", "Polish", "Polski"), new("ru", "Russian", "Русский"),
        new("uk", "Ukrainian", "Українська"), new("tr", "Turkish", "Türkçe"), new("ar", "Arabic", "العربية"),
        new("hi", "Hindi", "हिन्दी"), new("zh-Hans", "Simplified Chinese", "简体中文"), new("zh-Hant", "Traditional Chinese", "繁體中文"),
        new("ja", "Japanese", "日本語"), new("ko", "Korean", "한국어"), new("vi", "Vietnamese", "Tiếng Việt"),
        new("id", "Indonesian", "Bahasa Indonesia"), new("th", "Thai", "ไทย"),
    };

    private static readonly string[] TraditionalRegions = { "TW", "HK", "MO", "HANT" };

    /// <summary>A language by its code, a regional code such as pt-BR or zh-TW, or a detector label such as zh.</summary>
    public static TranslationLanguage? Find(string? code)
    {
        var value = (code ?? "").Trim().Replace('_', '-');
        if (value.Length == 0) return null;
        var exact = All.FirstOrDefault(l => l.Code.Equals(value, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var parts = value.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var primary = parts[0].ToLowerInvariant();
        if (primary == "zh")
            return Find(parts.Skip(1).Any(p => TraditionalRegions.Contains(p.ToUpperInvariant())) ? "zh-Hant" : "zh-Hans");
        if (primary == "in") primary = "id";
        return All.FirstOrDefault(l => l.Code == primary);
    }

    /// <summary>The chosen target, or the Windows display language when unset or unknown, or English.</summary>
    public static TranslationLanguage Resolve(string? setting, CultureInfo uiCulture) =>
        Find(setting) ?? Find(uiCulture.Name) ?? Find(uiCulture.TwoLetterISOLanguageName) ?? All[0];
}
