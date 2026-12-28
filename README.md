# MyLauncher

Windows 上的个人工作台：按 **Alt+Q** 在屏幕正中弹出一个小窗，打开程序和网站、记任务、排今天的计划、和 AI 一起写东西。AI 可以通过本机接口帮你管任务和计划，但确认、采纳这些决定都留给你。

纯原生 WPF 程序，不含浏览器内核，运行时不依赖第三方库，数据都存在你自己的电脑上。平时只在托盘里待着，界面收起后会把内存还给系统。

> 当前是 **0.5 预览版**，作者自己在用，功能还在调整。遇到问题欢迎提 Issue，附上 `error.log`（见“出错了怎么办”）。

![首页](docs/home.png)

*照着界面画的示意图，不是程序截图。*

## 下载和安装

1. 到 GitHub 的 [Releases](../../releases) 页面下载压缩包（还没发布时，可以按下面“编译和运行”自己编）：
   - `MyLauncher-版本-win-x64.zip`：自带运行环境，解压就能用，约 60 MB
   - `MyLauncher-版本-win-x64-needs-dotnet10.zip`：只有程序，要先装 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)
2. 解压到一个固定的文件夹，比如 `D:\Apps\MyLauncher`，运行里面的 `MyLauncher.exe`
3. 程序没有数字签名，第一次运行 Windows 可能会提示“Windows 已保护你的电脑”，点“更多信息”再点“仍要运行”
4. 托盘里出现图标后，按 Alt+Q 呼出。想开机自启，在设置 → 启动和收起里打开

需要 Windows 10 或 11（64 位）。

**升级**：在托盘图标上右键退出，用新版本的文件覆盖原来的文件夹。你的数据不在程序文件夹里，不受影响。

**卸载**
1. 先在设置 → 启动和收起里关掉“开机自动启动”
2. 在托盘图标上右键退出
3. 删掉程序文件夹
4. 不想留数据的话，再删掉 `%APPDATA%\MyLauncher`（配置、任务、计划、写作台的流程记录、密钥都在这里）。写作台的 Markdown 文稿在你选的文件夹里（默认“文档\写作台”），那是你的文字，要不要删由你决定

## 隐私和安全

- **数据在本机**：配置、任务、计划、写作记录都存在 `%APPDATA%\MyLauncher`，不上传到任何地方
- **用 AI 时会发出去的内容**：起草计划、写作台复述和审稿时，相关的文字会发给你选的 AI（你填的接口，比如 DeepSeek；或者你自己复制粘贴到网页 AI）。不想发的内容不要放进去
- **API 密钥**：用 Windows 自带的 DPAPI 加密，只有你的 Windows 账号能解开，不写进 config.json
- **本机接口**：只监听 `127.0.0.1`，每个请求都要带令牌，网页发来的请求一律拒绝，可以在设置里关掉。令牌明文存在 `%APPDATA%\MyLauncher\api-token.txt`，能读你用户文件夹的程序都能拿到它；怀疑泄露就在设置里换一个
- **命令行 AI**：Claude Code、Codex 默认用只读方式运行。只读靠的是它们自己的权限参数，如果你在 Claude Code 的设置里放行过某些命令，只读运行时它们仍然能执行
- **AI 能做的有限**：只能打开已经在启动器里的条目，脚本要你勾选“允许 AI 运行”，确认计划、采纳意见、改正文这些只有你能在界面上做

## 功能

**桌面式首页**
- 图标和小组件排在同一个网格里：纪念日占 4×2 格，可以换卡片图片，带表盘；待办占 3×2 格；空位自动用图标填满
- 分区栏是浮在左边的一条圆角毛玻璃，平时藏着，鼠标移到窗口左边就出现，也可以在设置里一直显示（一直显示时图标会让开，不被挡住）
- 按住窗口空白处可以拖动窗口，位置会记住；双击空白处回到正中
- 图标可以直接拖动排序
- 左下角齿轮打开设置，可以关掉不想要的小组件

**打开东西**
- Alt+Q（可改）呼出和收起，Esc 或点到别处也会收起
- 按分区放快捷方式：程序、文件夹、文件、网址，自动取真实图标；Ctrl+1 到 Ctrl+9 切换分区
- 像手机桌面一样左右翻分区：触控板两指左右滑；在图标之间的空白处按住鼠标左右拖（上下拖还是挪窗口）；图标一屏放得下时直接滚滚轮，放不下时按住 Shift 滚；Ctrl+Tab / Ctrl+Shift+Tab；也可以点底下的小圆点。到第一个或最后一个分区会轻轻弹一下，不绕回去
- 点“添加”，或把程序、文件夹、网址直接拖进窗口；右键可以编辑、放到首页、移到最前、删除（可撤销）
- 直接打字就是搜索：快捷方式、工作区、开始菜单里的程序和任务一起找；`+` 开头直接记任务，`?` 开头问 AI

**搜索**
- 名字可以打拼音或首字母，也能混着打：`wx`、`weixin` 找微信，`wyyyy`、`wangyiy` 找网易云音乐，`vsc` 找 Visual Studio Code；多音字每种读法都算
- 开始菜单里的程序不用添加就能搜到（卸载程序之类跳过，配置里已有的不重复），右键可以放到首页；每 10 分钟重新扫一遍
- 打开得多的排在前面，名字完全对上的还是第一；首页在摆好的图标后面补上最常用的几个（设置里可以关）
- 什么都没找到时，最后一行可以直接添加
- 只留核心：算式、切换窗口、剪贴板历史、找本机文件和网页搜索已经去掉（代码在仓库历史里，需要可以拿回来）

**桌面便利贴：今日计划**（和 AI 一起排）

![今日计划便利贴](docs/sticky.png)

*照着便利贴的样子画的示意图，不是程序截图。*

- 一张淡黄色的便利贴常驻在桌面上，像 Windows 便笺一样，显示今天几点做什么；可以拖动、拖右下角改大小、双击标题栏折起来，📌 让它总在最前，位置大小自动记住
- 点左边的圈勾掉；双击一条修改，删空就是删掉；右键可以移到明天；最下面一行直接加，`9:00 写论文`、`9:00-10:30 组会`、`下午3点 开会` 都认
- 正在做的那条（按时间算）高亮显示；下面一段备注写今天的重点
- 今天还空着时，可以一键把昨天没做完的搬过来；过了零点自动换成新的一天
- **AI 能操纵**：AI 通过本机接口读计划、整份重排、加一条、改时间、勾掉、删、写备注（工具见下面“给 AI 用的接口”）
  - AI 改过的条目右边标着 **AI**，顶上一条“AI 改了几处”，你点 **保留** 或 **撤回**（退回 AI 上一次改之前的样子，可以连着撤）。你自己改了那条，就算你确认过了
  - 计划里的一条可以连着一条任务，勾掉时任务也一起完成
- 托盘菜单“显示或隐藏今日计划”，或设置 → 常规 → 桌面便利贴；它常驻在托盘进程里，会多占十几 MB
- 每天一个文件：`plans\yyyy-MM-dd.json`

**一键缩成悬浮球**
- 便利贴标题栏、写作台右上角、工作台左边栏都有“缩成悬浮球”按钮：窗口收起来，屏幕边上留一个陶土色的小圆球
- 点球就把最近缩进去的展开；什么都没缩时点球打开工作台。右键能打开工作台、今日计划、写作台
- 球上显示今天的计划做完了几条，鼠标停在上面能看到下一条；AI 改了计划还没看时，球会有一圈白边
- 按住能拖到屏幕上任何地方，位置记住。想一直留着当入口，在设置 → 常规 → 悬浮球里打开，或者托盘菜单“显示或隐藏悬浮球”

**任务**（Ctrl+0）
- 一句话录入：`明天15:00 交周报 #工作 @重要 !高 每周`
  - 日期：今天、明天、后天、周五、下周一、12月25日、12/25、2026-12-25
  - 时间：15:00、下午3点、晚上9点半；写了时间会到点弹通知
  - `#项目`，`@标签`，`!高` `!中` `!低`，每天 / 每个工作日 / 每周 / 每月
  - 日期和时间写在开头，或前后用空格隔开才识别，“总结今天的会议”不会被误认
- 状态、优先级、子步骤、备注、按项目筛选；重复任务完成后自动排下一次
- 删除的任务保留 30 天

**工作区：一次打开一组**
- 工作区是快捷工作入口，排在分区图标的最前面
- 点“添加”，再点“新建工作区”，从已有的条目里按顺序勾几个。比如“写论文”= Zotero + Obsidian + 论文文件夹，“投简历”= 招聘网站 + 简历文件夹
- 图标像手机上的文件夹，排着里面前四个的小图标；点一下全部打开，打不开的会弹通知告诉你是哪个；右键可以编辑
- AI 也能通过接口打开工作区，不过里面的脚本要勾了“允许 AI 运行”才会跑

**问 AI**（Alt+W）
- 在任意窗口选中一段文字按 Alt+W，工作台弹出来，问题已经填好，回车就交给 AI
- Claude、ChatGPT、Perplexity 直接打开就是这个问题；DeepSeek、Kimi 这类网站会先把问题复制好，打开后按 Ctrl+V 发送
- 预设提示词（比如自带的“翻译选中文字”）排在最前面；点它的图标会拿剪贴板里的文字去问
- 不选文字也行：按 Alt+W 或在搜索框打 `?` 开头，直接写问题
- 拿选中文字的办法是替你按一下 Ctrl+C，复制完会把剪贴板里原来的文字放回去

**导入书签**
- 点“添加”，再点“从浏览器书签导入网站…”，从 Edge、Chrome 或 Brave 的书签里勾选，一次导入到某个分区；可以按名字、拼音或网址筛选
- 只读书签文件，不改浏览器；已经添加过的网址会标出来

**和 AI 一起做**：默认打开（设置 → 常规里可以收起），见下面单独一节

**脚本和命令**
- 把 ps1、bat、cmd、py、js 或一行命令做成图标，点一下在后台运行，看输出、停止、再运行
- 收起窗口后跑完会弹通知

**外观**
- 默认是仿 Claude 的暖色纸面风格：米白底、白色卡片配细边、陶土色点缀，标题和数字用衬线体
- 顶部像 Claude 首页一样，一个陶土色星芒加一句衬线体问候（早上好、下午好……），称呼在设置里填；窗口高度小于 560 时省掉这一行
- 纪念日和今天的待办两张卡片排满第一行，下面是图标；没有图标的条目是浅色底配同色系的首字，“添加”是虚线框
- 还没设纪念日时，那张卡片显示这个月的月历：今天是陶土色圆点，有没做完任务的日子下面有个小点
- 倒计时卡片占两格，放在图标前面：点它填几个日期（考试、生日……），显示还剩几天，7 天以内变成陶土色
- 图标不多时，问候、搜索框和下面的内容整块挪到窗口中间，不会上面挤、下面空
- 搜索结果下面有一行按键提示，打 + 记任务、? 问 AI 时提示会跟着变
- 背景也可以换成内置的远山（跟随时间变色，也可以固定一个时段）或任意图片，暗度可调；换成图片后，图标名字自动改成白字加阴影

## 写作台：和 AI 一起写，方向盘在你手里

![写作台](docs/writing.png)

*照写作台的布局画的示意图，不是程序截图。*

工作台左边栏的笔形图标、托盘菜单“打开写作台”都能打开；在别的软件里选中一段文字按 Alt+W，选“送进写作台，请 AI 审稿”，这段就直接进审稿。

照“AI 当同事，不当代笔”的思路，分五步，每一步都由你点头才往下走：

1. **对齐理解**：这一段要解决什么问题、写成什么样算合格（验收标准），由你自己写，这两项不能粘贴，只有自己打出来，才能确认是你想清楚的。AI 用自己的话复述一遍，再从几个角度追问你；你回答完可以让它再复述，直到你点“它理解对了，开始写”。没确认之前，AI 不能起稿。
2. **起稿**：执笔的 AI 照确认过的理解和你的风格卡起草，需要数据和引用的地方标【待补】，不编造。你可以直接改，也可以自己先写几句让它接着写。
3. **审稿**：勾上几个审稿人一起审，每个人从不同角度看：严格的审稿人、第一次读的读者、对照验收标准检查。接口和命令行 AI 同时自动跑，网页 AI 复制提示词过去、把回答粘贴回来。
4. **逐条采纳**：每条意见引用了原句（点一下在正文里选中），你点采纳或不采纳，可以补一句怎么改或不采纳的理由。点“按采纳的 N 条修改”，AI 只改这几条涉及的句子，改完给你看对比：删掉的划线、新加的标色，不满意一键退回。没采纳的意见下一轮不会再提。
5. **沉淀**：采纳的意见可以“存进风格卡”，改写成一条以后都适用的写法；看到写得好的论文段落，粘贴进来让 AI 总结写法，你挑认可的存。风格卡每次起稿、审稿、修改都会带上。30 天没确认过的写法会列出来让你复盘：还要，还是删掉。

**其他**
- **执笔的 AI**：右上角选。设置里填的接口（默认 DeepSeek）自动运行；Claude Code、Codex 在后台只读运行，不会改文件；网页 AI 复制粘贴
- **停一下**：连续写 45 分钟（设置里可以改或关掉）会请你站起来走一走，回来前用一句话写下现在写到哪、为什么这样写，下次打开会显示在正文上方
- **今日计划**：新建时可以放进今天的计划，便利贴上能看到，右键“在写作台打开”；点“写完了”，任务和计划里那一条一起勾上
- **Markdown**：正文同时存成 Markdown，默认在“文档\写作台”，可以换成 Obsidian 库里的文件夹。在 Obsidian 里改了，回到写作台会用改过的版本（原来的存一个版本，可以退回）
- **给 AI 的接口**：Claude Code 这类工具可以读文稿、交复述和追问、当审稿人提意见；确认理解、采纳意见、改正文、改风格卡都只有你能在界面上做

## 和 AI 一起做：你定方向，AI 执行

> 这一块默认打开，用不上可以在设置 → 常规 → 显示“和 AI 一起做”里收起。已经建好的计划不受影响。

![协作计划](docs/plan.png)

打开一个任务，点“和 AI 一起做”，它就变成一份计划：

1. **写边界**：不能碰什么、做到什么程度停、哪些事必须问你。每一步都会发给 AI。
2. **起草**：让轻量 AI 起草，或者复制提示词给任意网页 AI、再把回答粘贴成计划，也可以自己一步步加。拿不准的事 AI 会列成问题，由你先定。
3. **确认**：改顺序、换执行人、删步骤，满意了点“确认计划”。没确认的计划不能执行。
4. **逐步执行**：每一步由你自己、网页 AI 或命令行 AI 来做，结果都要你看过。可以直接修改后采用，也可以写意见退回重做。采用过的结论会自动带给后面的步骤。
5. **验收**：全部做完后由你点“完成任务”。

| 谁来做 | 怎么做 |
| --- | --- |
| 我 | 做完写下结论 |
| 网页 AI（DeepSeek、ChatGPT、Claude、Gemini、Kimi、豆包） | 点一下复制提示词并打开网页，拿到回答后点“粘贴它的回答” |
| 命令行 AI（Claude Code、Codex） | 点一下在后台运行，跑完通知你；也可以“在终端里做”，全程自己把关 |

**AI 做不到的事**
- 确认计划、采用结果、完成任务、改边界，都只能在界面上由你操作，接口会拒绝
- 命令行 AI 默认只读运行；要改文件，得由你在那一步打开开关，AI 起草时不能自己打开
- 一次只跑一个命令行 AI，超过 30 分钟自动停止

只读和改文件靠命令行工具自己的权限参数控制：Claude Code 用 `--permission-mode` 和 `--disallowedTools`，Codex 用 `--sandbox`。其他边界（比如“不加新依赖”）写在提示词里，AI 有可能没遵守，所以改过文件的步骤可以点“看文件改动”检查。如果你在 Claude Code 自己的设置里放行过某些命令，只读运行时它们仍然能执行。

**设置**
- 起草计划用的 AI 在设置里填，兼容 OpenAI 格式就行，默认 DeepSeek 的 `deepseek-flash`；本机模型可以填 `http://localhost:…`，不用密钥
- 密钥用 Windows 的 DPAPI 加密，存在 `secrets\`，不写进 config.json
- 命令行 AI 要先自己安装并登录好
- 想加别的 AI，或者改内置 AI 的命令，在 config.json 里写 `assistants`，id 相同就覆盖内置的：

```jsonc
"assistants": [
  { "id": "yuanbao", "name": "元宝", "url": "https://yuanbao.tencent.com" },
  { "id": "my-cli", "name": "我的 CLI",
    "command": "mycli --read-only",      // 提示词从标准输入传入，回答从标准输出读
    "editCommand": "mycli --write",      // 不写就不能改文件
    "terminal": "mycli" }
]
```

## 出错了怎么办

- 出错时托盘会弹通知，完整经过（出错的那一行代码）记在数据文件夹的 `error.log` 里（`%APPDATA%\MyLauncher\error.log`），点通知或者设置 → 数据 → 出错记录“打开”就能看到。提 Issue 时附上它就能定位
- 如果是窗口排版或绘制时出的错（以前会黑屏），窗口会先关掉，再按一次热键会重新建一个

## 编译和运行

给想自己编译或改代码的人。需要 Windows 10 / 11 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
dotnet run --project src/Launcher.App -c Release
```

发布成平时用的版本：先在托盘图标上右键退出正在运行的 MyLauncher，再双击仓库根目录的 `publish.cmd`。它会提前把代码编成机器码（ReadyToRun），启动和第一次搜索不用临时编译，内存更少、打开更快。第一次发布要联网下载预编译工具。脚本只在仓库里生成 `publish` 文件夹，等于运行：

```powershell
dotnet publish src/Launcher.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o publish
```

运行 `publish\MyLauncher.exe`，开机自启在设置 → 启动和收起里打开。

设置 → 数据 → 内存明细里“临时编译”那一行会写“已预编译”。带 `--show` 启动会直接弹出窗口；已经在运行时再启动一次，等于呼出窗口。

**打包给别人用**：双击 `pack.cmd`，它先跑一遍测试，再在 `dist` 文件夹里生成上面“下载和安装”说的两个压缩包，可以直接传到 GitHub 的 Release 页面。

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
| `GET /api/summary` | 今天的概况：逾期、今天、接下来、本周完成数、正在跑的脚本、今天的计划 | `get_summary` |
| `GET /api/tasks?view=&project=&q=` | 查任务，view：today / waiting（等你决定）/ upcoming / open / done / all / deleted | `list_tasks` |
| `POST /api/tasks` | 新增，传 `{"quick":"明天 交周报 #工作"}` 或分字段 | `add_task` |
| `PATCH /api/tasks/{id}` | 修改，只传要改的字段 | `update_task` |
| `POST /api/tasks/{id}/complete` | 完成 | `complete_task` |
| `DELETE /api/tasks/{id}`、`POST /api/tasks/{id}/restore` | 删除、恢复 | `delete_task`、`restore_task` |
| `POST /api/tasks/{id}/plan` | 提交计划草稿，等用户确认，`{"steps":[{"text","ask","by"}],"questions":[]}` | `propose_plan` |
| `GET /api/tasks/{id}/step` | 领取当前步骤，含边界和前面的结论 | `get_step` |
| `POST /api/tasks/{id}/step` | 交结果，等用户决定，`{"step","result"}` | `submit_step` |
| `GET /api/items?q=&group=` | 列出快捷方式和脚本 | `list_items` |
| `POST /api/items` | 新增网址，`{"url","name","group"}` | `add_url` |
| `POST /api/items/{id}/launch` | 打开快捷方式 | `launch_item` |
| `POST /api/items/{id}/run?wait=20` | 运行脚本并返回输出 | `run_script` |
| `GET /api/runs/{id}` | 查脚本运行结果 | `get_run` |
| `POST /api/notify` | 弹一条桌面通知，`{"title","text"}` | `notify` |
| `GET /api/plan?date=` | 看某天的计划（便利贴），默认今天；`ai: true` 的是 AI 改过、用户还没确认的 | `get_day_plan` |
| `PUT /api/plan` | 整份重排，`{"date","items":[{"id","text","start","end","done","taskId"}],"note"}`，带上原来的 id 就是保留那条 | `set_day_plan` |
| `POST /api/plan-items` | 加一条，`{"date","text":"14:00-15:30 改第三章"}` | `add_day_plan_item` |
| `PATCH /api/plan-items/{id}` | 改一条或勾掉，`{"date","text","start","end","done"}` | `update_day_plan_item` |
| `DELETE /api/plan-items/{id}?date=` | 删一条 | `remove_day_plan_item` |
| `PUT /api/plan-note` | 写备注，`{"date","note"}` | `set_day_plan_note` |
| `GET /api/writing` | 列出写作台里的文稿 | `list_writing` |
| `GET /api/writing/{id}` | 看一篇：问题、验收标准、复述、正文、审稿意见和你的决定、风格卡 | `get_writing` |
| `POST /api/writing/{id}/understanding` | 交复述和追问，`{"understanding","questions":[]}`，等你确认 | `submit_understanding` |
| `POST /api/writing/{id}/comments` | 当审稿人提意见，`{"reviewer","comments":[{"quote","problem","suggestion","severity"}]}`，等你逐条决定 | `add_review_comments` |

任务字段：`title`、`notes`、`status`（todo / doing / done）、`priority`（0 到 3）、`project`、`tags`、`due`、`time`、`repeat`（daily / workdays / weekly / monthly）、`steps`。

```powershell
$t = Get-Content "$env:APPDATA\MyLauncher\api-token.txt"
$body = [Text.Encoding]::UTF8.GetBytes('{"quick":"明天15:00 交周报 #工作"}')
Invoke-RestMethod http://127.0.0.1:51888/api/tasks -Method Post -Headers @{ Authorization = "Bearer $t" } -ContentType 'application/json' -Body $body
```

### 限制

- AI 只能打开已经在启动器里的条目，不能传任意路径或命令
- 脚本默认不给 AI 运行，要右键“编辑”，勾上“允许 AI 运行”
- 有协作计划的任务，AI 只能改日期、优先级这类安排，不能改内容、边界，也不能完成或删除
- AI 只能新增网址，不能新增程序或脚本
- 写作台里 AI 只能交复述、追问和审稿意见，不能确认理解、采纳意见、改正文和风格卡
- AI 改每日计划都会标出来，用户可以保留或撤回；`date` 认 今天 / 明天 / 昨天 / 后天 / YYYY-MM-DD
- 网页发来的请求一律拒绝；怀疑令牌泄露时在设置里换一个，或直接关掉接口

## 内存是怎么省的

- **默认分成两个进程**：托盘进程一直在后台，只管托盘图标、热键、任务提醒、AI 接口和桌面便利贴，不加载界面（原来没开过窗口时实测约 12 MB，托盘进程就是这个状态）。按 Alt+Q 时它拉起界面进程（`MyLauncher.exe --ui`），窗口收起 20 秒后界面进程整个退出，界面框架第一次加载的代码和渲染组件随进程一起还给系统。界面进程里有脚本在跑时，等跑完再退。代价是界面退出以后再呼出要多等零点几秒
  - 收起后保留多久可以在设置 → 启动和收起里选：马上、20 秒、2 分钟、10 分钟（config.json 里是 `settings.uiKeepAliveSeconds`）。保留期间再按 Alt+Q 是马上出来的
  - 托盘进程复制了东西、接口来过请求、界面进程来问过话以后，忙完 30 秒没再动就回收一次内存，常驻几天也不会越用越大
  - 两个进程用本机命名管道传话，只有当前 Windows 账号能连；任务和打开次数两边都会改，读写前都先看文件有没有被另一边改过
  - 想回到一个进程：设置 → 启动和收起，关掉“界面单独一个进程”，在托盘图标上右键退出再打开（config.json 里是 `settings.separateUiProcess`）。界面进程连着几次起不来时，这次运行会自动先改回一个进程
- 不带浏览器内核，也不加载 WinForms；托盘、图标都直接调系统接口
- 一个进程时：窗口呼出时才创建，收起后（同样按上面选的时间）关掉，压缩内存并还给系统
- 用软件渲染，不加载显卡驱动
- 背景图导入时缩到 2560 以内，显示时按窗口大小解码；图标统一缩到 128px，按显示大小解码
- 接口是一个几百行的小服务，不用 ASP.NET；脚本输出只留最后 64 KB
- 拼音搜索用自带的一张小表（压缩后约 50 KB，读进来约 200 KB），第一次搜索时才加载；原来用的拼音库要占 40 MB 以上
- 开始菜单第一次呼出时才扫；窗口关掉时，搜索拆词、窗口列表和毛玻璃底图这些缓存一起丢掉
- 快捷方式直接按文件格式读，不经过系统脚本组件（WScript.Shell），扫开始菜单时不再加载一整套 COM 互操作
- 毛玻璃底图只在背景、暗度或窗口大小变了时才重画；下载图标用的网络连接在窗口关掉、没有下载时放掉
- 提醒不再每 20 秒检查一次：算好下一条任务的时间，到点再醒；没有带时间的任务就不醒。电脑从睡眠醒来或改了系统时间会重算，最长 30 分钟兜底醒一次
- 设置 → 数据 → 内存明细：两个进程时分别列出托盘进程（常驻）和界面进程的内存；一个进程时是收起后（窗口收起、回收完再等 30 秒量的，就是平时待在托盘里的数）和现在的内存、条目数、线程、临时编译次数，点“复制”能拿到整段文字

设置最下面可以看到当前占用。

## 配置文件

`%APPDATA%\MyLauncher\config.json`，可以写 `//` 注释和末尾逗号，保存后自动生效。界面每次改动前会备份成 `config.bak.json`；界面保存时不会保留注释。

```jsonc
{
  "version": 4,
  "settings": {
    "windowWidth": 960, "windowHeight": 600,
    "iconSize": 56,
    "hideOnBlur": true,
    "wallpaper": "",          // 图片路径，空则用内置背景（scene：paper 纸色 / auto 远山随时间 / dawn / day / dusk / night）
    "scene": "paper",         // paper / auto / dawn / day / dusk / night
    "sidebar": "auto",        // 分区栏：auto 靠近左边才显示 / always 一直显示
    "showAnniversary": true, "showTodo": true,
    "nickname": "",           // 问候里的称呼
    "showCountdown": true,    // 倒计时卡片
    "showFrequent": true,     // 首页补上常用的条目
    "indexStartMenu": true,   // 搜索开始菜单里的程序
    "wallpaperDim": 0.25,     // 0 到 0.8
    "hotkeys": { "togglePanel": "Alt+Q", "quickAsk": "Alt+W" },   // quickAsk 留空就不注册
    "aiPlans": true,          // 显示“和 AI 一起做”
    "api": { "enabled": true, "port": 51888 },
    "writing": { "folder": null, "breakMinutes": 45, "writer": "api", "reviewers": ["api"] },  // 写作台：文稿文件夹、多久提醒停一下、执笔和审稿的 AI
    "ball": { "alwaysShow": false },                                  // 悬浮球：没东西缩着时也显示；位置拖完自动存
    "sticky": { "show": true, "topmost": false, "collapsed": false, "inBall": false, "width": 300, "height": 400 }   // 桌面便利贴，位置拖完自动存
  },
  "groups": [ { "id": "home", "name": "首页常用", "pinnedItems": ["vscode"] } ],
  "items": [
    { "id": "vscode", "group": "home", "name": "VS Code", "type": "app", "target": "D:\\Apps\\VS Code\\Code.exe" },
    { "id": "backup", "group": "home", "name": "备份", "type": "script", "target": "D:\\scripts\\backup.ps1",
      "args": "-Full", "workDir": "D:\\scripts", "allowApi": true }
  ]
}
```

`type` 可以是 app、folder、file、url、ai-web、script、ai-prompt、workspace。workspace 用 `members` 列出要打开的条目 id：`{ "id": "thesis", "group": "work", "name": "写论文", "type": "workspace", "members": ["zotero", "obsidian", "thesis-folder"] }`。ai-prompt 是预设提示词，`prompt` 里写 `{text}` 代表选中的文字，`provider` 写交给哪个 AI 网站（比如 deepseek）：

```jsonc
{ "id": "translate", "group": "ai", "name": "翻译选中文字", "type": "ai-prompt", "provider": "deepseek", "prompt": "把下面的内容翻译成中文：\n{text}" }
```

| 数据 | 位置（`%APPDATA%\MyLauncher\` 下） |
| --- | --- |
| 快捷方式、分区、设置 | `config.json` |
| 任务和计划 | `tasks.json` |
| 加密后的 API 密钥 | `secrets\` |
| 纪念日、倒计时 | `widgets.json` |
| 每日计划（便利贴） | `plans\yyyy-MM-dd.json` |
| 写作台的流程（理解、意见、版本） | `writing\docs\` |
| 写作风格卡 | `writing\style.json` |
| 打开次数（排序用） | `usage.json` |
| 背景图、纪念日卡片图 | `wallpapers\` |
| 图标缓存 | `cache\icons\` |

从网页版升级：旧待办会自动搬进 `tasks.json`。`%APPDATA%\MyLauncher\web\` 和 `%LOCALAPPDATA%\MyLauncher\WebView2\` 不再使用，可以删掉。

## 项目结构

```
src/Launcher.Core/        不依赖界面，可单独测试
  Services/LauncherHub      界面和接口共用的入口
  Services/TaskStore        任务存取、重复、提醒
  Services/QuickAddParser   一句话录入
  Services/ScriptRunner     运行脚本和命令行 AI
  Services/PlanService      协作计划：提示词、执行、只有用户能做的决定
  Services/ChatClient       调用起草计划的模型
  Services/ApiServer, ApiTools, MiniHttpServer   HTTP 和 MCP 接口
  Services/SearchMatcher, PinyinTable   拼音、首字母打分；拼音表由 tools/PinyinTable/gen.cs 生成，数据来自 ToolGood.Words.Pinyin（MIT）
  Services/UsageStore       打开次数
  Services/StartMenuScanner  扫开始菜单
  Services/LnkReader        直接按文件格式读 .lnk 快捷方式
  Services/MemoryReport     设置里的内存明细
  Services/DailyPlans       每日计划：人和 AI 的改动、保留和撤回
  Services/WritingDesk      写作台：文稿、审稿意见、风格卡、Markdown
  Services/WritingPrompts   写作台的提示词、读回答、按句对比
src/Launcher.App/         WPF 界面
  App.xaml.cs               托盘、热键、提醒、窗口的创建和释放；托盘进程和界面进程各做什么
  Services/ProcessLink      两个进程之间传话（本机命名管道）
  Views/StickyWindow        桌面便利贴
  Views/FloatBall           悬浮球
  Views/WritingWindow       写作台
  Services/StartMenuIndex   开始菜单
  Views/MainWindow.*        主窗口，按图标、任务、面板拆分
  Views/Theme.xaml          控件样式；颜色和图标在 Palette.cs
tests/                    单元测试：dotnet test MyLauncher.sln
publish.cmd               一键发布（预编译）
```

## 还没做的

- 任务和 Obsidian 双向同步（现在可以让 AI 通过接口搬）

## 许可证

MIT，见 [LICENSE](LICENSE)。内置的拼音表来自 ToolGood.Words.Pinyin（MIT），见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
