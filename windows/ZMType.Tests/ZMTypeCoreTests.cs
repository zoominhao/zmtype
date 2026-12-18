using System.Text;
using System.Text.Json;
using Xunit;
using ZMType.Core;

namespace ZMType.Tests;

public sealed class ZMTypeCoreTests
{
    [Fact]
    public void PauseDefaultsDependOnSentenceEndingPunctuation()
    {
        var settings = new AppSettings();
        Assert.Equal(3, settings.RemainingPauseSec("还在想", 0));
        Assert.Equal(1, settings.RemainingPauseSec("写完了。", 0));
    }

    [Theory]
    [InlineData(15, 10, 15, 10)]
    [InlineData(16, 11, 15, 10)]
    [InlineData(12.5, 8.5, 12.5, 8.5)]
    public void PauseLimitsSurviveReload(double normal, double period, double expectedNormal, double expectedPeriod)
    {
        var file = Path.GetTempFileName();
        try
        {
            new AppSettings { PauseDelaySec = normal, PeriodPauseDelaySec = period }.Save(file);
            var loaded = AppSettings.Load(file);
            Assert.Equal(expectedNormal, loaded.PauseDelaySec);
            Assert.Equal(expectedPeriod, loaded.PeriodPauseDelaySec);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("写好了。", 0)]
    [InlineData("All done.  \n", 0)]
    [InlineData("写好了。　", 0)]
    [InlineData("还在想", 1.4)]
    [InlineData("先等等。还有", 1.4)]
    [InlineData("v1.2", 1.4)]
    [InlineData("太好了！", 0)]
    [InlineData("OK!", 0)]
    [InlineData("还好吗？", 0)]
    [InlineData("Ready? \n", 0)]
    [InlineData("真的吗？！　", 0)]
    [InlineData("还好吗？我想", 1.4)]
    [InlineData("OK! Next", 1.4)]
    [InlineData("等等，", 1.4)]
    [InlineData(" \n", 1.4)]
    public void PauseDelayUsesSentenceEndingPunctuationAndCountsFromLastInput(string text, double expected)
    {
        var settings = new AppSettings { PauseDelaySec = 1.8, PeriodPauseDelaySec = 0.2 };
        Assert.Equal(0.2, settings.FirstPauseCheckSec);
        Assert.Equal(expected, settings.RemainingPauseSec(text, 0.4), 3);
        Assert.Equal(0, settings.RemainingPauseSec(text, 2));
    }

    [Fact]
    public void PeriodDelayIsIndependentAndBackwardCompatible()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"PauseDelaySec":0.6}""")!;
        Assert.Equal(1, settings.PeriodPauseDelaySec);
        settings.PeriodPauseDelaySec = 0.9;
        var saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings.Clone()))!;
        Assert.Equal(0.6, saved.FirstPauseCheckSec);
        Assert.Equal(0.3, saved.RemainingPauseSec("好了。", 0.6), 3);
    }

    [Fact]
    public void ClassifyChineseAndMixedText()
    {
        var settings = new AppSettings();
        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.TranslateZhToEn),
            TextClassifier.Classify("今天下午我们同步一下 API 设计的进度", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Skip("too_short_zh"),
            TextClassifier.Classify("好", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.TranslateZhToEn),
            TextClassifier.Classify("好", isManualTrigger: true, settings));
    }

    [Fact]
    public void ClassifyEnglishText()
    {
        var settings = new AppSettings();
        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.PolishEn),
            TextClassifier.Classify("I will check this issue tomorrow morning.", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Skip("too_short_en"),
            TextClassifier.Classify("looks good", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.PolishEn),
            TextClassifier.Classify("looks good", isManualTrigger: true, settings));

        settings.AutoPolishEnglish = false;
        Assert.Equal(
            ClassificationOutcome.Skip("auto_polish_disabled"),
            TextClassifier.Classify("I will check this issue tomorrow morning.", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.PolishEn),
            TextClassifier.Classify("I will check this issue tomorrow morning.", isManualTrigger: true, settings));
    }

    [Fact]
    public void ClassifySkipsUrlsNumbersPathsAndCode()
    {
        var settings = new AppSettings();
        Assert.Equal(
            ClassificationOutcome.Skip("url_or_path"),
            TextClassifier.Classify("https://example.com/docs/getting-started", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Skip("url_or_path"),
            TextClassifier.Classify(@"C:\Users\dev\Documents\notes.txt", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Skip("symbols_only"),
            TextClassifier.Classify("123456 - 7890", isManualTrigger: false, settings));

        Assert.Equal(
            ClassificationOutcome.Skip("code_like"),
            TextClassifier.Classify("if (a == b) { return c(); }", isManualTrigger: false, settings));
    }

    [Fact]
    public void ClassifyReadSelectionDistinguishesWordSentenceAndChinese()
    {
        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.ExplainWordEnToZh),
            TextClassifier.ClassifyReadSelection("idempotent", isManualTrigger: false));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.ExplainWordEnToZh),
            TextClassifier.ClassifyReadSelection("trade-off analysis", isManualTrigger: false));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.TranslateEnToZh),
            TextClassifier.ClassifyReadSelection("Are we still on track for the Friday release build?", isManualTrigger: false));

        Assert.Equal(
            ClassificationOutcome.Skip("no_foreign_text"),
            TextClassifier.ClassifyReadSelection("明天下午三点开会同步进度", isManualTrigger: false));

        Assert.Equal(
            ClassificationOutcome.Process(TextTaskKind.TranslateZhToEn),
            TextClassifier.ClassifyReadSelection("明天下午三点开会同步进度", isManualTrigger: true));

        Assert.Equal(
            ClassificationOutcome.Skip("code_like"),
            TextClassifier.ClassifyReadSelection("if (a == b) { return c(); }", isManualTrigger: false));
    }

    [Fact]
    public void PromptBuilderIncludesGlossaryExtraContextAndSanitizesOutput()
    {
        var defaultSettings = new AppSettings();
        var normalPair = PromptBuilder.Build(
            "帮我看下这个问题",
            TextTaskKind.TranslateZhToEn,
            WritingTone.Casual,
            defaultSettings);
        Assert.DoesNotContain("Conversation context / extra instructions", normalPair.SystemPrompt);

        var settings = new AppSettings
        {
            GlobalGlossary = "CI = Continuous Integration / PR = Pull Request",
            UserProfileContext = "Software engineer"
        };

        var pair = PromptBuilder.Build(
            "请帮我检查一下 CI 上的 PR 测试结果",
            TextTaskKind.TranslateZhToEn,
            WritingTone.Professional,
            settings,
            extraContext: "The teammate just asked: Did the Friday release build pass?");

        Assert.Contains("CI = Continuous Integration", pair.SystemPrompt);
        Assert.Contains("Software engineer", pair.SystemPrompt);
        Assert.Contains("professional", pair.SystemPrompt);
        Assert.Contains("Conversation context / extra instructions", pair.SystemPrompt);
        Assert.Contains("Did the Friday release build pass?", pair.SystemPrompt);

        Assert.Equal(
            "Please check the CI test.",
            PromptBuilder.SanitizeModelOutput("```\nPlease check the CI test.\n```", "请检查"));

        Assert.Equal(
            "Sounds good to me.",
            PromptBuilder.SanitizeModelOutput("\"Sounds good to me.\"", "我觉得可以"));

        Assert.Equal(
            "\"Hello\"",
            PromptBuilder.SanitizeModelOutput("\"Hello\"", "\"你好\""));
    }

    [Fact]
    public void ValidatedEndpointBlocksMetadataHosts()
    {
        Assert.NotNull(LlmService.ValidatedEndpoint("https://api.openai.com/v1/chat/completions"));
        Assert.NotNull(LlmService.ValidatedEndpoint("http://127.0.0.1:11434/v1/chat/completions"));
        Assert.Null(LlmService.ValidatedEndpoint("http://169.254.169.254/latest/meta-data"));
        Assert.Null(LlmService.ValidatedEndpoint("http://metadata.google.internal/computeMetadata/v1"));
        Assert.Null(LlmService.ValidatedEndpoint("file:///C:/Windows/win.ini"));
    }

    [Fact]
    public void ParseOpenAIStreamingAndNonStreaming()
    {
        var line1 = """data: {"choices":[{"delta":{"content":"Hello "}}]}""";
        var line2 = """data: {"choices":[{"delta":{"content":"world"}}]}""";
        var doneLine = "data: [DONE]";

        Assert.Equal(SseParseResult.FromDelta("Hello "), LlmService.ParseOpenAISseLine(line1));
        Assert.Equal(SseParseResult.FromDelta("world"), LlmService.ParseOpenAISseLine(line2));
        Assert.Equal(SseParseResult.Done, LlmService.ParseOpenAISseLine(doneLine));
        Assert.Equal(SseParseResult.Ignore, LlmService.ParseOpenAISseLine("event: ping"));

        var json = Encoding.UTF8.GetBytes("""{"choices":[{"message":{"content":"Polished sentence."}}]}""");
        Assert.Equal("Polished sentence.", LlmService.ParseOpenAIResponse(json));
    }

    [Fact]
    public void ParseAnthropicStreamingAndNonStreaming()
    {
        var deltaLine = """data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Hi there"}}""";
        var stopLine = """data: {"type":"message_stop"}""";

        Assert.Equal(SseParseResult.FromDelta("Hi there"), LlmService.ParseAnthropicSseLine(deltaLine));
        Assert.Equal(SseParseResult.Done, LlmService.ParseAnthropicSseLine(stopLine));

        var json = Encoding.UTF8.GetBytes("""{"content":[{"type":"text","text":"Clean reply."}]}""");
        Assert.Equal("Clean reply.", LlmService.ParseAnthropicResponse(json));
    }

    [Fact]
    public void ParseOllamaTagsResponse()
    {
        var json = Encoding.UTF8.GetBytes("""{"models":[{"name":"qwen2.5:7b"},{"name":"gemma3:4b"}]}""");
        Assert.Equal(["gemma3:4b", "qwen2.5:7b"], LlmService.ParseOllamaTagsResponse(json));
    }

    [Fact]
    public void SettingsPersistenceProfilesAndAllowlist()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"ZMTypeTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var settingsFile = Path.Combine(tmpDir, "settings.json");

            var settings = new AppSettings
            {
                OpenAIBaseUrl = "https://gateway.example.invalid/v1",
                OpenAIApiKey = "unit-test-placeholder-a",
                OpenAIModel = "fast-model",
                OpenAIPresetModels = ["fast-model", "accurate-model"]
            };
            var p1 = settings.SaveCurrentAsProfile("Work Proxy");

            settings.OpenAIBaseUrl = "https://api.openai.com/v1";
            settings.OpenAIApiKey = "unit-test-placeholder-b";
            settings.OpenAIModel = "gpt-4o-mini";
            var p2 = settings.SaveCurrentAsProfile("Personal OpenAI");

            settings.SelectProfile(p1.Id);
            Assert.Equal("https://gateway.example.invalid/v1", settings.OpenAIBaseUrl);
            Assert.Equal("fast-model", settings.OpenAIModel);
            Assert.Equal("Work Proxy · fast-model", settings.ActiveModelLabel);

            settings.GlobalGlossary = "SDK / API / CI";
            settings.UserProfileContext = "Software Engineer";
            var teams = AppSettings.SupportedApps.First(a => a.Id == "teams");
            settings.SetSupportedAppEnabled(teams, true);
            settings.AddCustomSupportedApp("MyCustomChat.exe", enableImmediately: true);
            settings.Save(settingsFile);

            var loaded = AppSettings.Load(settingsFile);
            Assert.Equal(2, loaded.CustomProfiles.Count);
            Assert.Equal(p1.Id, loaded.SelectedProfileId);
            Assert.Equal("unit-test-placeholder-a", loaded.OpenAIApiKey);
            Assert.Equal("SDK / API / CI", loaded.GlobalGlossary);
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("ZMType"));
            Assert.True(loaded.IsProcessEnabledForAutoTrigger("slack.exe"));
            Assert.True(loaded.IsProcessEnabledForAutoTrigger("ms-teams"));
            Assert.True(loaded.IsProcessEnabledForAutoTrigger("MyCustomChat"));
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("WindowsTerminal.exe"));
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("chrome"));

            loaded.SetSupportedAppEnabled(teams, false);
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("ms-teams"));
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("Teams"));

            loaded.RemoveCustomSupportedApp("MyCustomChat");
            Assert.False(loaded.IsProcessEnabledForAutoTrigger("MyCustomChat"));
            Assert.DoesNotContain("MyCustomChat", loaded.CustomSupportedProcessNames);

            loaded.DeleteSelectedProfile();
            Assert.Single(loaded.CustomProfiles);
            Assert.Equal(p2.Id, loaded.SelectedProfileId);
            Assert.Equal("gpt-4o-mini", loaded.OpenAIModel);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }
}
