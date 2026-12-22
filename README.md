# MyLauncher

自用的 Windows 个人工作台。按 **Alt+Q** 在屏幕正中弹出一个类似 WeTab 新标签页的小窗（默认 960×600）：远山壁纸，左边一列时钟 / 纪念日 / 待办，右边是搜索框和带真实图标的快捷方式网格，点一下打开网站或本机程序。

![工作台截图（示例数据）](docs/screenshot.png)

截图用的是 `index.html` 自带的示例数据和示意图标；实际运行时显示的是各网站和程序自己的图标。

界面是网页（HTML/CSS/JS，在 `src/Launcher.App/wwwroot/`），由 WPF + WebView2 做外壳；全局热键、托盘、启动程序、读写配置都在 C# 这边。

## 功能

- **呼出和收起**：Alt+Q（可改）在鼠标所在屏幕的正中呼出小窗，再按一次、Esc、或切到别的窗口就收起；常驻托盘，只开一个实例
- **窗口大小**：设置里有小 / 中 / 大三档（860×540、960×600、1120×700），也可以填任意宽高，记在 config.json 里；Windows 11 上窗口是圆角
- **壁纸**：设置里点“更换壁纸”选一张图；没选时是内置的远山，配色随时间在清晨 / 白天 / 黄昏 / 夜晚之间切换；可以调暗度，让图标文字更清楚
- **搜索框**：打字先匹配自己的快捷方式（名称、id、网址），方向键选择、回车打开；没有匹配时回车用必应 / 百度 / Google 搜索；输入 `github.com` 这类网址会直接打开
- **小组件**（左边一列，切换分区时一直在）：
  - 时钟：数字时间、日期星期
  - 纪念日：点卡片改标题和日期，显示已经过了多少天（未来的日子显示还有多少天）
  - 待办：回车添加，点方框完成，悬停点 × 删除
- **快捷方式**：
  - 网站自动下载图标（优先高清的 apple-touch-icon，最后用 /favicon.ico）
  - 本机程序取 exe 里 256px 的图标，快捷方式 .lnk 取它指定的图标
  - 拿不到图标时显示浅底深字的首字
  - 点最后的“+”添加，也可以把 exe、快捷方式、文件夹直接拖进窗口，或从浏览器拖网址进来
  - 右键：打开、以管理员身份运行、打开所在位置、删除（点两次确认）
- **分区**：最左边一列图标切换分区（悬停显示名字），Ctrl+1 到 Ctrl+9 也可以
- **配置**：一切都在 `%APPDATA%\MyLauncher\config.json`，界面上的添加 / 删除 / 设置会写回这个文件，手动改完保存也会自动生效

## 环境要求

- Windows 10 或 Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（只运行发布好的程序时装 .NET 10 Desktop Runtime 就够）
- Microsoft Edge WebView2 运行时：Windows 11 自带；Windows 10 如果启动后提示没有 WebView2，到微软官网下载 “Evergreen Bootstrapper” 安装

## 编译和运行

在仓库根目录（有 `MyLauncher.sln` 的地方）打开 PowerShell：

```powershell
dotnet build MyLauncher.sln -c Release
dotnet run --project src/Launcher.App -c Release
```

或者用 Visual Studio 2022（17.14 及以上，带“.NET 桌面开发”）打开 `MyLauncher.sln`，把 `Launcher.App` 设为启动项目后按 F5。Debug 版本在工作台里按 F12 可以打开网页开发者工具调样式。

第一次启动会在托盘弹提示，并在后台加载界面，大约一两秒后按 Alt+Q 就能呼出。

### 发布成文件夹平时用

```powershell
dotnet publish src/Launcher.App -c Release -r win-x64 --self-contained false -o publish
```

`publish\MyLauncher.exe` 就是程序。想开机自启，把它的快捷方式放进 `shell:startup`（Win+R 输入后回车）。

## 配置文件

位置：`%APPDATA%\MyLauncher\config.json`，第一次运行自动生成。允许写 `//` 注释和末尾逗号。界面上添加 / 删除条目前会把原文件备份成同目录的 `config.bak.json`。

```jsonc
{
  "version": 3,
  "settings": {
    "windowWidth": 960,      // 小窗宽高（按 100% 缩放计，150% 缩放时实际是 1.5 倍）
    "windowHeight": 600,
    "iconSize": 56,          // 图标大小，每行放几个按窗口宽度自动排
    "hideOnBlur": true,      // 切到别的窗口时自动收起
    "wallpaper": "wallpapers/xxx.jpg",  // 也可以写本机绝对路径或 https 网址；空字符串用内置的远山
    "wallpaperDim": 0.25,    // 壁纸上盖的暗色，0 到 0.8
    "searchEngine": "bing",  // bing / baidu / google
    "hotkeys": { "togglePanel": "Alt+Q" }
  },
  "groups": [
    { "id": "home", "name": "首页常用", "pinnedItems": ["chatgpt-web", "vscode"] },
    { "id": "ai",   "name": "AI 专区" }
  ],
  "items": [
    { "id": "chatgpt-web", "group": "ai", "name": "ChatGPT", "type": "ai-web", "target": "https://chatgpt.com" },
    { "id": "vscode", "group": "work", "name": "VS Code", "type": "app",
      "target": "D:\\Apps\\VS Code\\Code.exe", "args": "", "runAsAdmin": false },
    { "id": "downloads", "group": "tools", "name": "下载", "type": "folder", "target": "%USERPROFILE%\\Downloads" },
    { "id": "nas", "group": "web", "name": "NAS", "type": "url", "target": "http://192.168.1.2:5000", "icon": "nas.png" }
  ]
}
```

| type | target | 打开方式 |
| --- | --- | --- |
| `app` | exe 或 .lnk 路径；也可以只写 `notepad.exe` 这种系统找得到的文件名 | 直接启动，可带 `args`，`runAsAdmin: true` 时以管理员运行 |
| `folder` | 文件夹路径 | 资源管理器打开 |
| `file` | 任意文件 | 用默认程序打开 |
| `url` | http/https 网址 | 默认浏览器打开 |
| `ai-web` | AI 网站网址 | 现在也是默认浏览器打开（以后换成独立小窗） |
| `ai-prompt` | 提示词模板 | 还没做，点了会提示 |

说明：

- 路径里可以用 `%USERPROFILE%`、`%LOCALAPPDATA%` 这类环境变量；JSON 里反斜杠要写两个。
- 分区的 `pinnedItems` 排在这个分区最前面，首页常用就是靠它把各分区的常用条目钉过来。
- `icon` 可以自定义图标：写 `%APPDATA%\MyLauncher\icons\` 下的文件名、本机绝对路径，或 https 图片网址。
- 自动获取的图标缓存在 `%APPDATA%\MyLauncher\web\icons\`。某个网站的图标没拿到，3 天后会自动再试；想立刻重试就删掉这个目录。
- 旧版本的配置第一次打开时会自动升级：图标调到 56px（自己改过的大小不动），补上窗口宽高，其他内容不变。`columns` 不再使用。

## 本地数据都在哪

| 内容 | 位置 |
| --- | --- |
| 快捷方式、分区、设置 | `%APPDATA%\MyLauncher\config.json` |
| 纪念日、待办 | `%APPDATA%\MyLauncher\widgets.json` |
| 自己选的壁纸 | `%APPDATA%\MyLauncher\wallpapers\` |
| 图标缓存 | `%APPDATA%\MyLauncher\web\icons\` |
| WebView2 自己的数据 | `%LOCALAPPDATA%\MyLauncher\WebView2\` |

网站图标是程序直接向对应网站请求的，不经过任何第三方服务。

## 项目结构

```
MyLauncher/
├─ MyLauncher.sln
├─ src/
│  ├─ Launcher.Core/                 # 不依赖 WPF，可单独测试
│  │  ├─ Models/LauncherConfig.cs
│  │  └─ Services/
│  │     ├─ ConfigService.cs         # 读写 config.json、版本升级
│  │     ├─ LaunchService.cs         # 按 type 启动
│  │     ├─ ItemFactory.cs           # 添加条目时猜类型、取名、生成 id
│  │     ├─ FaviconResolver.cs       # 从网页 HTML 里找图标地址
│  │     ├─ SearchUrlBuilder.cs      # 搜索框回车拼搜索网址
│  │     ├─ WidgetStore.cs           # widgets.json
│  │     └─ HotkeyParser.cs
│  └─ Launcher.App/                  # WPF 外壳
│     ├─ App.xaml(.cs)               # 单实例、托盘、热键、配置热重载
│     ├─ Views/Workbench.xaml(.cs)   # 全屏窗口 + WebView2
│     ├─ Views/WorkbenchBridge.cs    # 网页和程序之间的消息
│     ├─ Services/IconService.cs     # 程序图标提取、网站图标下载、缓存
│     ├─ Hotkeys/HotkeyManager.cs
│     └─ wwwroot/                    # 工作台界面：index.html、app.css、app.js
└─ tests/Launcher.Core.Tests/        # 单元测试（xUnit）
```

改界面只需要动 `wwwroot` 里的三个文件。直接用浏览器打开 `index.html` 会显示几条假数据，方便调样式；网址后面加 `?phase=dawn`、`day`、`dusk` 或 `night` 可以预览对应时段的壁纸。

跑测试：

```powershell
dotnet test MyLauncher.sln
```

## 还没做的

- 打字搜索支持拼音和首字母
- 拖动调整图标顺序、右键改名和换图标
- 首页按使用次数自动排序
- 程序内的开机自启开关
- 本机 HTTP / MCP 接口（让 Claude Code 能启动条目）
- AI 网站独立小窗、Alt+W 快速提问框
