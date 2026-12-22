namespace Launcher.Core.Services;

/// <summary>第一次运行、还没有 config.json 时写出的默认配置。</summary>
public static class DefaultConfig
{
    public const string Json = """
{
  "version": 3,
  "settings": {
    "theme": "system",
    "columns": 8,
    "iconSize": 56,
    "windowWidth": 960,
    "windowHeight": 600,
    "hideOnBlur": true,
    "startWithWindows": true,
    "wallpaper": "",
    "wallpaperDim": 0.25,
    "searchEngine": "bing",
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
    { "id": "home",   "name": "首页常用",   "icon": "Home24",
      "pinnedItems": ["chatgpt-web", "claude-web", "deepseek-web", "kimi-web", "github", "bili", "vscode", "downloads"] },
    { "id": "ai",     "name": "AI 专区",    "icon": "Bot24" },
    { "id": "work",   "name": "工作专区",   "icon": "Briefcase24" },
    { "id": "web",    "name": "网页专区",   "icon": "Globe24" },
    { "id": "tools",  "name": "工具专区",   "icon": "Wrench24" },
    { "id": "custom", "name": "自定义专区", "icon": "Star24" }
  ],
  "items": [
    { "id": "chatgpt-web",  "group": "ai", "name": "ChatGPT",  "type": "ai-web", "target": "https://chatgpt.com" },
    { "id": "claude-web",   "group": "ai", "name": "Claude",   "type": "ai-web", "target": "https://claude.ai" },
    { "id": "deepseek-web", "group": "ai", "name": "DeepSeek", "type": "ai-web", "target": "https://chat.deepseek.com" },
    { "id": "kimi-web",     "group": "ai", "name": "Kimi",     "type": "ai-web", "target": "https://www.kimi.com" },
    { "id": "doubao-web",   "group": "ai", "name": "豆包",     "type": "ai-web", "target": "https://www.doubao.com" },
    { "id": "gemini-web",   "group": "ai", "name": "Gemini",   "type": "ai-web", "target": "https://gemini.google.com" },
    { "id": "qwen-web",     "group": "ai", "name": "千问",     "type": "ai-web", "target": "https://www.qianwen.com" },
    { "id": "translate", "group": "ai", "name": "翻译选中文字", "type": "ai-prompt",
      "provider": "deepseek", "prompt": "把下面的内容翻译成中文：\n{clipboard}" },

    { "id": "vscode", "group": "work", "name": "VS Code", "type": "app",
      "target": "%LOCALAPPDATA%\\Programs\\Microsoft VS Code\\Code.exe", "args": "", "runAsAdmin": false },
    { "id": "github", "group": "work", "name": "GitHub", "type": "url", "target": "https://github.com" },
    { "id": "boss",   "group": "work", "name": "Boss直聘", "type": "url", "target": "https://www.zhipin.com" },

    { "id": "bili",   "group": "web", "name": "哔哩哔哩", "type": "url", "target": "https://www.bilibili.com" },
    { "id": "zhihu",  "group": "web", "name": "知乎",     "type": "url", "target": "https://www.zhihu.com" },
    { "id": "juejin", "group": "web", "name": "掘金",     "type": "url", "target": "https://juejin.cn" },
    { "id": "csdn",   "group": "web", "name": "CSDN",     "type": "url", "target": "https://www.csdn.net" },

    { "id": "notepad",   "group": "tools", "name": "记事本", "type": "app",    "target": "notepad.exe" },
    { "id": "calc",      "group": "tools", "name": "计算器", "type": "app",    "target": "calc.exe" },
    { "id": "downloads", "group": "tools", "name": "下载",   "type": "folder", "target": "%USERPROFILE%\\Downloads" },
    { "id": "ipconfig",  "group": "tools", "name": "查看 IP", "type": "script", "target": "ipconfig", "allowApi": true }
  ]
}
""";
}
