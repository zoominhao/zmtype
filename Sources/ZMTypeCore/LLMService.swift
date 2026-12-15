import Foundation

public struct LLMProcessResult: Equatable, Sendable {
    public let outputText: String
    public let taskKind: TextTaskKind
    public let tone: WritingTone
    public let engineLabel: String
    public let latencyMs: Int

    public init(
        outputText: String,
        taskKind: TextTaskKind,
        tone: WritingTone,
        engineLabel: String,
        latencyMs: Int
    ) {
        self.outputText = outputText
        self.taskKind = taskKind
        self.tone = tone
        self.engineLabel = engineLabel
        self.latencyMs = latencyMs
    }
}

public enum SSEParseResult: Equatable, Sendable {
    case delta(String)
    case done
    case ignore
}

public enum LLMServiceError: LocalizedError, Equatable {
    case missingAPIKey(String)
    case invalidEndpoint
    case httpError(Int, String)
    case parseError(String)
    case emptyOutput

    public var errorDescription: String? {
        switch self {
        case .missingAPIKey(let engine):
            return "未配置 \(engine) 的 API Key，请在设置中填写。"
        case .invalidEndpoint:
            return "API Base URL 格式无效或被安全策略拦截。"
        case .httpError(let code, let detail):
            return "模型接口错误（HTTP \(code)）：\(detail)"
        case .parseError(let detail):
            return "响应解析失败：\(detail)"
        case .emptyOutput:
            return "模型返回了空内容。"
        }
    }
}

/// Multi-engine streaming LLM client supporting OpenAI-compatible APIs, Anthropic Claude, and local Ollama.
public actor LLMService {
    private let session: URLSession

    public init() {
        let config = URLSessionConfiguration.default
        config.urlCache = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.httpMaximumConnectionsPerHost = 4
        config.timeoutIntervalForRequest = 20
        config.timeoutIntervalForResource = 45
        self.session = URLSession(configuration: config)
    }

    public func process(
        text: String,
        task: TextTaskKind,
        tone: WritingTone,
        settings: AppSettings,
        extraContext: String? = nil,
        onPartial: (@Sendable (String) -> Void)? = nil
    ) async throws -> LLMProcessResult {
        let start = Date()
        let prompt = PromptBuilder.build(text: text, task: task, tone: tone, settings: settings, extraContext: extraContext)
        let rawOutput: String

        let temp = (task == .translateZhToEn || task == .translateEnToZh) ? 0.1 : 0.2
        switch settings.engineKind {
        case .openAICompatible:
            let credential = settings.openAIAPIKey.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !credential.isEmpty else {
                throw LLMServiceError.missingAPIKey("OpenAI 兼容 API")
            }
            let model = settings.openAIModel.trimmingCharacters(in: .whitespacesAndNewlines)
            rawOutput = try await callOpenAICompatible(
                baseURL: settings.openAIBaseURL,
                authCredential: credential,
                requireAuth: true,
                model: model.isEmpty ? "gpt-4o-mini" : model,
                prompt: prompt,
                temperature: temp,
                onPartial: onPartial
            )

        case .anthropic:
            let credential = settings.anthropicAPIKey.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !credential.isEmpty else {
                throw LLMServiceError.missingAPIKey("Anthropic Claude")
            }
            let model = settings.anthropicModel.trimmingCharacters(in: .whitespacesAndNewlines)
            rawOutput = try await callAnthropic(
                baseURL: settings.anthropicBaseURL,
                authCredential: credential,
                model: model.isEmpty ? "claude-sonnet-4-5" : model,
                prompt: prompt,
                temperature: temp,
                onPartial: onPartial
            )

        case .ollama:
            let cleanedBase = settings.ollamaBaseURL
                .trimmingCharacters(in: .whitespacesAndNewlines)
                .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            let v1Base = cleanedBase.hasSuffix("/v1") ? cleanedBase : "\(cleanedBase)/v1"
            let model = settings.ollamaModel.trimmingCharacters(in: .whitespacesAndNewlines)
            rawOutput = try await callOpenAICompatible(
                baseURL: v1Base,
                authCredential: "",
                requireAuth: false,
                model: model.isEmpty ? "qwen2.5:7b" : model,
                prompt: prompt,
                temperature: temp,
                onPartial: onPartial
            )
        }

        let cleaned = PromptBuilder.sanitizeModelOutput(rawOutput, original: text)
        guard !cleaned.isEmpty else {
            throw LLMServiceError.emptyOutput
        }

        let elapsed = Int(Date().timeIntervalSince(start) * 1000)
        return LLMProcessResult(
            outputText: cleaned,
            taskKind: task,
            tone: tone,
            engineLabel: settings.activeModelLabel,
            latencyMs: elapsed
        )
    }

    public func testConnection(settings: AppSettings) async -> Result<String, Error> {
        do {
            let res = try await process(
                text: "明天下午三点我们开个短会同步一下进度。",
                task: .translateZhToEn,
                tone: settings.defaultTone,
                settings: settings,
                onPartial: nil
            )
            return .success("连接正常（\(res.engineLabel)，耗时 \(res.latencyMs) ms）：\n\(res.outputText)")
        } catch {
            return .failure(error)
        }
    }

    public func fetchOllamaModels(baseURL: String) async throws -> [String] {
        let cleaned = baseURL
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let root = cleaned.hasSuffix("/v1") ? String(cleaned.dropLast(3)) : cleaned
        guard let url = Self.validatedEndpoint("\(root)/api/tags") else {
            throw LLMServiceError.invalidEndpoint
        }
        let (data, response) = try await session.data(from: url)
        guard let http = response as? HTTPURLResponse else {
            throw LLMServiceError.parseError("无效的 HTTP 响应")
        }
        guard (200...299).contains(http.statusCode) else {
            throw LLMServiceError.httpError(http.statusCode, Self.extractErrorMessage(from: data))
        }
        return try Self.parseOllamaTagsResponse(data)
    }

    // MARK: - OpenAI-Compatible (OpenAI / Custom Proxy / DeepSeek / Ollama)

    private func callOpenAICompatible(
        baseURL: String,
        authCredential: String,
        requireAuth: Bool,
        model: String,
        prompt: LLMPromptPair,
        temperature: Double,
        onPartial: (@Sendable (String) -> Void)?
    ) async throws -> String {
        let cleanedBase = baseURL
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let endpoint = cleanedBase.hasSuffix("/chat/completions")
            ? cleanedBase
            : "\(cleanedBase)/chat/completions"

        guard let url = Self.validatedEndpoint(endpoint) else {
            throw LLMServiceError.invalidEndpoint
        }

        let useStreaming = onPartial != nil
        let bodyObj: [String: Any] = [
            "model": model,
            "temperature": temperature,
            "stream": useStreaming,
            "messages": [
                ["role": "system", "content": prompt.systemPrompt],
                ["role": "user", "content": prompt.userPrompt]
            ]
        ]

        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if requireAuth || !authCredential.isEmpty {
            request.setValue("Bearer \(authCredential)", forHTTPHeaderField: "Authorization")
        }
        request.httpBody = try JSONSerialization.data(withJSONObject: bodyObj)

        if !useStreaming {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else {
                throw LLMServiceError.parseError("无效的 HTTP 响应")
            }
            guard (200...299).contains(http.statusCode) else {
                throw LLMServiceError.httpError(http.statusCode, Self.extractErrorMessage(from: data))
            }
            return try Self.parseOpenAIResponse(data)
        }

        let (bytes, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else {
            throw LLMServiceError.parseError("无效的 HTTP 响应")
        }
        guard (200...299).contains(http.statusCode) else {
            let errData = try await collectErrorBytes(bytes)
            throw LLMServiceError.httpError(http.statusCode, Self.extractErrorMessage(from: errData))
        }

        var accumulated = ""
        for try await line in bytes.lines {
            if Task.isCancelled { throw CancellationError() }
            switch Self.parseOpenAISSELine(line) {
            case .delta(let piece):
                accumulated += piece
                onPartial?(accumulated)
            case .done:
                break
            case .ignore:
                continue
            }
        }
        return accumulated
    }

    // MARK: - Anthropic Messages API

    private func callAnthropic(
        baseURL: String,
        authCredential: String,
        model: String,
        prompt: LLMPromptPair,
        temperature: Double,
        onPartial: (@Sendable (String) -> Void)?
    ) async throws -> String {
        let cleanedBase = baseURL
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let endpoint: String
        if cleanedBase.hasSuffix("/v1/messages") {
            endpoint = cleanedBase
        } else if cleanedBase.hasSuffix("/v1") {
            endpoint = "\(cleanedBase)/messages"
        } else {
            endpoint = "\(cleanedBase)/v1/messages"
        }

        guard let url = Self.validatedEndpoint(endpoint) else {
            throw LLMServiceError.invalidEndpoint
        }

        let useStreaming = onPartial != nil
        let bodyObj: [String: Any] = [
            "model": model,
            "max_tokens": 1024,
            "temperature": temperature,
            "stream": useStreaming,
            "system": prompt.systemPrompt,
            "messages": [
                ["role": "user", "content": prompt.userPrompt]
            ]
        ]

        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(authCredential, forHTTPHeaderField: "x-api-key")
        request.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version")
        request.httpBody = try JSONSerialization.data(withJSONObject: bodyObj)

        if !useStreaming {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else {
                throw LLMServiceError.parseError("无效的 HTTP 响应")
            }
            guard (200...299).contains(http.statusCode) else {
                throw LLMServiceError.httpError(http.statusCode, Self.extractErrorMessage(from: data))
            }
            return try Self.parseAnthropicResponse(data)
        }

        let (bytes, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else {
            throw LLMServiceError.parseError("无效的 HTTP 响应")
        }
        guard (200...299).contains(http.statusCode) else {
            let errData = try await collectErrorBytes(bytes)
            throw LLMServiceError.httpError(http.statusCode, Self.extractErrorMessage(from: errData))
        }

        var accumulated = ""
        for try await line in bytes.lines {
            if Task.isCancelled { throw CancellationError() }
            switch Self.parseAnthropicSSELine(line) {
            case .delta(let piece):
                accumulated += piece
                onPartial?(accumulated)
            case .done:
                break
            case .ignore:
                continue
            }
        }
        return accumulated
    }

    private func collectErrorBytes(_ bytes: URLSession.AsyncBytes) async throws -> Data {
        var errData = Data()
        for try await byte in bytes {
            errData.append(byte)
            if errData.count >= 1024 { break }
        }
        return errData
    }

    // MARK: - Pure Parsers & Security Validation

    public static func validatedEndpoint(_ raw: String) -> URL? {
        guard let url = URL(string: raw),
              let scheme = url.scheme?.lowercased(),
              scheme == "https" || scheme == "http",
              let host = url.host?.lowercased(),
              !host.isEmpty else {
            return nil
        }
        let blockedHosts: Set<String> = [
            "169.254.169.254",
            "metadata.google.internal",
            "metadata.goog",
            "100.100.100.200"
        ]
        if blockedHosts.contains(host) {
            return nil
        }
        return url
    }

    public static func parseOpenAISSELine(_ rawLine: String) -> SSEParseResult {
        let line = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
        guard line.hasPrefix("data:") else { return .ignore }
        let payload = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
        if payload == "[DONE]" { return .done }
        guard let data = payload.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let choices = json["choices"] as? [[String: Any]],
              let delta = choices.first?["delta"] as? [String: Any],
              let content = delta["content"] as? String,
              !content.isEmpty else {
            return .ignore
        }
        return .delta(content)
    }

    public static func parseOpenAIResponse(_ data: Data) throws -> String {
        struct Message: Decodable { let content: String? }
        struct Choice: Decodable { let message: Message? }
        struct Payload: Decodable { let choices: [Choice]? }
        let payload = try JSONDecoder().decode(Payload.self, from: data)
        guard let content = payload.choices?.first?.message?.content?.trimmingCharacters(in: .whitespacesAndNewlines),
              !content.isEmpty else {
            throw LLMServiceError.emptyOutput
        }
        return content
    }

    public static func parseAnthropicSSELine(_ rawLine: String) -> SSEParseResult {
        let line = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
        guard line.hasPrefix("data:") else { return .ignore }
        let payload = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
        guard let data = payload.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let type = json["type"] as? String else {
            return .ignore
        }
        if type == "message_stop" {
            return .done
        }
        if type == "content_block_delta",
           let delta = json["delta"] as? [String: Any],
           let text = delta["text"] as? String,
           !text.isEmpty {
            return .delta(text)
        }
        return .ignore
    }

    public static func parseAnthropicResponse(_ data: Data) throws -> String {
        struct Block: Decodable { let type: String?; let text: String? }
        struct Payload: Decodable { let content: [Block]? }
        let payload = try JSONDecoder().decode(Payload.self, from: data)
        let texts = (payload.content ?? [])
            .filter { $0.type == "text" || $0.type == nil }
            .compactMap { $0.text }
            .joined()
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !texts.isEmpty else {
            throw LLMServiceError.emptyOutput
        }
        return texts
    }

    public static func parseOllamaTagsResponse(_ data: Data) throws -> [String] {
        struct ModelItem: Decodable { let name: String }
        struct Payload: Decodable { let models: [ModelItem]? }
        let payload = try JSONDecoder().decode(Payload.self, from: data)
        return (payload.models ?? []).map(\.name).sorted()
    }

    public static func extractErrorMessage(from data: Data) -> String {
        if let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            if let errDict = obj["error"] as? [String: Any],
               let msg = errDict["message"] as? String,
               !msg.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                return msg.trimmingCharacters(in: .whitespacesAndNewlines)
            }
            if let errStr = obj["error"] as? String, !errStr.isEmpty {
                return errStr
            }
            if let msg = obj["message"] as? String, !msg.isEmpty {
                return msg
            }
            if let detail = obj["detail"] as? String, !detail.isEmpty {
                return detail
            }
        }
        let raw = String(data: data.prefix(320), encoding: .utf8) ?? ""
        return raw.components(separatedBy: .whitespacesAndNewlines)
            .filter { !$0.isEmpty }
            .joined(separator: " ")
    }
}
