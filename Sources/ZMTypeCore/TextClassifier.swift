import Foundation

public enum ClassificationOutcome: Equatable, Sendable {
    case process(TextTaskKind)
    case skip(String)
}

/// Detects whether input text should be translated (Zh -> En), polished (En), or skipped.
public enum TextClassifier {
    public static let maxAutoTextLength = 2_000
    public static let maxManualTextLength = 6_000

    public static func classify(
        _ rawText: String,
        isManualTrigger: Bool,
        settings: AppSettings
    ) -> ClassificationOutcome {
        let trimmed = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            return .skip("empty")
        }

        let maxLen = isManualTrigger ? maxManualTextLength : maxAutoTextLength
        if trimmed.count > maxLen {
            return .skip("too_long")
        }

        if looksLikePureURLOrPath(trimmed) {
            return .skip("url_or_path")
        }

        if looksLikeNumbersOrSymbolsOnly(trimmed) {
            return .skip("symbols_only")
        }

        let zhCount = chineseCharacterCount(in: trimmed)
        if zhCount > 0 {
            if !isManualTrigger && zhCount < max(1, settings.minChineseCharsForAutoTranslate) {
                return .skip("too_short_zh")
            }
            return .process(.translateZhToEn)
        }

        // Non-Chinese text: check if it looks like natural English worth polishing
        if !isManualTrigger && !settings.autoPolishEnglish {
            return .skip("auto_polish_disabled")
        }

        if !isManualTrigger && looksLikeCodeSnippet(trimmed) {
            return .skip("code_like")
        }

        let enWords = englishWordCount(in: trimmed)
        if isManualTrigger {
            if enWords >= 1 {
                return .process(.polishEn)
            }
            return .skip("no_translatable_words")
        } else {
            let minWords = max(2, settings.minEnglishWordsForAutoPolish)
            if enWords >= minWords {
                return .process(.polishEn)
            }
            return .skip("too_short_en")
        }
    }

    /// Classifies read-only selected text (from chat history, web pages, emails, docs).
    public static func classifyReadSelection(
        _ rawText: String,
        isManualTrigger: Bool
    ) -> ClassificationOutcome {
        let trimmed = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            return .skip("empty")
        }

        let maxLen = isManualTrigger ? maxManualTextLength : 3_000
        if trimmed.count > maxLen {
            return .skip("too_long")
        }

        if looksLikePureURLOrPath(trimmed) {
            return .skip("url_or_path")
        }

        if looksLikeNumbersOrSymbolsOnly(trimmed) {
            return .skip("symbols_only")
        }

        if !isManualTrigger && looksLikeCodeSnippet(trimmed) {
            return .skip("code_like")
        }

        let zhCount = chineseCharacterCount(in: trimmed)
        let enWords = englishWordCount(in: trimmed)

        if enWords > 0 && (zhCount == 0 || enWords >= zhCount) {
            if enWords <= 2 && trimmed.count <= 42 && !trimmed.contains("\n") && !trimmed.contains("\r") {
                return .process(.explainWordEnToZh)
            }
            return .process(.translateEnToZh)
        }

        if isManualTrigger && zhCount > 0 {
            return .process(.translateZhToEn)
        }

        return .skip("no_foreign_text")
    }

    public static func chineseCharacterCount(in text: String) -> Int {
        var count = 0
        for scalar in text.unicodeScalars {
            let v = scalar.value
            // CJK Unified Ideographs + Extension A + Compatibility Ideographs
            if (0x4E00...0x9FFF).contains(v)
                || (0x3400...0x4DBF).contains(v)
                || (0xF900...0xFAFF).contains(v) {
                count += 1
            }
        }
        return count
    }

    public static func englishWordCount(in text: String) -> Int {
        let words = text.split { ch in
            !(ch.isASCII && (ch.isLetter || ch == "'" || ch == "-"))
        }
        return words.filter { word in
            word.contains(where: { $0.isASCII && $0.isLetter })
        }.count
    }

    public static func looksLikePureURLOrPath(_ text: String) -> Bool {
        // Single token without spaces
        guard !text.contains(where: { $0.isWhitespace || $0.isNewline }) else {
            return false
        }
        let lower = text.lowercased()
        if lower.hasPrefix("http://") || lower.hasPrefix("https://") || lower.hasPrefix("www.")
            || lower.hasPrefix("file://") || lower.hasPrefix("ssh://") {
            return true
        }
        if text.hasPrefix("/") || text.hasPrefix("~/") || text.hasPrefix("./") {
            return true
        }
        // Simple email address
        if text.contains("@") && text.contains(".") && !text.contains(" ") {
            return true
        }
        return false
    }

    public static func looksLikeNumbersOrSymbolsOnly(_ text: String) -> Bool {
        for scalar in text.unicodeScalars {
            if CharacterSet.letters.contains(scalar) {
                return false
            }
        }
        return true
    }

    public static func looksLikeCodeSnippet(_ text: String) -> Bool {
        // Explicit fenced code block or shell command
        if text.hasPrefix("```") || text.hasPrefix("$ ") || text.hasPrefix("sudo ") {
            return true
        }
        let codeTokens = ["{", "}", ";", "=>", "->", "::", "==", "!=", "()", "[]", "</", "/>"]
        var hits = 0
        for token in codeTokens where text.contains(token) {
            hits += 1
        }
        if hits >= 2 {
            return true
        }
        let lines = text.components(separatedBy: .newlines).filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        if lines.count >= 2 {
            let codeStartPrefixes = ["func ", "let ", "var ", "class ", "struct ", "import ", "def ", "const ", "function ", "return ", "if (", "for (", "public ", "private "]
            let codeLines = lines.filter { line in
                let t = line.trimmingCharacters(in: .whitespaces)
                return codeStartPrefixes.contains { t.hasPrefix($0) }
            }
            if codeLines.count >= 2 {
                return true
            }
        }
        return false
    }

    /// Normalizes whitespace to check whether two strings are practically identical.
    public static func isPracticallyEqual(_ lhs: String, _ rhs: String) -> Bool {
        let a = lhs.trimmingCharacters(in: .whitespacesAndNewlines)
        let b = rhs.trimmingCharacters(in: .whitespacesAndNewlines)
        return a == b
    }
}
