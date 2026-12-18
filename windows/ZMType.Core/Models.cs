using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZMType.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LlmEngineKind
{
    OpenAICompatible,
    Anthropic,
    Ollama
}

public static class LlmEngineKindExtensions
{
    public static string DisplayName(this LlmEngineKind kind) => kind switch
    {
        LlmEngineKind.OpenAICompatible => "OpenAI 兼容 API（支持自定义代理）",
        LlmEngineKind.Anthropic => "Anthropic Claude API",
        LlmEngineKind.Ollama => "本地 Ollama（离线免 Key）",
        _ => kind.ToString()
    };

    public static string ShortName(this LlmEngineKind kind) => kind switch
    {
        LlmEngineKind.OpenAICompatible => "OpenAI API",
        LlmEngineKind.Anthropic => "Claude",
        LlmEngineKind.Ollama => "Ollama",
        _ => kind.ToString()
    };
}

public sealed class CustomApiProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "自定义配置";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "gpt-4o-mini";
    public List<string> PresetModels { get; set; } = [];

    public CustomApiProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        BaseUrl = BaseUrl,
        ApiKey = ApiKey,
        Model = Model,
        PresetModels = [.. PresetModels]
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WritingTone
{
    Casual,
    Professional,
    Concise
}

public static class WritingToneExtensions
{
    public static string ShortLabel(this WritingTone tone) => tone switch
    {
        WritingTone.Casual => "日常",
        WritingTone.Professional => "正式",
        WritingTone.Concise => "精简",
        _ => tone.ToString()
    };

    public static string DisplayName(this WritingTone tone) => tone switch
    {
        WritingTone.Casual => "Casual · 日常自然（Slack / 聊天）",
        WritingTone.Professional => "Professional · 职场正式（邮件 / 文档）",
        WritingTone.Concise => "Concise · 精简直接（短消息 / 评论）",
        _ => tone.ToString()
    };

    public static string PromptGuidance(this WritingTone tone) => tone switch
    {
        WritingTone.Casual => "Natural, friendly, conversational English suitable for Slack or daily team chat.",
        WritingTone.Professional => "Clear, polite, polished professional English suitable for emails, PRs, or cross-team docs.",
        WritingTone.Concise => "Brief, direct, crisp English with zero filler words while keeping the exact meaning.",
        _ => "Natural, clear English."
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextTaskKind
{
    TranslateZhToEn,
    PolishEn,
    TranslateEnToZh,
    ExplainWordEnToZh
}

public static class TextTaskKindExtensions
{
    public static string BadgeLabel(this TextTaskKind kind) => kind switch
    {
        TextTaskKind.TranslateZhToEn => "中 → 英",
        TextTaskKind.PolishEn => "英文润色",
        TextTaskKind.TranslateEnToZh => "英 → 中",
        TextTaskKind.ExplainWordEnToZh => "词义解析",
        _ => kind.ToString()
    };

    public static bool IsReadMode(this TextTaskKind kind) =>
        kind is TextTaskKind.TranslateEnToZh or TextTaskKind.ExplainWordEnToZh;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SelectionTranslateTriggerMode
{
    HotkeyOnly,
    MiniIcon,
    DirectPopup
}

public static class SelectionTranslateTriggerModeExtensions
{
    public static string DisplayName(this SelectionTranslateTriggerMode mode) => mode switch
    {
        SelectionTranslateTriggerMode.HotkeyOnly => "仅全局快捷键触发（不自动弹划词浮窗）",
        SelectionTranslateTriggerMode.MiniIcon => "划词后显示迷你角标 ✦，点击翻译（推荐）",
        SelectionTranslateTriggerMode.DirectPopup => "划词后直接弹出翻译浮窗",
        _ => mode.ToString()
    };

    public static string ShortLabel(this SelectionTranslateTriggerMode mode) => mode switch
    {
        SelectionTranslateTriggerMode.HotkeyOnly => "仅快捷键",
        SelectionTranslateTriggerMode.MiniIcon => "迷你角标",
        SelectionTranslateTriggerMode.DirectPopup => "直接浮窗",
        _ => mode.ToString()
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HotkeyPreset
{
    AltSpace,
    CtrlShiftE,
    CtrlAltSpace,
    CtrlShiftJ
}

public static class HotkeyPresetExtensions
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModNoRepeat = 0x4000;

    public const uint VkSpace = 0x20;
    public const uint VkE = 0x45;
    public const uint VkJ = 0x4A;

    public static string DisplayName(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltSpace => "Alt + Space（推荐）",
        HotkeyPreset.CtrlShiftE => "Ctrl + Shift + E",
        HotkeyPreset.CtrlAltSpace => "Ctrl + Alt + Space",
        HotkeyPreset.CtrlShiftJ => "Ctrl + Shift + J",
        _ => preset.ToString()
    };

    public static string ShortLabel(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltSpace => "Alt+Space",
        HotkeyPreset.CtrlShiftE => "Ctrl+Shift+E",
        HotkeyPreset.CtrlAltSpace => "Ctrl+Alt+Space",
        HotkeyPreset.CtrlShiftJ => "Ctrl+Shift+J",
        _ => preset.ToString()
    };

    public static uint Win32Modifiers(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltSpace => ModAlt | ModNoRepeat,
        HotkeyPreset.CtrlShiftE => ModControl | ModShift | ModNoRepeat,
        HotkeyPreset.CtrlAltSpace => ModControl | ModAlt | ModNoRepeat,
        HotkeyPreset.CtrlShiftJ => ModControl | ModShift | ModNoRepeat,
        _ => ModAlt | ModNoRepeat
    };

    public static uint Win32VirtualKey(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.AltSpace or HotkeyPreset.CtrlAltSpace => VkSpace,
        HotkeyPreset.CtrlShiftE => VkE,
        HotkeyPreset.CtrlShiftJ => VkJ,
        _ => VkSpace
    };
}

public sealed record SupportedAppDefinition(
    string Id,
    string DisplayName,
    string Category,
    IReadOnlyList<string> ProcessNames)
{
    public string ProcessDisplayLabel => string.Join(" / ", ProcessNames);
}

public sealed class AppSettings
{
    public static readonly IReadOnlyList<SupportedAppDefinition> SupportedApps =
    [
        // 沟通聊天
        new("slack", "Slack", "沟通聊天", ["slack"]),
        new("teams", "Microsoft Teams", "沟通聊天", ["ms-teams", "Teams"]),
        new("discord", "Discord", "沟通聊天", ["Discord"]),
        new("wechat", "微信 / WeChat", "沟通聊天", ["WeChat", "Weixin"]),
        new("feishu", "飞书 / Lark", "沟通聊天", ["Feishu", "Lark"]),
        new("dingtalk", "钉钉 / DingTalk", "沟通聊天", ["DingTalk"]),
        new("telegram", "Telegram", "沟通聊天", ["Telegram"]),
        new("whatsapp", "WhatsApp", "沟通聊天", ["WhatsApp"]),
        new("qq", "QQ", "沟通聊天", ["QQ"]),

        // 浏览器
        new("chrome", "Google Chrome", "浏览器", ["chrome"]),
        new("edge", "Microsoft Edge", "浏览器", ["msedge"]),
        new("firefox", "Mozilla Firefox", "浏览器", ["firefox"]),
        new("brave", "Brave", "浏览器", ["brave"]),
        new("arc", "Arc", "浏览器", ["Arc"]),

        // 邮件与文档
        new("outlook", "Microsoft Outlook", "邮件与文档", ["olk", "OUTLOOK"]),
        new("notion", "Notion", "邮件与文档", ["Notion"]),
        new("linear", "Linear", "邮件与文档", ["Linear"]),
        new("obsidian", "Obsidian", "邮件与文档", ["Obsidian"]),
        new("word", "Microsoft Word", "邮件与文档", ["WINWORD"]),
        new("powerpoint", "Microsoft PowerPoint", "邮件与文档", ["POWERPNT"]),
        new("wps", "WPS Office", "邮件与文档", ["wps"]),
        new("notepad", "记事本 / Notepad", "邮件与文档", ["Notepad"]),

        // 开发工具
        new("vscode", "Visual Studio Code", "开发工具", ["Code"]),
        new("cursor", "Cursor", "开发工具", ["Cursor"]),
        new("visualstudio", "Visual Studio", "开发工具", ["devenv"]),
        new("rider", "JetBrains Rider", "开发工具", ["rider64"]),
        new("idea", "IntelliJ IDEA", "开发工具", ["idea64"]),
        new("sublime", "Sublime Text", "开发工具", ["sublime_text"]),
        new("notepadpp", "Notepad++", "开发工具", ["notepad++"])
    ];

    public static readonly IReadOnlyList<string> DefaultEnabledProcessNames =
    [
        "slack"
    ];

    public static readonly IReadOnlyList<string> DefaultOpenAIPresetModels =
    [
        "gpt-4o-mini",
        "gpt-4.1-mini",
        "gpt-4.1",
        "deepseek-chat"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // Engine configuration
    public LlmEngineKind EngineKind { get; set; } = LlmEngineKind.OpenAICompatible;

    // OpenAI-compatible active fields + saved multi-gateway profiles (stored locally only)
    public string OpenAIBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAIApiKey { get; set; } = string.Empty;
    public string OpenAIModel { get; set; } = "gpt-4o-mini";
    public List<string> OpenAIPresetModels { get; set; } = [.. DefaultOpenAIPresetModels];
    public List<CustomApiProfile> CustomProfiles { get; set; } = [];
    public Guid? SelectedProfileId { get; set; }

    public string AnthropicBaseUrl { get; set; } = "https://api.anthropic.com";
    public string AnthropicApiKey { get; set; } = string.Empty;
    public string AnthropicModel { get; set; } = "claude-sonnet-4-5";

    public string OllamaBaseUrl { get; set; } = "http://127.0.0.1:11434";
    public string OllamaModel { get; set; } = "qwen2.5:7b";

    // Trigger & interaction
    public bool AutoTriggerEnabled { get; set; } = true;
    public double PauseDelaySec { get; set; } = 3.0;
    public double PeriodPauseDelaySec { get; set; } = 1.0;

    [JsonIgnore]
    public double FirstPauseCheckSec => Math.Min(PauseDelaySec, PeriodPauseDelaySec);

    public double RemainingPauseSec(string text, double elapsed)
    {
        var trimmed = text.TrimEnd();
        var endsSentence = trimmed.Length > 0 && trimmed[^1] is '。' or '.' or '！' or '!' or '？' or '?';
        var delay = endsSentence ? PeriodPauseDelaySec : PauseDelaySec;
        return Math.Max(0, delay - elapsed);
    }

    public HotkeyPreset HotkeyPreset { get; set; } = HotkeyPreset.AltSpace;
    public WritingTone DefaultTone { get; set; } = WritingTone.Casual;
    public bool PreferPasteReplacement { get; set; } = false;
    public bool AutoPolishEnglish { get; set; } = true;
    public int MinEnglishWordsForAutoPolish { get; set; } = 3;
    public int MinChineseCharsForAutoTranslate { get; set; } = 2;
    public SelectionTranslateTriggerMode SelectionTriggerMode { get; set; } = SelectionTranslateTriggerMode.MiniIcon;
    public bool SelectionOnlyInEnabledApps { get; set; } = true;

    // Context & opt-in app allowlist
    public string GlobalGlossary { get; set; } = string.Empty;
    public string UserProfileContext { get; set; } = string.Empty;
    public List<string> EnabledProcessNames { get; set; } = [.. DefaultEnabledProcessNames];
    public List<string> CustomSupportedProcessNames { get; set; } = [];

    [JsonIgnore]
    public CustomApiProfile? ActiveProfile =>
        SelectedProfileId is Guid id
            ? CustomProfiles.FirstOrDefault(p => p.Id == id)
            : null;

    public void SelectProfile(Guid? profileId)
    {
        SelectedProfileId = profileId;
        if (profileId is not Guid id)
        {
            return;
        }
        var profile = CustomProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is null)
        {
            return;
        }
        OpenAIBaseUrl = profile.BaseUrl;
        OpenAIApiKey = profile.ApiKey;
        OpenAIModel = profile.Model;
        if (profile.PresetModels.Count > 0)
        {
            OpenAIPresetModels = [.. profile.PresetModels];
        }
    }

    /// <summary>
    /// Keeps the currently selected profile synchronized when the user edits Base URL, API Key, or Model.
    /// </summary>
    public void SyncActiveProfileFromFields()
    {
        if (SelectedProfileId is not Guid id)
        {
            return;
        }
        var profile = CustomProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is null)
        {
            return;
        }
        profile.BaseUrl = OpenAIBaseUrl;
        profile.ApiKey = OpenAIApiKey;
        profile.Model = OpenAIModel;
        profile.PresetModels = [.. OpenAIPresetModels];
    }

    public CustomApiProfile SaveCurrentAsProfile(string rawName)
    {
        var trimmedName = (rawName ?? string.Empty).Trim();
        var name = string.IsNullOrEmpty(trimmedName)
            ? $"自定义配置 {CustomProfiles.Count + 1}"
            : trimmedName;
        var profile = new CustomApiProfile
        {
            Id = Guid.NewGuid(),
            Name = name,
            BaseUrl = OpenAIBaseUrl,
            ApiKey = OpenAIApiKey,
            Model = OpenAIModel,
            PresetModels = [.. OpenAIPresetModels]
        };
        CustomProfiles.Add(profile);
        SelectedProfileId = profile.Id;
        return profile;
    }

    public void DeleteSelectedProfile()
    {
        if (SelectedProfileId is not Guid id)
        {
            return;
        }
        CustomProfiles.RemoveAll(p => p.Id == id);
        SelectedProfileId = CustomProfiles.FirstOrDefault()?.Id;
        if (SelectedProfileId is Guid nextId)
        {
            SelectProfile(nextId);
        }
    }

    [JsonIgnore]
    public string ActiveModelLabel => EngineKind switch
    {
        LlmEngineKind.OpenAICompatible => BuildOpenAIModelLabel(),
        LlmEngineKind.Anthropic => string.IsNullOrWhiteSpace(AnthropicModel) ? "Claude" : AnthropicModel.Trim(),
        LlmEngineKind.Ollama => $"Ollama · {(string.IsNullOrWhiteSpace(OllamaModel) ? "qwen2.5:7b" : OllamaModel.Trim())}",
        _ => "AI"
    };

    private string BuildOpenAIModelLabel()
    {
        var modelName = string.IsNullOrWhiteSpace(OpenAIModel) ? "OpenAI API" : OpenAIModel.Trim();
        var profileName = ActiveProfile?.Name?.Trim();
        return !string.IsNullOrEmpty(profileName)
            ? $"{profileName} · {modelName}"
            : modelName;
    }

    [JsonIgnore]
    public bool IsActiveEngineConfigured => EngineKind switch
    {
        LlmEngineKind.OpenAICompatible =>
            !string.IsNullOrWhiteSpace(OpenAIApiKey) && !string.IsNullOrWhiteSpace(OpenAIBaseUrl),
        LlmEngineKind.Anthropic =>
            !string.IsNullOrWhiteSpace(AnthropicApiKey),
        LlmEngineKind.Ollama =>
            !string.IsNullOrWhiteSpace(OllamaBaseUrl) && !string.IsNullOrWhiteSpace(OllamaModel),
        _ => false
    };

    public bool IsProcessEnabledForAutoTrigger(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }
        if (string.Equals(normalized, "ZMType", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return EnabledProcessNames.Any(entry =>
            string.Equals(NormalizeProcessName(entry), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsSupportedAppEnabled(SupportedAppDefinition app) =>
        app.ProcessNames.Any(IsProcessEnabledForAutoTrigger);

    public void SetSupportedAppEnabled(SupportedAppDefinition app, bool enabled)
    {
        foreach (var proc in app.ProcessNames)
        {
            SetProcessEnabled(proc, enabled);
        }
    }

    public void SetProcessEnabled(string rawProcessName, bool enabled)
    {
        var normalized = NormalizeProcessName(rawProcessName);
        if (string.IsNullOrEmpty(normalized)
            || string.Equals(normalized, "ZMType", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (enabled)
        {
            if (!EnabledProcessNames.Any(x =>
                string.Equals(NormalizeProcessName(x), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                EnabledProcessNames.Add(normalized);
            }
        }
        else
        {
            EnabledProcessNames.RemoveAll(x =>
                string.Equals(NormalizeProcessName(x), normalized, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void AddCustomSupportedApp(string rawProcessName, bool enableImmediately = true)
    {
        var normalized = NormalizeProcessName(rawProcessName);
        if (string.IsNullOrEmpty(normalized)
            || string.Equals(normalized, "ZMType", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var builtin = SupportedApps.FirstOrDefault(app =>
            app.ProcessNames.Any(p => string.Equals(NormalizeProcessName(p), normalized, StringComparison.OrdinalIgnoreCase)));
        if (builtin is not null)
        {
            if (enableImmediately)
            {
                SetSupportedAppEnabled(builtin, true);
            }
            return;
        }

        if (!CustomSupportedProcessNames.Any(x =>
            string.Equals(NormalizeProcessName(x), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            CustomSupportedProcessNames.Add(normalized);
        }

        if (enableImmediately)
        {
            SetProcessEnabled(normalized, true);
        }
    }

    public void RemoveCustomSupportedApp(string rawProcessName)
    {
        var normalized = NormalizeProcessName(rawProcessName);
        if (string.IsNullOrEmpty(normalized))
        {
            return;
        }
        CustomSupportedProcessNames.RemoveAll(x =>
            string.Equals(NormalizeProcessName(x), normalized, StringComparison.OrdinalIgnoreCase));
        SetProcessEnabled(normalized, false);
    }

    [JsonIgnore]
    public string EnabledAppsSummary
    {
        get
        {
            var names = new List<string>();
            foreach (var app in SupportedApps)
            {
                if (IsSupportedAppEnabled(app))
                {
                    names.Add(app.DisplayName);
                }
            }
            foreach (var custom in CustomSupportedProcessNames)
            {
                if (IsProcessEnabledForAutoTrigger(custom))
                {
                    names.Add(custom);
                }
            }
            if (names.Count == 0)
            {
                return "未勾选任何应用";
            }
            if (names.Count <= 2)
            {
                return string.Join("、", names);
            }
            return $"{names[0]}、{names[1]} 等 {names.Count} 个";
        }
    }

    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }
        var trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }
        return trimmed;
    }

    public AppSettings Clone() => new()
    {
        EngineKind = EngineKind,
        OpenAIBaseUrl = OpenAIBaseUrl,
        OpenAIApiKey = OpenAIApiKey,
        OpenAIModel = OpenAIModel,
        OpenAIPresetModels = [.. OpenAIPresetModels],
        CustomProfiles = CustomProfiles.Select(p => p.Clone()).ToList(),
        SelectedProfileId = SelectedProfileId,
        AnthropicBaseUrl = AnthropicBaseUrl,
        AnthropicApiKey = AnthropicApiKey,
        AnthropicModel = AnthropicModel,
        OllamaBaseUrl = OllamaBaseUrl,
        OllamaModel = OllamaModel,
        AutoTriggerEnabled = AutoTriggerEnabled,
        PauseDelaySec = PauseDelaySec,
        PeriodPauseDelaySec = PeriodPauseDelaySec,
        HotkeyPreset = HotkeyPreset,
        DefaultTone = DefaultTone,
        PreferPasteReplacement = PreferPasteReplacement,
        AutoPolishEnglish = AutoPolishEnglish,
        MinEnglishWordsForAutoPolish = MinEnglishWordsForAutoPolish,
        MinChineseCharsForAutoTranslate = MinChineseCharsForAutoTranslate,
        SelectionTriggerMode = SelectionTriggerMode,
        SelectionOnlyInEnabledApps = SelectionOnlyInEnabledApps,
        GlobalGlossary = GlobalGlossary,
        UserProfileContext = UserProfileContext,
        EnabledProcessNames = [.. EnabledProcessNames],
        CustomSupportedProcessNames = [.. CustomSupportedProcessNames]
    };

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZMType");

    public static string SettingsFilePath =>
        Path.Combine(AppDataDirectory, "settings.json");

    public static AppSettings Load(string? filePath = null)
    {
        var path = filePath ?? SettingsFilePath;
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var decoded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (decoded is not null)
                {
                    decoded.NormalizeAfterLoad();
                    return decoded;
                }
            }
        }
        catch
        {
            // Fallback to defaults if config is corrupted
        }
        return new AppSettings();
    }

    public void Save(string? filePath = null)
    {
        var path = filePath ?? SettingsFilePath;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var json = JsonSerializer.Serialize(this, JsonOptions);
            var tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            // Non-fatal persistence failure
        }
    }

    private void NormalizeAfterLoad()
    {
        OpenAIPresetModels ??= [.. DefaultOpenAIPresetModels];
        CustomProfiles ??= [];
        EnabledProcessNames ??= [.. DefaultEnabledProcessNames];
        CustomSupportedProcessNames ??= [];
        OpenAIBaseUrl ??= "https://api.openai.com/v1";
        OpenAIApiKey ??= string.Empty;
        OpenAIModel ??= "gpt-4o-mini";
        AnthropicBaseUrl ??= "https://api.anthropic.com";
        AnthropicApiKey ??= string.Empty;
        AnthropicModel ??= "claude-sonnet-4-5";
        OllamaBaseUrl ??= "http://127.0.0.1:11434";
        OllamaModel ??= "qwen2.5:7b";
        GlobalGlossary ??= string.Empty;
        UserProfileContext ??= string.Empty;
        PauseDelaySec = Math.Clamp(PauseDelaySec, 0.5, 15.0);
        PeriodPauseDelaySec = Math.Clamp(PeriodPauseDelaySec, 0.1, 10.0);
        MinChineseCharsForAutoTranslate = Math.Clamp(MinChineseCharsForAutoTranslate, 1, 20);
        MinEnglishWordsForAutoPolish = Math.Clamp(MinEnglishWordsForAutoPolish, 1, 20);

        if (SelectedProfileId is Guid id && CustomProfiles.All(p => p.Id != id))
        {
            SelectedProfileId = null;
        }
    }
}
