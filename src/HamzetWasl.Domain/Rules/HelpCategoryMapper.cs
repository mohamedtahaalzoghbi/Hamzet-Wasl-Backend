namespace HamzetWasl.Domain.Rules;

/// <summary>
/// Maps a free-text help category (what a client may send) onto the four stored values:
/// reading, accompaniment, explanation, other. An exact value is kept as is; anything else
/// is matched on keywords (Arabic and English) and falls back to other.
/// </summary>
public static class HelpCategoryMapper
{
    public static readonly IReadOnlyList<string> Allowed = ["reading", "accompaniment", "explanation", "other"];

    private static readonly string[] ExplanationKeys =
        ["explain", "explanation", "teach", "tutor", "study", "lesson", "شرح", "تفسير", "تعليم", "تدريس", "دراس", "مذاكر", "فهم", "درس"];

    private static readonly string[] ReadingKeys =
        ["read", "document", "letter", "paper", "قراءة", "قراية", "قرا", "اقرا", "مستند", "ورق", "جواب", "رسالة", "كتاب"];

    private static readonly string[] AccompanimentKeys =
        ["accompan", "escort", "companion", "walk", "transport", "guide", "ride", "مرافق", "رافق", "ترافق", "مشوار", "توصيل", "مواصلات", "مشي", "اروح", "أروح", "ودي"];

    /// <summary>Returns the stored category for a client value, or null when the value is blank.</summary>
    public static string? Map(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        if (Allowed.Contains(value)) return value;

        var text = raw.Trim().ToLowerInvariant();
        if (ExplanationKeys.Any(text.Contains)) return "explanation";
        if (ReadingKeys.Any(text.Contains)) return "reading";
        if (AccompanimentKeys.Any(text.Contains)) return "accompaniment";
        return "other";
    }

    /// <summary>True when the client value was already one of the four stored values.</summary>
    public static bool IsExact(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Allowed.Contains(raw.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_'));
}
