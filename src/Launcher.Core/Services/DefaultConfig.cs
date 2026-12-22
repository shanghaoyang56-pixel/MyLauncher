namespace Launcher.Core.Services;

/// <summary>第一次运行、还没有 config.json 时写出的默认配置。</summary>
public static class DefaultConfig
{
    public const string Json = """
{
  "version": 1,
  "settings": {
    "theme": "system",
    "columns": 8,
    "iconSize": 48,
    "hideOnBlur": true,
    "startWithWindows": true,
    "hotkeys": {
      "togglePanel": "Alt+Q",
      "quickAsk": "Alt+W"
    },
    "api": { "enabled": true, "port": 51888 }
  },
  "aiProviders": [
    { "id": "deepseek", "baseUrl": "https://api.deepseek.com/v1", "model": "deepseek-chat", "secretRef": "deepseek" }
  ],
  "groups": [
    { "id": "home",   "name": "首页常用",   "icon": "Home24", "pinnedItems": ["vscode", "claude-web", "downloads"] },
    { "id": "ai",     "name": "AI 专区",    "icon": "Bot24" },
    { "id": "work",   "name": "工作专区",   "icon": "Briefcase24" },
    { "id": "web",    "name": "网页专区",   "icon": "Globe24" },
    { "id": "tools",  "name": "工具专区",   "icon": "Wrench24" },
    { "id": "custom", "name": "自定义专区", "icon": "Star24" }
  ],
  "items": [
    { "id": "claude-web", "group": "ai", "name": "Claude", "type": "ai-web", "target": "https://claude.ai" },
    { "id": "chatgpt-web", "group": "ai", "name": "ChatGPT", "type": "ai-web", "target": "https://chatgpt.com" },
    { "id": "deepseek-web", "group": "ai", "name": "DeepSeek", "type": "ai-web", "target": "https://chat.deepseek.com" },
    { "id": "translate", "group": "ai", "name": "翻译选中文字", "type": "ai-prompt",
      "provider": "deepseek", "prompt": "把下面的内容翻译成中文：\n{clipboard}" },
    { "id": "vscode", "group": "work", "name": "VS Code", "type": "app",
      "target": "%LOCALAPPDATA%\\Programs\\Microsoft VS Code\\Code.exe", "args": "", "runAsAdmin": false },
    { "id": "github", "group": "web", "name": "GitHub", "type": "url", "target": "https://github.com" },
    { "id": "bili", "group": "web", "name": "B站", "type": "url", "target": "https://www.bilibili.com" },
    { "id": "notepad", "group": "tools", "name": "记事本", "type": "app", "target": "notepad.exe" },
    { "id": "calc", "group": "tools", "name": "计算器", "type": "app", "target": "calc.exe" },
    { "id": "downloads", "group": "tools", "name": "下载", "type": "folder", "target": "%USERPROFILE%\\Downloads" }
  ]
}
""";
}
