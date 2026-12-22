# MyLauncher

自用的 Windows 启动器。按 **Alt+Q** 呼出一个分区面板，点图标打开常用软件、文件夹、文件和网站。

这是设计文档里的**第一步「骨架能用」**：托盘常驻、单实例、Alt+Q 呼出和收起、从 `config.json` 读取六个分区、点击启动 app / folder / file / url 四类条目。AI 专区的网页条目（`ai-web`）第一版先在默认浏览器里打开。

## 环境要求

- Windows 10 或 Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（只运行不编译的话装 .NET 10 Desktop Runtime 就够）

确认 SDK 装好了：

```powershell
dotnet --list-sdks
```

## 编译和运行

在仓库根目录（有 `MyLauncher.sln` 的地方）打开 PowerShell：

```powershell
# 编译
dotnet build MyLauncher.sln -c Release

# 直接运行
dotnet run --project src/Launcher.App -c Release
```

也可以用 Visual Studio 2022（17.14 及以上，带“.NET 桌面开发”工作负载）打开 `MyLauncher.sln`，把 `Launcher.App` 设为启动项目后按 F5。

### 发布成一个文件夹，平时就用它

```powershell
dotnet publish src/Launcher.App -c Release -r win-x64 --self-contained false -o publish
```

`publish\MyLauncher.exe` 就是启动器，整个文件夹大约 300 KB（依赖本机装好的 .NET 10 运行时）。可以把它放到固定位置，再把 `MyLauncher.exe` 的快捷方式放进 `shell:startup`（Win+R 输入这个回车）就能开机自启；程序内的开机自启开关放在第二步。

## 怎么用

| 操作 | 方式 |
| --- | --- |
| 呼出或收起面板 | **Alt+Q**（在 config.json 里可改）；左键点托盘图标也能呼出 |
| 切换分区 | 点左侧分区栏，或 Ctrl+1 到 Ctrl+6 |
| 启动条目 | 点图标；键盘用 Tab / 方向键移动，回车或空格启动 |
| 更多操作 | 右键图标：启动、以管理员身份运行、打开所在位置 |
| 收起 | Esc、点面板外面，或切到别的窗口 |
| 改配置 | 右键托盘图标 → 打开配置文件；保存后自动重新加载 |
| 退出 | 右键托盘图标 → 退出 |

再双击一次 `MyLauncher.exe` 不会开第二个，只会把面板呼出来。

## 配置文件

位置：`%APPDATA%\MyLauncher\config.json`。第一次运行会自动生成一份默认配置（六个分区、几个示例条目），之后按自己的习惯改就行。允许写 `//` 注释和末尾逗号。

格式和设计文档一致，第一版用到的字段：

```jsonc
{
  "version": 1,
  "settings": {
    "columns": 8,          // 每行几个图标
    "iconSize": 48,        // 图标大小（像素）
    "hideOnBlur": true,    // 切到别的窗口时自动收起
    "hotkeys": { "togglePanel": "Alt+Q" }
  },
  "groups": [
    { "id": "home", "name": "首页常用", "pinnedItems": ["vscode", "claude-web"] },
    { "id": "ai",   "name": "AI 专区" }
    // ……
  ],
  "items": [
    { "id": "vscode", "group": "work", "name": "VS Code", "type": "app",
      "target": "%LOCALAPPDATA%\\Programs\\Microsoft VS Code\\Code.exe", "args": "", "runAsAdmin": false },
    { "id": "downloads", "group": "tools", "name": "下载", "type": "folder", "target": "%USERPROFILE%\\Downloads" },
    { "id": "bili", "group": "web", "name": "B站", "type": "url", "target": "https://www.bilibili.com" },
    { "id": "claude-web", "group": "ai", "name": "Claude", "type": "ai-web", "target": "https://claude.ai" }
  ]
}
```

| type | target | 第一版的启动方式 |
| --- | --- | --- |
| `app` | exe 或 .lnk 路径；也可以只写 `notepad.exe` 这种系统能找到的文件名 | 直接启动，可带 `args`，`runAsAdmin: true` 时以管理员运行 |
| `folder` | 文件夹路径 | 资源管理器打开 |
| `file` | 任意文件 | 用默认程序打开 |
| `url` | http/https 网址 | 默认浏览器打开 |
| `ai-web` | AI 网站网址 | 第一版先用默认浏览器打开（第四步换成 WebView2 小窗） |
| `ai-prompt` | 提示词模板 | 第一版点了只会提示“第四步再做” |

几点说明：

- 路径里可以用环境变量，比如 `%USERPROFILE%`、`%LOCALAPPDATA%`。JSON 里反斜杠要写两个：`C:\\Tools\\a.exe`。
- 某个分区的 `pinnedItems` 会排在这个分区最前面，首页常用就是靠它把别的分区的条目钉过来。
- `icon` 可以写图片的绝对路径，或者 `%APPDATA%\MyLauncher\icons\` 下的文件名；不写的话程序和文件夹用系统图标，网址类显示名字首字。
- 配置写错时托盘会弹提示，面板底部显示第几行出错，启动器继续用上一份能用的配置。
- `aiProviders`、`quickAsk`、`api`、`startWithWindows`、条目的 `hotkey` 这些字段第一版会读进来但还没有效果，原样保留。

## 项目结构

```
MyLauncher/
├─ MyLauncher.sln
├─ src/
│  ├─ Launcher.Core/            # 不依赖 WPF：配置模型、读取校验、启动、热键解析
│  │  ├─ Models/LauncherConfig.cs
│  │  └─ Services/
│  │     ├─ ConfigService.cs    # 读 config.json，第一次运行生成默认配置
│  │     ├─ DefaultConfig.cs
│  │     ├─ LaunchService.cs    # 按 type 启动
│  │     └─ HotkeyParser.cs     # "Alt+Q" → 修饰键 + 键
│  └─ Launcher.App/             # WPF 主程序
│     ├─ App.xaml(.cs)          # 单实例、托盘、热键、配置热重载
│     ├─ TrayIcon.cs
│     ├─ Hotkeys/HotkeyManager.cs   # RegisterHotKey 封装
│     ├─ Services/IconProvider.cs   # 系统图标提取和缓存
│     ├─ ViewModels/MainViewModel.cs
│     └─ Views/MainPanel.xaml(.cs)  # 分区面板
├─ tests/Launcher.Core.Tests/   # Core 的单元测试（xUnit）
└─ docs/design.md
```

跑测试：

```powershell
dotnet test MyLauncher.sln
```

## 第一版没做的（按设计文档的后续步骤）

- **第二步 顺手好看**：WPF-UI 的 Mica 外观和深浅色跟随系统、打字即搜（含拼音）、拖拽添加、右键改名换图标、拖动排序并写回配置、首页按使用次数排序、程序内开机自启开关、网站图标。
- **第三步 本机接口**：127.0.0.1 上的 /api 和 /mcp。
- **第四步 AI 专区**：WebView2 小窗、Alt+W 快速提问框、DPAPI 保存 API key。

## 已知限制

- 托盘图标是程序里画的一个蓝色 “L”，第二步换正式图标。
- 面板颜色目前固定为深色。
- 如果 Alt+Q 已被别的程序占用，托盘会提示注册失败，可以改 `settings.hotkeys.togglePanel`，或先点托盘图标呼出。
