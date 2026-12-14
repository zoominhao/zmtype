# ZMType

macOS 原生菜单栏全局输入增强工具：监听任意输入框的输入，自动将中文翻译成地道英文，或将英文润色得更自然专业，并在光标旁浮窗中一键替换。

## Scope

解决在 Slack、浏览器、邮件、Notion、VS Code 等任意 macOS 输入框中写英文消息时的中译英与英文润色需求，支持停顿自动浮窗与全局快捷键（默认 `⌥Space`），支持 **OpenAI 兼容 API（多配置方案 / 自定义代理）**、**Anthropic Claude** 与 **本地 Ollama**。

## Getting started

前提条件：macOS 15+、Swift 6+。

运行测试、编译打包并安装到 `/Applications/ZMType.app`：

```bash
swift test
./scripts/build_app.sh
```

首次启动后：

1. 在「系统设置 → 隐私与安全性 → 辅助功能」中勾选 `ZMType`。
2. 打开 `ZMType` 设置，在 **模型配置** 中填写 OpenAI 兼容网关（支持保存多套配置方案与常用模型列表）、Claude 或本地 Ollama。
3. 在任意输入框中输入中文或英文并停顿约 1 秒（或按下 `⌥Space`），光标旁即会出现流式预览浮窗；按 `Tab` 或 `Enter` 一键替换，按 `Esc` 或继续打字关闭，也可点击顶部标签切换 **日常 / 正式 / 精简** 语气。
