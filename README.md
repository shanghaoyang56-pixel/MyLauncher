# MyLauncher

自用的 Windows 个人工作台。按 **Alt+Q** 在屏幕正中弹出一个小窗：打开程序和网站、管理任务、运行脚本，并且给 AI 留了本机接口。

纯原生 WPF 程序，不含浏览器内核，平时只在托盘里待着。

![首页](docs/screenshot.png)
![任务](docs/tasks.png)

## 功能

**打开东西**
- Alt+Q（可改）呼出和收起，Esc 或点到别处也会收起
- 按分区放快捷方式：程序、文件夹、文件、网址，自动取真实图标；Ctrl+1 到 Ctrl+9 切换分区
- 点“添加”，或把程序、文件夹、网址直接拖进窗口；右键可以编辑、放到首页、移到最前、删除（可撤销）
- 直接打字就是搜索：快捷方式、任务、网页一起找；`+` 开头直接记任务

**任务**（Ctrl+0）
- 一句话录入：`明天15:00 交周报 #工作 @重要 !高 每周`
  - 日期：今天、明天、后天、周五、下周一、12月25日、12/25、2026-12-25
  - 时间：15:00、下午3点、晚上9点半；写了时间会到点弹通知
  - `#项目`，`@标签`，`!高` `!中` `!低`，每天 / 每个工作日 / 每周 / 每月
  - 日期和时间写在开头，或前后用空格隔开才识别，“总结今天的会议”不会被误认
- 状态、优先级、子步骤、备注、按项目筛选；重复任务完成后自动排下一次
- 删除的任务保留 30 天

**脚本和命令**
- 把 ps1、bat、cmd、py、js 或一行命令做成图标，点一下在后台运行，看输出、停止、再运行
- 收起窗口后跑完会弹通知

**背景**
- 设置里选任意图片，或用内置的远山（跟随时间变色，也可以固定一个时段），暗度可调

## 编译和运行

需要 Windows 10 / 11 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet run --project src/Launcher.App -c Release
```

发布成平时用的版本（提前编译好，第一次呼出更快）：

```powershell
dotnet publish src/Launcher.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
```

运行 `publish\MyLauncher.exe`，开机自启在设置里打开。带 `--show` 启动会直接弹出窗口；已经在运行时再启动一次，等于呼出窗口。

## 给 AI 用的接口

只监听 `127.0.0.1:51888`，每个请求都要带令牌。令牌在设置里复制，也在 `%APPDATA%\MyLauncher\api-token.txt`。

### 接入 Claude Code 等支持 MCP 的工具

在设置里点“复制 Claude Code 接入命令”，粘贴到终端运行一次。命令长这样：

```powershell
claude mcp add --scope user --transport http mylauncher http://127.0.0.1:51888/mcp --header "Authorization: Bearer 你的令牌"
```

其他 MCP 客户端填同样的地址和请求头，类型选 Streamable HTTP。

### HTTP 接口

| 方法和地址 | 作用 | 对应的 MCP 工具 |
| --- | --- | --- |
| `GET /api` | 列出全部接口 | |
| `GET /api/summary` | 今天的概况：逾期、今天、接下来、本周完成数、正在跑的脚本 | `get_summary` |
| `GET /api/tasks?view=&project=&q=` | 查任务，view：today / upcoming / open / done / all / deleted | `list_tasks` |
| `POST /api/tasks` | 新增，传 `{"quick":"明天 交周报 #工作"}` 或分字段 | `add_task` |
| `PATCH /api/tasks/{id}` | 修改，只传要改的字段 | `update_task` |
| `POST /api/tasks/{id}/complete` | 完成 | `complete_task` |
| `DELETE /api/tasks/{id}`、`POST /api/tasks/{id}/restore` | 删除、恢复 | `delete_task`、`restore_task` |
| `GET /api/items?q=&group=` | 列出快捷方式和脚本 | `list_items` |
| `POST /api/items` | 新增网址，`{"url","name","group"}` | `add_url` |
| `POST /api/items/{id}/launch` | 打开快捷方式 | `launch_item` |
| `POST /api/items/{id}/run?wait=20` | 运行脚本并返回输出 | `run_script` |
| `GET /api/runs/{id}` | 查脚本运行结果 | `get_run` |
| `POST /api/notify` | 弹一条桌面通知，`{"title","text"}` | `notify` |

任务字段：`title`、`notes`、`status`（todo / doing / done）、`priority`（0 到 3）、`project`、`tags`、`due`、`time`、`repeat`（daily / workdays / weekly / monthly）、`steps`。

```powershell
$t = Get-Content "$env:APPDATA\MyLauncher\api-token.txt"
$body = [Text.Encoding]::UTF8.GetBytes('{"quick":"明天15:00 交周报 #工作"}')
Invoke-RestMethod http://127.0.0.1:51888/api/tasks -Method Post -Headers @{ Authorization = "Bearer $t" } -ContentType 'application/json' -Body $body
```

### 限制

- AI 只能打开已经在启动器里的条目，不能传任意路径或命令
- 脚本默认不给 AI 运行，要右键“编辑”，勾上“允许 AI 运行”
- AI 只能新增网址，不能新增程序或脚本
- 网页发来的请求一律拒绝；怀疑令牌泄露时在设置里换一个，或直接关掉接口

## 内存是怎么省的

- 不带浏览器内核，也不加载 WinForms；托盘、图标都直接调系统接口
- 窗口呼出时才创建，收起 20 秒后关掉，压缩内存并还给系统
- 用软件渲染，不加载显卡驱动
- 背景图导入时缩到 2560 以内，显示时按窗口大小解码；图标统一缩到 128px，按显示大小解码
- 接口是一个几百行的小服务，不用 ASP.NET；脚本输出只留最后 64 KB

设置最下面可以看到当前占用。

## 配置文件

`%APPDATA%\MyLauncher\config.json`，可以写 `//` 注释和末尾逗号，保存后自动生效。界面每次改动前会备份成 `config.bak.json`；界面保存时不会保留注释。

```jsonc
{
  "version": 3,
  "settings": {
    "windowWidth": 960, "windowHeight": 600,
    "iconSize": 56,
    "hideOnBlur": true,
    "wallpaper": "",          // 图片路径，空则用内置远山
    "scene": "auto",          // auto / dawn / day / dusk / night
    "wallpaperDim": 0.25,     // 0 到 0.8
    "searchEngine": "bing",   // bing / baidu / google
    "hotkeys": { "togglePanel": "Alt+Q" },
    "api": { "enabled": true, "port": 51888 }
  },
  "groups": [ { "id": "home", "name": "首页常用", "pinnedItems": ["vscode"] } ],
  "items": [
    { "id": "vscode", "group": "home", "name": "VS Code", "type": "app", "target": "D:\\Apps\\VS Code\\Code.exe" },
    { "id": "backup", "group": "home", "name": "备份", "type": "script", "target": "D:\\scripts\\backup.ps1",
      "args": "-Full", "workDir": "D:\\scripts", "allowApi": true }
  ]
}
```

`type` 可以是 app、folder、file、url、ai-web、script。`ai-prompt` 还不支持运行。

| 数据 | 位置（`%APPDATA%\MyLauncher\` 下） |
| --- | --- |
| 快捷方式、分区、设置 | `config.json` |
| 任务 | `tasks.json` |
| 纪念日 | `widgets.json` |
| 背景图 | `wallpapers\` |
| 图标缓存 | `cache\icons\` |

从网页版升级：旧待办会自动搬进 `tasks.json`。`%APPDATA%\MyLauncher\web\` 和 `%LOCALAPPDATA%\MyLauncher\WebView2\` 不再使用，可以删掉。

## 项目结构

```
src/Launcher.Core/        不依赖界面，可单独测试
  Services/LauncherHub      界面和接口共用的入口
  Services/TaskStore        任务存取、重复、提醒
  Services/QuickAddParser   一句话录入
  Services/ScriptRunner     运行脚本
  Services/ApiServer, ApiTools, MiniHttpServer   HTTP 和 MCP 接口
src/Launcher.App/         WPF 界面
  App.xaml.cs               托盘、热键、提醒、窗口的创建和释放
  Views/MainWindow.*        主窗口，按图标、任务、面板拆分
  Views/Theme.xaml          控件样式；颜色和图标在 Palette.cs
tests/                    单元测试：dotnet test MyLauncher.sln
```

## 还没做的

- 搜索支持拼音和首字母
- 拖动调整图标顺序
- 任务和 Obsidian 双向同步（现在可以让 AI 通过接口搬）
