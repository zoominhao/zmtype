import Foundation
import XCTest
@testable import ZMTypeCore

final class ZMTypeCoreTests: XCTestCase {
    func testPauseDefaultsAndLimits() throws {
        let defaults = AppSettings()
        XCTAssertEqual(defaults.remainingPauseSec(for: "还在想", elapsed: 0), 3)
        XCTAssertEqual(defaults.remainingPauseSec(for: "写完了。", elapsed: 0), 1)
        for (normal, period) in [(15.0, 10.0), (16.0, 11.0), (12.5, 8.5)] {
            var settings = defaults
            settings.pauseDelaySec = normal
            settings.periodPauseDelaySec = period
            let loaded = try JSONDecoder().decode(AppSettings.self, from: JSONEncoder().encode(settings))
            XCTAssertEqual(loaded.pauseDelaySec, min(normal, 15))
            XCTAssertEqual(loaded.periodPauseDelaySec, min(period, 10))
        }
    }

    func testPauseDelayUsesSentenceEndingPunctuationAndCountsFromLastInput() {
        var settings = AppSettings()
        settings.pauseDelaySec = 1.8
        settings.periodPauseDelaySec = 0.2
        XCTAssertEqual(settings.firstPauseCheckSec, 0.2)
        for text in ["写好了。", "All done.  \n", "写好了。　", "太好了！", "OK!", "还好吗？", "Ready? \n", "真的吗？！　"] {
            XCTAssertEqual(settings.remainingPauseSec(for: text, elapsed: 0.2), 0)
        }
        for text in ["还在想", "先等等。还有", "v1.2", "还好吗？我想", "OK! Next", "等等，", " \n"] {
            XCTAssertEqual(settings.remainingPauseSec(for: text, elapsed: 0.4), 1.4, accuracy: 0.001)
        }
        XCTAssertEqual(settings.remainingPauseSec(for: "等一下", elapsed: 2), 0)
    }

    func testPeriodDelayIsIndependentAndBackwardCompatible() throws {
        var settings = try JSONDecoder().decode(AppSettings.self, from: Data(#"{"pauseDelaySec":0.6}"#.utf8))
        XCTAssertEqual(settings.periodPauseDelaySec, 1)
        settings.periodPauseDelaySec = 0.9
        let saved = try JSONDecoder().decode(AppSettings.self, from: JSONEncoder().encode(settings))
        XCTAssertEqual(saved.firstPauseCheckSec, 0.6)
        XCTAssertEqual(saved.remainingPauseSec(for: "好了。", elapsed: 0.6), 0.3, accuracy: 0.001)
    }

    // MARK: - TextClassifier

    func testClassifyChineseAndMixedText() {
        let settings = AppSettings()
        XCTAssertEqual(
            TextClassifier.classify("今天下午我们同步一下 API 设计的进度", isManualTrigger: false, settings: settings),
            .process(.translateZhToEn)
        )
        XCTAssertEqual(
            TextClassifier.classify("好", isManualTrigger: false, settings: settings),
            .skip("too_short_zh")
        )
        XCTAssertEqual(
            TextClassifier.classify("好", isManualTrigger: true, settings: settings),
            .process(.translateZhToEn)
        )
    }

    func testClassifyEnglishText() {
        var settings = AppSettings()
        XCTAssertEqual(
            TextClassifier.classify("I will check this issue tomorrow morning.", isManualTrigger: false, settings: settings),
            .process(.polishEn)
        )
        XCTAssertEqual(
            TextClassifier.classify("looks good", isManualTrigger: false, settings: settings),
            .skip("too_short_en")
        )
        XCTAssertEqual(
            TextClassifier.classify("looks good", isManualTrigger: true, settings: settings),
            .process(.polishEn)
        )

        settings.autoPolishEnglish = false
        XCTAssertEqual(
            TextClassifier.classify("I will check this issue tomorrow morning.", isManualTrigger: false, settings: settings),
            .skip("auto_polish_disabled")
        )
        XCTAssertEqual(
            TextClassifier.classify("I will check this issue tomorrow morning.", isManualTrigger: true, settings: settings),
            .process(.polishEn)
        )
    }

    func testClassifySkipsURLsNumbersAndCode() {
        let settings = AppSettings()
        XCTAssertEqual(
            TextClassifier.classify("https://example.com/docs/getting-started", isManualTrigger: false, settings: settings),
            .skip("url_or_path")
        )
        XCTAssertEqual(
            TextClassifier.classify("/usr/local/bin/swift", isManualTrigger: false, settings: settings),
            .skip("url_or_path")
        )
        XCTAssertEqual(
            TextClassifier.classify("123456 - 7890", isManualTrigger: false, settings: settings),
            .skip("symbols_only")
        )
        XCTAssertEqual(
            TextClassifier.classify("if (a == b) { return c(); }", isManualTrigger: false, settings: settings),
            .skip("code_like")
        )
    }

    func testClassifyReadSelectionDistinguishesWordSentenceAndChinese() {
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("idempotent", isManualTrigger: false),
            .process(.explainWordEnToZh)
        )
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("trade-off analysis", isManualTrigger: false),
            .process(.explainWordEnToZh)
        )
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("Are we still on track for the Friday release build?", isManualTrigger: false),
            .process(.translateEnToZh)
        )
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("明天下午三点开会同步进度", isManualTrigger: false),
            .skip("no_foreign_text")
        )
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("明天下午三点开会同步进度", isManualTrigger: true),
            .process(.translateZhToEn)
        )
        XCTAssertEqual(
            TextClassifier.classifyReadSelection("if (a == b) { return c(); }", isManualTrigger: false),
            .skip("code_like")
        )
    }

    // MARK: - PromptBuilder

    func testPromptBuilderIncludesGlossaryExtraContextAndSanitizesOutput() {
        let defaultSettings = AppSettings()
        let normalPair = PromptBuilder.build(
            text: "帮我看下这个问题",
            task: .translateZhToEn,
            tone: .casual,
            settings: defaultSettings
        )
        XCTAssertFalse(normalPair.systemPrompt.contains("Conversation context / extra instructions"))

        var settings = AppSettings()
        settings.globalGlossary = "CI = Continuous Integration / PR = Pull Request"
        settings.userProfileContext = "Software engineer"

        let pair = PromptBuilder.build(
            text: "请帮我检查一下 CI 上的 PR 测试结果",
            task: .translateZhToEn,
            tone: .professional,
            settings: settings,
            extraContext: "The teammate just asked: Did the Friday release build pass?"
        )
        XCTAssertTrue(pair.systemPrompt.contains("CI = Continuous Integration"))
        XCTAssertTrue(pair.systemPrompt.contains("Software engineer"))
        XCTAssertTrue(pair.systemPrompt.contains("professional"))
        XCTAssertTrue(pair.systemPrompt.contains("Conversation context / extra instructions"))
        XCTAssertTrue(pair.systemPrompt.contains("Did the Friday release build pass?"))

        let strippedFence = PromptBuilder.sanitizeModelOutput("```\nPlease check the CI test.\n```", original: "请检查")
        XCTAssertEqual(strippedFence, "Please check the CI test.")

        let strippedQuotes = PromptBuilder.sanitizeModelOutput("\"Sounds good to me.\"", original: "我觉得可以")
        XCTAssertEqual(strippedQuotes, "Sounds good to me.")

        let preservedQuotes = PromptBuilder.sanitizeModelOutput("\"Hello\"", original: "\"你好\"")
        XCTAssertEqual(preservedQuotes, "\"Hello\"")
    }

    // MARK: - LLMService Parsers & SSRF

    func testValidatedEndpointBlocksMetadataHosts() {
        XCTAssertNotNil(LLMService.validatedEndpoint("https://api.openai.com/v1/chat/completions"))
        XCTAssertNotNil(LLMService.validatedEndpoint("http://127.0.0.1:11434/v1/chat/completions"))
        XCTAssertNil(LLMService.validatedEndpoint("http://169.254.169.254/latest/meta-data"))
        XCTAssertNil(LLMService.validatedEndpoint("http://metadata.google.internal/computeMetadata/v1"))
        XCTAssertNil(LLMService.validatedEndpoint("file:///etc/passwd"))
    }

    func testParseOpenAIStreamingAndNonStreaming() throws {
        let line1 = #"data: {"choices":[{"delta":{"content":"Hello "}}]}"#
        let line2 = #"data: {"choices":[{"delta":{"content":"world"}}]}"#
        let doneLine = "data: [DONE]"

        XCTAssertEqual(LLMService.parseOpenAISSELine(line1), .delta("Hello "))
        XCTAssertEqual(LLMService.parseOpenAISSELine(line2), .delta("world"))
        XCTAssertEqual(LLMService.parseOpenAISSELine(doneLine), .done)
        XCTAssertEqual(LLMService.parseOpenAISSELine("event: ping"), .ignore)

        let json = Data(#"{"choices":[{"message":{"content":"Polished sentence."}}]}"#.utf8)
        XCTAssertEqual(try LLMService.parseOpenAIResponse(json), "Polished sentence.")
    }

    func testParseAnthropicStreamingAndNonStreaming() throws {
        let deltaLine = #"data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Hi there"}}"#
        let stopLine = #"data: {"type":"message_stop"}"#

        XCTAssertEqual(LLMService.parseAnthropicSSELine(deltaLine), .delta("Hi there"))
        XCTAssertEqual(LLMService.parseAnthropicSSELine(stopLine), .done)

        let json = Data(#"{"content":[{"type":"text","text":"Clean reply."}]}"#.utf8)
        XCTAssertEqual(try LLMService.parseAnthropicResponse(json), "Clean reply.")
    }

    func testParseOllamaTagsResponse() throws {
        let json = Data(#"{"models":[{"name":"qwen2.5:7b"},{"name":"gemma3:4b"}]}"#.utf8)
        XCTAssertEqual(try LLMService.parseOllamaTagsResponse(json), ["gemma3:4b", "qwen2.5:7b"])
    }

    // MARK: - Settings Persistence, Custom Profiles & Opt-in Allowlist

    func testSettingsPersistenceProfilesAndAllowlist() throws {
        let tmpDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("ZMTypeTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tmpDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tmpDir) }

        let zmTypeFile = tmpDir.appendingPathComponent("zmtype.json")

        var settings = AppSettings()
        settings.openAIBaseURL = "https://gateway.example.invalid/v1"
        settings.openAIAPIKey = "unit-test-placeholder-a"
        settings.openAIModel = "fast-model"
        settings.openAIPresetModels = ["fast-model", "accurate-model"]
        let p1 = settings.saveCurrentAsProfile(named: "Work Proxy")

        settings.openAIBaseURL = "https://api.openai.com/v1"
        settings.openAIAPIKey = "unit-test-placeholder-b"
        settings.openAIModel = "gpt-4o-mini"
        let p2 = settings.saveCurrentAsProfile(named: "Personal OpenAI")

        settings.selectProfile(p1.id)
        XCTAssertEqual(settings.openAIBaseURL, "https://gateway.example.invalid/v1")
        XCTAssertEqual(settings.openAIModel, "fast-model")
        XCTAssertEqual(settings.activeModelLabel, "Work Proxy · fast-model")

        settings.globalGlossary = "SDK / API / CI"
        settings.userProfileContext = "Software Engineer"
        let teams = try XCTUnwrap(AppSettings.supportedApps.first(where: { $0.id == "teams" }))
        settings.setSupportedAppEnabled(teams, enabled: true)
        settings.addCustomSupportedApp("com.example.customchat", enableImmediately: true)
        settings.save(to: zmTypeFile)

        let loaded = AppSettings.load(from: zmTypeFile)
        XCTAssertEqual(loaded.customProfiles.count, 2)
        XCTAssertEqual(loaded.selectedProfileID, p1.id)
        XCTAssertEqual(loaded.openAIAPIKey, "unit-test-placeholder-a")
        XCTAssertEqual(loaded.globalGlossary, "SDK / API / CI")
        XCTAssertFalse(loaded.isBundleEnabledForAutoTrigger("com.zoomin.zmtype"))
        XCTAssertTrue(loaded.isBundleEnabledForAutoTrigger("com.tinyspeck.slackmacgap"))
        XCTAssertTrue(loaded.isBundleEnabledForAutoTrigger("com.microsoft.teams2"))
        XCTAssertTrue(loaded.isBundleEnabledForAutoTrigger("com.example.customchat"))
        XCTAssertFalse(loaded.isBundleEnabledForAutoTrigger("com.apple.Terminal"))
        XCTAssertFalse(loaded.isBundleEnabledForAutoTrigger("com.google.Chrome"))

        var mutableLoaded = loaded
        mutableLoaded.setSupportedAppEnabled(teams, enabled: false)
        XCTAssertFalse(mutableLoaded.isBundleEnabledForAutoTrigger("com.microsoft.teams2"))
        XCTAssertFalse(mutableLoaded.isBundleEnabledForAutoTrigger("com.microsoft.teams"))

        mutableLoaded.removeCustomSupportedApp("com.example.customchat")
        XCTAssertFalse(mutableLoaded.isBundleEnabledForAutoTrigger("com.example.customchat"))
        XCTAssertFalse(mutableLoaded.customSupportedBundleIDs.contains("com.example.customchat"))

        mutableLoaded.deleteSelectedProfile()
        XCTAssertEqual(mutableLoaded.customProfiles.count, 1)
        XCTAssertEqual(mutableLoaded.selectedProfileID, p2.id)
        XCTAssertEqual(mutableLoaded.openAIModel, "gpt-4o-mini")

        let attrs = try FileManager.default.attributesOfItem(atPath: zmTypeFile.path)
        let perms = (attrs[.posixPermissions] as? NSNumber)?.intValue
        XCTAssertEqual(perms, 0o600)
    }
}
