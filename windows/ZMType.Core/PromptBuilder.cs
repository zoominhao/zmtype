namespace ZMType.Core;

public readonly record struct LlmPromptPair(string SystemPrompt, string UserPrompt);

public static class PromptBuilder
{
    public static LlmPromptPair Build(
        string text,
        TextTaskKind task,
        WritingTone tone,
        AppSettings settings)
    {
        var lines = new List<string>();

        switch (task)
        {
            case TextTaskKind.TranslateZhToEn:
                lines.Add("You are an expert Chinese-to-English writing assistant.");
                lines.Add("Translate the user's input into natural, idiomatic English.");
                lines.Add($"Target tone: {tone.PromptGuidance()}");
                lines.Add("Rules:");
                lines.Add("- Output ONLY the final English text. No quotes, labels, markdown fences, or explanations.");
                lines.Add("- Preserve inline code, URLs, @mentions, #channels, file paths, numbers, emojis, and line breaks.");
                lines.Add("- If the input mixes Chinese and English, seamlessly integrate the existing English terms accurately.");
                break;

            case TextTaskKind.PolishEn:
                lines.Add("You are a native English editor helping polish messages before sending.");
                lines.Add("Fix grammar, awkward phrasing, and word choice while preserving the exact meaning and intent.");
                lines.Add($"Target tone: {tone.PromptGuidance()}");
                lines.Add("Rules:");
                lines.Add("- Output ONLY the polished English text. No quotes, labels, markdown fences, or explanations.");
                lines.Add("- Keep edits minimal if the sentence is already natural and fits the target tone.");
                lines.Add("- Preserve inline code, URLs, @mentions, #channels, file paths, numbers, emojis, and line breaks.");
                break;
        }

        var profile = (settings.UserProfileContext ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(profile))
        {
            lines.Add($"Writer context: {Compact(profile, 300)}");
        }

        var glossary = (settings.GlobalGlossary ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(glossary))
        {
            lines.Add($"Glossary / proper nouns (keep exact spelling and meaning):\n{Compact(glossary, 1_000)}");
        }

        return new LlmPromptPair(string.Join("\n", lines), text);
    }

    public static string Compact(string raw, int maxChars)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || maxChars <= 0)
        {
            return string.Empty;
        }
        return trimmed.Length <= maxChars ? trimmed : trimmed[..maxChars] + "…";
    }

    /// <summary>
    /// Cleans stray wrapping quotes or code fences if a model ignores output-only instructions.
    /// </summary>
    public static string SanitizeModelOutput(string raw, string original)
    {
        var text = (raw ?? string.Empty).Trim();
        var origTrimmed = (original ?? string.Empty).Trim();

        if (text.StartsWith("```", StringComparison.Ordinal) && !origTrimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
            text = string.Join("\n", lines.Skip(1));
            var endIdx = text.LastIndexOf("```", StringComparison.Ordinal);
            if (endIdx >= 0)
            {
                text = text[..endIdx];
            }
            text = text.Trim();
        }

        if (text.Length >= 2
            && text.StartsWith('"')
            && text.EndsWith('"')
            && !origTrimmed.StartsWith('"'))
        {
            text = text[1..^1].Trim();
        }

        return text;
    }
}
