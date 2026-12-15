using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ZMType.Core;

public sealed record LlmProcessResult(
    string OutputText,
    TextTaskKind TaskKind,
    WritingTone Tone,
    string EngineLabel,
    int LatencyMs);

public enum SseParseKind
{
    Delta,
    Done,
    Ignore
}

public readonly record struct SseParseResult(SseParseKind Kind, string? Delta = null)
{
    public static SseParseResult FromDelta(string text) => new(SseParseKind.Delta, text);
    public static SseParseResult Done => new(SseParseKind.Done);
    public static SseParseResult Ignore => new(SseParseKind.Ignore);
}

public sealed class LlmServiceException : Exception
{
    public LlmServiceException(string message) : base(message) { }

    public static LlmServiceException MissingApiKey(string engine) =>
        new($"未配置 {engine} 的 API Key，请在设置中填写。");

    public static LlmServiceException InvalidEndpoint() =>
        new("API Base URL 格式无效或被安全策略拦截。");

    public static LlmServiceException HttpError(int statusCode, string detail) =>
        new($"模型接口错误（HTTP {statusCode}）：{detail}");

    public static LlmServiceException ParseError(string detail) =>
        new($"响应解析失败：{detail}");

    public static LlmServiceException EmptyOutput() =>
        new("模型返回了空内容。");
}

/// <summary>
/// Multi-engine streaming LLM client supporting OpenAI-compatible APIs, Anthropic Claude, and local Ollama.
/// </summary>
public sealed class LlmService : IDisposable
{
    private static readonly HashSet<string> BlockedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "169.254.169.254",
        "metadata.google.internal",
        "metadata.goog",
        "100.100.100.200"
    };

    private readonly HttpClient _httpClient;

    public LlmService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 4,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        })
        {
            Timeout = TimeSpan.FromSeconds(45)
        };
    }

    public async Task<LlmProcessResult> ProcessAsync(
        string text,
        TextTaskKind task,
        WritingTone tone,
        AppSettings settings,
        string? extraContext = null,
        Action<string>? onPartial = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var prompt = PromptBuilder.Build(text, task, tone, settings, extraContext);
        var temperature = task is TextTaskKind.TranslateZhToEn or TextTaskKind.TranslateEnToZh ? 0.1 : 0.2;
        string rawOutput;

        switch (settings.EngineKind)
        {
            case LlmEngineKind.OpenAICompatible:
            {
                var credential = (settings.OpenAIApiKey ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(credential))
                {
                    throw LlmServiceException.MissingApiKey("OpenAI 兼容 API");
                }
                var model = (settings.OpenAIModel ?? string.Empty).Trim();
                rawOutput = await CallOpenAICompatibleAsync(
                    baseUrl: settings.OpenAIBaseUrl,
                    authCredential: credential,
                    requireAuth: true,
                    model: string.IsNullOrEmpty(model) ? "gpt-4o-mini" : model,
                    prompt: prompt,
                    temperature: temperature,
                    onPartial: onPartial,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            }

            case LlmEngineKind.Anthropic:
            {
                var credential = (settings.AnthropicApiKey ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(credential))
                {
                    throw LlmServiceException.MissingApiKey("Anthropic Claude");
                }
                var model = (settings.AnthropicModel ?? string.Empty).Trim();
                rawOutput = await CallAnthropicAsync(
                    baseUrl: settings.AnthropicBaseUrl,
                    authCredential: credential,
                    model: string.IsNullOrEmpty(model) ? "claude-sonnet-4-5" : model,
                    prompt: prompt,
                    temperature: temperature,
                    onPartial: onPartial,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            }

            case LlmEngineKind.Ollama:
            {
                var cleanedBase = (settings.OllamaBaseUrl ?? string.Empty).Trim().TrimEnd('/');
                var v1Base = cleanedBase.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                    ? cleanedBase
                    : $"{cleanedBase}/v1";
                var model = (settings.OllamaModel ?? string.Empty).Trim();
                rawOutput = await CallOpenAICompatibleAsync(
                    baseUrl: v1Base,
                    authCredential: string.Empty,
                    requireAuth: false,
                    model: string.IsNullOrEmpty(model) ? "qwen2.5:7b" : model,
                    prompt: prompt,
                    temperature: temperature,
                    onPartial: onPartial,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            }

            default:
                throw LlmServiceException.InvalidEndpoint();
        }

        var cleaned = PromptBuilder.SanitizeModelOutput(rawOutput, text);
        if (string.IsNullOrEmpty(cleaned))
        {
            throw LlmServiceException.EmptyOutput();
        }

        sw.Stop();
        return new LlmProcessResult(
            OutputText: cleaned,
            TaskKind: task,
            Tone: tone,
            EngineLabel: settings.ActiveModelLabel,
            LatencyMs: (int)sw.ElapsedMilliseconds);
    }

    public async Task<(bool Success, string Message)> TestConnectionAsync(
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var res = await ProcessAsync(
                text: "明天下午三点我们开个短会同步一下进度。",
                task: TextTaskKind.TranslateZhToEn,
                tone: settings.DefaultTone,
                settings: settings,
                onPartial: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return (true, $"连接正常（{res.EngineLabel}，耗时 {res.LatencyMs} ms）：\n{res.OutputText}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<List<string>> FetchOllamaModelsAsync(
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        var cleaned = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        var root = cleaned.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? cleaned[..^3]
            : cleaned;
        var uri = ValidatedEndpoint($"{root}/api/tags")
            ?? throw LlmServiceException.InvalidEndpoint();

        using var response = await _httpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw LlmServiceException.HttpError((int)response.StatusCode, ExtractErrorMessage(bytes));
        }

        return ParseOllamaTagsResponse(bytes);
    }

    // MARK: - OpenAI-Compatible

    private async Task<string> CallOpenAICompatibleAsync(
        string baseUrl,
        string authCredential,
        bool requireAuth,
        string model,
        LlmPromptPair prompt,
        double temperature,
        Action<string>? onPartial,
        CancellationToken cancellationToken)
    {
        var cleanedBase = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        var endpoint = cleanedBase.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? cleanedBase
            : $"{cleanedBase}/chat/completions";

        var uri = ValidatedEndpoint(endpoint)
            ?? throw LlmServiceException.InvalidEndpoint();

        var useStreaming = onPartial is not null;
        var payload = new
        {
            model,
            temperature,
            stream = useStreaming,
            messages = new[]
            {
                new { role = "system", content = prompt.SystemPrompt },
                new { role = "user", content = prompt.UserPrompt }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        if (requireAuth || !string.IsNullOrEmpty(authCredential))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authCredential);
        }

        if (!useStreaming)
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw LlmServiceException.HttpError((int)response.StatusCode, ExtractErrorMessage(bytes));
            }
            return ParseOpenAIResponse(bytes);
        }

        using var streamResponse = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (!streamResponse.IsSuccessStatusCode)
        {
            var errBytes = await streamResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            throw LlmServiceException.HttpError((int)streamResponse.StatusCode, ExtractErrorMessage(errBytes));
        }

        await using var stream = await streamResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var accumulated = new StringBuilder();
        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            var parsed = ParseOpenAISseLine(line);
            if (parsed.Kind == SseParseKind.Delta && !string.IsNullOrEmpty(parsed.Delta))
            {
                accumulated.Append(parsed.Delta);
                onPartial?.Invoke(accumulated.ToString());
            }
            else if (parsed.Kind == SseParseKind.Done)
            {
                break;
            }
        }

        return accumulated.ToString();
    }

    // MARK: - Anthropic Messages API

    private async Task<string> CallAnthropicAsync(
        string baseUrl,
        string authCredential,
        string model,
        LlmPromptPair prompt,
        double temperature,
        Action<string>? onPartial,
        CancellationToken cancellationToken)
    {
        var cleanedBase = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        string endpoint;
        if (cleanedBase.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase))
        {
            endpoint = cleanedBase;
        }
        else if (cleanedBase.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            endpoint = $"{cleanedBase}/messages";
        }
        else
        {
            endpoint = $"{cleanedBase}/v1/messages";
        }

        var uri = ValidatedEndpoint(endpoint)
            ?? throw LlmServiceException.InvalidEndpoint();

        var useStreaming = onPartial is not null;
        var payload = new
        {
            model,
            max_tokens = 1024,
            temperature,
            stream = useStreaming,
            system = prompt.SystemPrompt,
            messages = new[]
            {
                new { role = "user", content = prompt.UserPrompt }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-api-key", authCredential);
        request.Headers.Add("anthropic-version", "2023-06-01");

        if (!useStreaming)
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw LlmServiceException.HttpError((int)response.StatusCode, ExtractErrorMessage(bytes));
            }
            return ParseAnthropicResponse(bytes);
        }

        using var streamResponse = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (!streamResponse.IsSuccessStatusCode)
        {
            var errBytes = await streamResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            throw LlmServiceException.HttpError((int)streamResponse.StatusCode, ExtractErrorMessage(errBytes));
        }

        await using var stream = await streamResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var accumulated = new StringBuilder();
        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            var parsed = ParseAnthropicSseLine(line);
            if (parsed.Kind == SseParseKind.Delta && !string.IsNullOrEmpty(parsed.Delta))
            {
                accumulated.Append(parsed.Delta);
                onPartial?.Invoke(accumulated.ToString());
            }
            else if (parsed.Kind == SseParseKind.Done)
            {
                break;
            }
        }

        return accumulated.ToString();
    }

    // MARK: - Pure Parsers & Security Validation

    public static Uri? ValidatedEndpoint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(uri.Host) || BlockedHosts.Contains(uri.Host))
        {
            return null;
        }
        return uri;
    }

    public static SseParseResult ParseOpenAISseLine(string rawLine)
    {
        var line = (rawLine ?? string.Empty).Trim();
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            return SseParseResult.Ignore;
        }
        var payload = line[5..].Trim();
        if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
        {
            return SseParseResult.Done;
        }
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("delta", out var delta)
                    && delta.ValueKind == JsonValueKind.Object
                    && delta.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        return SseParseResult.FromDelta(text);
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed SSE lines
        }
        return SseParseResult.Ignore;
    }

    public static string ParseOpenAIResponse(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0)
            {
                var first = choices[0];
                if (first.TryGetProperty("message", out var msg)
                    && msg.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
            }
            throw LlmServiceException.EmptyOutput();
        }
        catch (LlmServiceException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw LlmServiceException.ParseError(ex.Message);
        }
    }

    public static SseParseResult ParseAnthropicSseLine(string rawLine)
    {
        var line = (rawLine ?? string.Empty).Trim();
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            return SseParseResult.Ignore;
        }
        var payload = line[5..].Trim();
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("type", out var typeProp)
                || typeProp.ValueKind != JsonValueKind.String)
            {
                return SseParseResult.Ignore;
            }
            var type = typeProp.GetString();
            if (string.Equals(type, "message_stop", StringComparison.Ordinal))
            {
                return SseParseResult.Done;
            }
            if (string.Equals(type, "content_block_delta", StringComparison.Ordinal)
                && doc.RootElement.TryGetProperty("delta", out var delta)
                && delta.ValueKind == JsonValueKind.Object
                && delta.TryGetProperty("text", out var textProp)
                && textProp.ValueKind == JsonValueKind.String)
            {
                var text = textProp.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    return SseParseResult.FromDelta(text);
                }
            }
        }
        catch
        {
            // Ignore malformed SSE lines
        }
        return SseParseResult.Ignore;
    }

    public static string ParseAnthropicResponse(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var block in content.EnumerateArray())
                {
                    var isText = !block.TryGetProperty("type", out var typeProp)
                        || typeProp.ValueKind != JsonValueKind.String
                        || string.Equals(typeProp.GetString(), "text", StringComparison.Ordinal);
                    if (isText
                        && block.TryGetProperty("text", out var textProp)
                        && textProp.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(textProp.GetString());
                    }
                }
                var text = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }
            throw LlmServiceException.EmptyOutput();
        }
        catch (LlmServiceException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw LlmServiceException.ParseError(ex.Message);
        }
    }

    public static List<string> ParseOllamaTagsResponse(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var list = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var models)
                && models.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in models.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameProp)
                        && nameProp.ValueKind == JsonValueKind.String)
                    {
                        var name = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            list.Add(name.Trim());
                        }
                    }
                }
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
        catch (Exception ex)
        {
            throw LlmServiceException.ParseError(ex.Message);
        }
    }

    public static string ExtractErrorMessage(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.Object
                        && err.TryGetProperty("message", out var msg)
                        && msg.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(msg.GetString()))
                    {
                        return msg.GetString()!.Trim();
                    }
                    if (err.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(err.GetString()))
                    {
                        return err.GetString()!.Trim();
                    }
                }
                if (root.TryGetProperty("message", out var topMsg)
                    && topMsg.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(topMsg.GetString()))
                {
                    return topMsg.GetString()!.Trim();
                }
                if (root.TryGetProperty("detail", out var detail)
                    && detail.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(detail.GetString()))
                {
                    return detail.GetString()!.Trim();
                }
            }
        }
        catch
        {
            // Fall through to raw UTF-8 text
        }

        var len = Math.Min(data.Length, 320);
        var raw = Encoding.UTF8.GetString(data, 0, len);
        return string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
