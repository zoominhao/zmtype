# ZMType

跨平台原生菜单栏 / 系统托盘全局输入增强工具（macOS & Windows）：监听任意输入框的输入，自动将中文翻译成地道英文，或将英文润色得更自然专业，并在光标旁浮窗中一键替换。

## Scope

解决在 Slack、浏览器、邮件、Notion、VS Code 等任意输入框中写英文消息时的中译英与英文润色需求，支持停顿自动浮窗与全局快捷键（macOS 默认 `⌥Space`，Windows 默认 `Alt+Space`），支持 **OpenAI 兼容 API（多配置方案 / 自定义代理）**、**Anthropic Claude** 与 **本地 Ollama**。

在「设置 → 触发与交互」里可分别调整后台翻译或润色的等待时间。普通停顿默认 3 秒，可调范围为 0.5～15 秒；以中英文句号、感叹号或问号（`。` `.` `！` `!` `？` `?`）结尾时默认等 1 秒，可调范围为 0.1～10 秒，忽略末尾空白。结果完整后才弹窗，期间继续输入、发送或切换输入框会取消本次提示。快捷键和划词翻译仍可实时预览。

## Getting started

### macOS

前提条件：macOS 15+、Swift 6+。

运行测试、编译打包并安装到 `/Applications/ZMType.app`：

```bash
swift test
./scripts/build_app.sh
```

首次启动后：

1. 在「系统设置 → 隐私与安全性 → 辅助功能」中勾选 `ZMType`。
2. 打开 `ZMType` 设置，在 **模型配置** 中填写 OpenAI 兼容网关（支持保存多套配置方案与常用模型列表）、Claude 或本地 Ollama。
3. 在已启用的应用中输入中文或英文并停顿，或按 `⌥Space` 手动触发。浮窗出现后，按 `Tab` 或 `Enter` 一键替换，按 `Esc` 或继续打字关闭，也可点击顶部标签切换 **日常 / 正式 / 精简** 语气。

### Windows

前提条件：Windows 10/11、.NET 8 Desktop Runtime（编译需 .NET 8+ SDK）。

运行测试、单文件编译并安装到 `%LOCALAPPDATA%\Programs\ZMType\ZMType.exe`（含开始菜单快捷方式）：

```powershell
.\scripts\build_windows.ps1
```

首次启动后：

1. 点击系统托盘中的 `ZMType` 图标打开设置（首次未配置 API Key 时会自动弹出设置窗口），在 **模型配置** 中填写 OpenAI 兼容网关、Claude 或本地 Ollama。本机私有配置保存在 `%LOCALAPPDATA%\ZMType\settings.json`。
2. 在已启用的应用中输入中文或英文并停顿，或按 `Alt+Space` 手动触发。浮窗出现后，按 `Tab` 或 `Enter` 一键替换，按 `Esc` 或继续打字关闭，也可点击顶部标签切换 **日常 / 正式 / 精简** 语气。
