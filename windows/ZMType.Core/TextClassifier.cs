namespace ZMType.Core;

public readonly record struct ClassificationOutcome(bool ShouldProcess, TextTaskKind? TaskKind, string? SkipReason)
{
    public static ClassificationOutcome Process(TextTaskKind taskKind) => new(true, taskKind, null);
    public static ClassificationOutcome Skip(string reason) => new(false, null, reason);
}

/// <summary>
/// Detects whether input text should be translated (Zh -> En), polished (En), or skipped.
/// </summary>
public static class TextClassifier
{
    public const int MaxAutoTextLength = 2_000;
    public const int MaxManualTextLength = 6_000;

    private static readonly string[] CodeTokens =
        ["{", "}", ";", "=>", "->", "::", "==", "!=", "()", "[]", "</", "/>"];

    private static readonly string[] CodeStartPrefixes =
    [
        "func ", "let ", "var ", "class ", "struct ", "import ", "def ", "const ",
        "function ", "return ", "if (", "for (", "public ", "private ", "using ", "namespace "
    ];

    public static ClassificationOutcome Classify(
        string rawText,
        bool isManualTrigger,
        AppSettings settings)
    {
        var trimmed = (rawText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ClassificationOutcome.Skip("empty");
        }

        var maxLen = isManualTrigger ? MaxManualTextLength : MaxAutoTextLength;
        if (trimmed.Length > maxLen)
        {
            return ClassificationOutcome.Skip("too_long");
        }

        if (LooksLikePureUrlOrPath(trimmed))
        {
            return ClassificationOutcome.Skip("url_or_path");
        }

        if (LooksLikeNumbersOrSymbolsOnly(trimmed))
        {
            return ClassificationOutcome.Skip("symbols_only");
        }

        var zhCount = ChineseCharacterCount(trimmed);
        if (zhCount > 0)
        {
            if (!isManualTrigger && zhCount < Math.Max(1, settings.MinChineseCharsForAutoTranslate))
            {
                return ClassificationOutcome.Skip("too_short_zh");
            }
            return ClassificationOutcome.Process(TextTaskKind.TranslateZhToEn);
        }

        // Non-Chinese text: check if it looks like natural English worth polishing
        if (!isManualTrigger && !settings.AutoPolishEnglish)
        {
            return ClassificationOutcome.Skip("auto_polish_disabled");
        }

        if (!isManualTrigger && LooksLikeCodeSnippet(trimmed))
        {
            return ClassificationOutcome.Skip("code_like");
        }

        var enWords = EnglishWordCount(trimmed);
        if (isManualTrigger)
        {
            return enWords >= 1
                ? ClassificationOutcome.Process(TextTaskKind.PolishEn)
                : ClassificationOutcome.Skip("no_translatable_words");
        }

        var minWords = Math.Max(2, settings.MinEnglishWordsForAutoPolish);
        return enWords >= minWords
            ? ClassificationOutcome.Process(TextTaskKind.PolishEn)
            : ClassificationOutcome.Skip("too_short_en");
    }

    /// <summary>
    /// Classifies read-only selected text (from chat history, web pages, emails, docs).
    /// English words (1-2) become concise word explanations; English sentences become En -> Zh translation.
    /// </summary>
    public static ClassificationOutcome ClassifyReadSelection(
        string rawText,
        bool isManualTrigger)
    {
        var trimmed = (rawText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ClassificationOutcome.Skip("empty");
        }

        var maxLen = isManualTrigger ? MaxManualTextLength : 3_000;
        if (trimmed.Length > maxLen)
        {
            return ClassificationOutcome.Skip("too_long");
        }

        if (LooksLikePureUrlOrPath(trimmed))
        {
            return ClassificationOutcome.Skip("url_or_path");
        }

        if (LooksLikeNumbersOrSymbolsOnly(trimmed))
        {
            return ClassificationOutcome.Skip("symbols_only");
        }

        if (!isManualTrigger && LooksLikeCodeSnippet(trimmed))
        {
            return ClassificationOutcome.Skip("code_like");
        }

        var zhCount = ChineseCharacterCount(trimmed);
        var enWords = EnglishWordCount(trimmed);

        // Predominantly English selection -> translate or explain in Chinese
        if (enWords > 0 && (zhCount == 0 || enWords >= zhCount))
        {
            if (enWords <= 2 && trimmed.Length <= 42 && !trimmed.Contains('\n') && !trimmed.Contains('\r'))
            {
                return ClassificationOutcome.Process(TextTaskKind.ExplainWordEnToZh);
            }
            return ClassificationOutcome.Process(TextTaskKind.TranslateEnToZh);
        }

        // Manual hotkey on Chinese read-only selection -> translate Zh -> En for quick reference
        if (isManualTrigger && zhCount > 0)
        {
            return ClassificationOutcome.Process(TextTaskKind.TranslateZhToEn);
        }

        return ClassificationOutcome.Skip("no_foreign_text");
    }

    public static int ChineseCharacterCount(string text)
    {
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            // CJK Unified Ideographs + Extension A + Compatibility Ideographs
            if ((v >= 0x4E00 && v <= 0x9FFF)
                || (v >= 0x3400 && v <= 0x4DBF)
                || (v >= 0xF900 && v <= 0xFAFF))
            {
                count++;
            }
        }
        return count;
    }

    public static int EnglishWordCount(string text)
    {
        var count = 0;
        var inWord = false;
        var hasAsciiLetter = false;

        foreach (var ch in text)
        {
            var isWordChar = ch <= 0x7F && (char.IsAsciiLetter(ch) || ch == '\'' || ch == '-');
            if (isWordChar)
            {
                if (!inWord)
                {
                    inWord = true;
                    hasAsciiLetter = false;
                }
                if (char.IsAsciiLetter(ch))
                {
                    hasAsciiLetter = true;
                }
            }
            else if (inWord)
            {
                if (hasAsciiLetter)
                {
                    count++;
                }
                inWord = false;
                hasAsciiLetter = false;
            }
        }

        if (inWord && hasAsciiLetter)
        {
            count++;
        }

        return count;
    }

    public static bool LooksLikePureUrlOrPath(string text)
    {
        // Single token without spaces
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                return false;
            }
        }

        var lower = text.ToLowerInvariant();
        if (lower.StartsWith("http://")
            || lower.StartsWith("https://")
            || lower.StartsWith("www.")
            || lower.StartsWith("file://")
            || lower.StartsWith("ssh://"))
        {
            return true;
        }

        // Unix paths or Windows drive/UNC paths
        if (text.StartsWith('/') || text.StartsWith("~/") || text.StartsWith("./")
            || text.StartsWith(@"\\")
            || (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/')))
        {
            return true;
        }

        // Simple email address
        if (text.Contains('@') && text.Contains('.'))
        {
            return true;
        }

        return false;
    }

    public static bool LooksLikeNumbersOrSymbolsOnly(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (System.Text.Rune.IsLetter(rune))
            {
                return false;
            }
        }
        return true;
    }

    public static bool LooksLikeCodeSnippet(string text)
    {
        if (text.StartsWith("```") || text.StartsWith("$ ") || text.StartsWith("sudo "))
        {
            return true;
        }

        var hits = 0;
        foreach (var token in CodeTokens)
        {
            if (text.Contains(token, StringComparison.Ordinal))
            {
                hits++;
                if (hits >= 2)
                {
                    return true;
                }
            }
        }

        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();

        if (lines.Length >= 2)
        {
            var codeLines = lines.Count(line =>
                CodeStartPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal)));
            if (codeLines >= 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Normalizes whitespace to check whether two strings are practically identical.
    /// </summary>
    public static bool IsPracticallyEqual(string? lhs, string? rhs)
    {
        var a = (lhs ?? string.Empty).Trim().Replace("\r\n", "\n");
        var b = (rhs ?? string.Empty).Trim().Replace("\r\n", "\n");
        return string.Equals(a, b, StringComparison.Ordinal);
    }
}
