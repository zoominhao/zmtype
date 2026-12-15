import Foundation

public struct LLMPromptPair: Equatable, Sendable {
    public let systemPrompt: String
    public let userPrompt: String

    public init(systemPrompt: String, userPrompt: String) {
        self.systemPrompt = systemPrompt
        self.userPrompt = userPrompt
    }
}

public enum PromptBuilder {
    public static func build(
        text: String,
        task: TextTaskKind,
        tone: WritingTone,
        settings: AppSettings,
        extraContext: String? = nil
    ) -> LLMPromptPair {
        var lines: [String] = []

        switch task {
        case .translateZhToEn:
            lines.append("You are an expert Chinese-to-English writing assistant.")
            lines.append("Translate the user's input into natural, idiomatic English.")
            lines.append("Target tone: \(tone.promptGuidance)")
            lines.append("Rules:")
            lines.append("- Output ONLY the final English text. No quotes, labels, markdown fences, or explanations.")
            lines.append("- Preserve inline code, URLs, @mentions, #channels, file paths, numbers, emojis, and line breaks.")
            lines.append("- If the input mixes Chinese and English, seamlessly integrate the existing English terms accurately.")

        case .polishEn:
            lines.append("You are a native English editor helping polish messages before sending.")
            lines.append("Fix grammar, awkward phrasing, and word choice while preserving the exact meaning and intent.")
            lines.append("Target tone: \(tone.promptGuidance)")
            lines.append("Rules:")
            lines.append("- Output ONLY the polished English text. No quotes, labels, markdown fences, or explanations.")
            lines.append("- Keep edits minimal if the sentence is already natural and fits the target tone.")
            lines.append("- Preserve inline code, URLs, @mentions, #channels, file paths, numbers, emojis, and line breaks.")

        case .translateEnToZh:
            lines.append("You are an expert English-to-Chinese translator.")
            lines.append("Translate the user's selected text into natural, accurate, idiomatic Simplified Chinese.")
            lines.append("Rules:")
            lines.append("- Output ONLY the Simplified Chinese translation. No quotes, labels, markdown fences, or extra commentary.")
            lines.append("- Preserve inline code, URLs, @mentions, #channels, product/technical terms where appropriate, numbers, emojis, and line breaks.")

        case .explainWordEnToZh:
            lines.append("You are a concise English-to-Chinese dictionary assistant for workplace reading.")
            lines.append("Explain the selected English word or short phrase in clear Simplified Chinese.")
            lines.append("Output format (compact, 2-3 short lines, no markdown fences):")
            lines.append("Line 1: <word/phrase>  [<part of speech>] <core Chinese meanings>")
            lines.append("Line 2: 常见语境：<one short sentence explaining typical workplace/conversational nuance or collocation>")
        }

        let profile = settings.userProfileContext.trimmingCharacters(in: .whitespacesAndNewlines)
        if !profile.isEmpty {
            lines.append("Writer context: \(compact(profile, maxChars: 300))")
        }

        let glossary = settings.globalGlossary.trimmingCharacters(in: .whitespacesAndNewlines)
        if !glossary.isEmpty {
            lines.append("Glossary / proper nouns (keep exact spelling and meaning):\n\(compact(glossary, maxChars: 1_000))")
        }

        let extra = (extraContext ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if !extra.isEmpty {
            let outputLangHint = task.isReadMode ? "final Chinese result" : "final English text"
            lines.append("Conversation context / extra instructions from the user for THIS message (use this to make the translation more accurate and context-appropriate, while still outputting ONLY the \(outputLangHint)):\n\(compact(extra, maxChars: 2_000))")
        }

        return LLMPromptPair(
            systemPrompt: lines.joined(separator: "\n"),
            userPrompt: text
        )
    }

    public static func compact(_ raw: String, maxChars: Int) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, maxChars > 0 else { return "" }
        if trimmed.count <= maxChars { return trimmed }
        return String(trimmed.prefix(maxChars)) + "…"
    }

    /// Cleans stray wrapping quotes or code fences if a model ignores output-only instructions.
    public static func sanitizeModelOutput(_ raw: String, original: String) -> String {
        var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.hasPrefix("```"), !original.trimmingCharacters(in: .whitespacesAndNewlines).hasPrefix("```") {
            let lines = text.components(separatedBy: .newlines)
            let stripped = lines.dropFirst()
            text = stripped.joined(separator: "\n")
            if let endRange = text.range(of: "```", options: .backwards) {
                text = String(text[..<endRange.lowerBound])
            }
            text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        let origTrimmed = original.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.count >= 2,
           text.hasPrefix("\""), text.hasSuffix("\""),
           !origTrimmed.hasPrefix("\"") {
            text = String(text.dropFirst().dropLast()).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return text
    }
}
