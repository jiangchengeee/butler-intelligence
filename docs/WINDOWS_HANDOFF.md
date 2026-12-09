# Butler Intelligence · Windows 开发交接文档

> 更新：2026-12-09。Windows 桌面层已落地并通过自检，本文档记录实现位置、验收状态和后续可做的事。

## 1. 项目是什么

一个 Windows 桌面「智能管家」：学习用户日常行为，自动挖掘状态和操作序列，在合适时机给建议或代为执行，并管理资源（显存/内存/VPN/能耗）。完整设计见仓库根目录 `策划书.md`，使用说明见 `docs/使用说明.md`。

## 2. 当前进度

解决方案 `Butler.sln`：

| 项目 | 作用 |
|------|------|
| `src/Butler.Core` | 领域模型、状态机、挖掘、预测、LLM 路由（平台无关） |
| `src/Butler.Server` | 本地 API 端点定义，供 CLI 后端与桌面端共用 |
| `src/Butler.Api` | ASP.NET Core 本地后端（单独调试 / 部署） |
| `src/Butler.Cli` | 控制台演示 |
| `src/Butler.Windows` | **WPF 桌面端**：悬浮窗、托盘、采集、系统动作、资源、VPN、学习 |
| `tests/Butler.Core.Tests` | 核心 40 个测试 |
| `tests/Butler.Windows.Tests` | Windows 81 个测试（纯逻辑，不依赖真实桌面） |

构建/测试：`dotnet build Butler.sln`、`dotnet test Butler.sln`，当前 179 个测试全过。

## 3. 核心抽象与 Windows 实现

| 抽象 | Windows 实现 | 位置 |
|------|--------------|------|
| `ISystemAdapter` | `WindowsSystemAdapter` | `Services/WindowsSystemAdapter.cs` |
| `IIdleDetector` | `WindowsIdleDetector`（GetLastInputInfo） | `Services/WindowsIdleDetector.cs` |
| `IVpnController` | `ClashVpnController`、`SystemProxyVpnController` | `Services/Vpn/` |
| `IVpnDetector` | `ConfiguredVpnDetector`、`ClashVpnDetector`、`V2rayNVpnDetector` | `Services/Vpn/VpnDetectors.cs` |
| `IEventStore` | 复用 `SqliteEventStore` | `Butler.Core` |
| `ILLMProvider` | 复用 Ollama/DeepSeek/Fallback/GamingAware | `Butler.Core` |

## 4. Windows 模块（已完成）

### 4.1 前台窗口采集 ✅

- `Win32ForegroundWindowSource`：`GetForegroundWindow` + `GetWindowText` + `GetWindowThreadProcessId`。
- `WindowSegmentTracker`：程序变化或 5 分钟 flush 时输出一段 `WindowSegment`。
- `ButlerRuntime.AppendForeground` 写入：
  `BehaviorEvent(End, CurrentStateId, "foreground", title, processName, DurationMs)`。
- Butler 自身（当前 PID 或进程名 Butler）会被跳过：不写前台事件、不参与挖掘，界面显示“管家自身（不参与学习）”。
- VPN/代理客户端（clash-verge/verge-mihomo/flclash/mihomo/v2rayN 等）同样跳过前台记录和挖掘，界面显示“VPN 工具（不参与学习）”。
- 主动建议有 `LearningWarmupHours`（默认 24 小时）安静期；`BehaviorMiner(minDays:2)` 要求候选模式至少跨两天。
- 轮询间隔 `ForegroundPollSeconds`（默认 5 秒）。

### 4.2 系统执行适配层 ✅

`SystemActionPlanner` 先解析成计划（纯函数、可测），`WindowsSystemAdapter` 再执行：

| Type | 行为 |
|------|------|
| `open_url` | 只允许 http/https，默认浏览器打开 |
| `launch_app` | 展开环境变量，ShellExecute 启动 |
| `close_app` | 先 CloseMainWindow，1.5 秒不退再 Kill；保护系统进程 |
| `run_script` | PowerShell `-EncodedCommand` 或 `-File`，60 秒超时，高风险 |
| `set_system` | `power_plan` / `notifications` / `volume` / `theme` / `autostart=off:<name>` |
| `clean_cache` | `%TEMP%`、`%LOCALAPPDATA%\Temp`、浏览器 Cache、`%WINDIR%\Temp` 中 1 天前文件 |
| `shutdown` | `shutdown` / `restart` / `sleep` / `lock` / `abort`，支持 `delay=`，高风险；默认 60 秒缓冲，`delay=0` 才立即执行 |

风险映射：打开网页/程序 Low；关程序/改设置/清缓存 Medium；脚本/电源/未知 High。

### 4.3 空闲检测与降能耗 ✅

- `WindowsIdleDetector`：`GetLastInputInfo` + `Environment.TickCount`，处理 49.7 天回绕。
- `IdleWatcher`：只做边沿检测，`IdleEntered` / `Resumed` 事件。
- `ButlerRuntime`：空闲进入时记录 `idle` 事件、保存当前电源计划，按 `IdleBehavior` 切省电 / 关显示器 / 睡眠；回来恢复电源计划并发「欢迎回来」建议卡片。
- 默认 15 分钟，配置 `IdleMinutes`。

### 4.4 托盘 + 开机自启 ✅

- `TrayController`：显示悬浮窗、切状态、AI 权限、VPN（测速/开/关）、开机自启、退出。
- `AutostartManager`：HKCU `Software\Microsoft\Windows\CurrentVersion\Run`，值名 `ButlerIntelligence`，命令带 `--background`。
- 应用图标 `Assets/Butler.ico`：嵌入 exe、窗口、任务栏、托盘；`ShowInTaskbar=True`，最小化到任务栏，点任务栏恢复。
- UI 空闲自动最小化：`MainWindow` 每分钟检查，`UiAutoMinimizeMinutes` 默认 3（分钟），鼠标点击/按键/滚轮/激活窗口会重置；设置里有「3 分钟没使用自动最小化」开关。
- `scripts/create-shortcut.ps1`：生成桌面 `Butler.lnk`，图标取 exe 内嵌图标。

### 4.5 WPF 悬浮窗 ✅

- 无边框半透明卡片、可拖动、可置顶（`Topmost` 绑定）、关闭收托盘。
- 当前状态 + 状态按钮组（日常/游戏/学习/工作/休息）。
- `StateCatalog`：默认 `CurrentStateId=daily`，「日常」不执行任何系统调整；游戏状态只有检测到游戏或用户选择才进入。
- 电脑面板：显存 / 内存 / CPU 进度条、VPN 状态、测速切节点。
- 建议卡片：置信度、风险、执行/忽略；高风险二次确认弹窗。
- 聊天消息模板用只读 TextBox，可拖选/右键/Ctrl+C 复制；问「你是谁/能干什么」返回固定能力介绍，说「没听懂」返回简化解释。
- AI 聊天：规则命令 + 意图识别 + LLM 对话（JSON 回复），失败有规则兜底。
- 设置面板：置顶 / 开机自启 / 允许自动关后台 / 权限模式 / 打开日志。

### 4.6 资源监控与清理 ✅

- `WindowsResourceMonitor`：`nvidia-smi`（name, used, total）、`GlobalMemoryStatusEx`、`GetSystemTimes`；无 NVIDIA 时显存显示不可用。
- `ResourceReclaimer`：按进程名聚合内存，排除前台/启动项/白名单，置信度：
  - 行为记录从未出现且运行 ≥1h → 0.95
  - 14 天未出现且运行 ≥1h → 0.92
  - 2 天未出现 → 0.6（询问）
  - 否则 0（不动）
- 0.9 以上 + 设置允许 + 非只读 → 自动关；否则弹建议。
- 额外 `AutoCloseGuards` 保护 Steam/微信/Discord/网盘/录制软件等，即使 0.95 也不自动杀。
- `ProcessSafety` 保护 Butler 的所有祖先进程（cmd/PowerShell/DSH/Explorer…）以及 node/dotnet/python/java/终端/IDE/Docker/数据库等开发运行时；`Whitelist` 同时阻止这些进程出现在“关闭建议”里，避免误杀宿主进程。

### 4.7 VPN ✅

- `ClashVpnController`：`GET /proxies` 列节点、`PUT /proxies/{group}` 切节点、`PATCH /configs` 开关、`GET /proxies/{node}/delay` 测速；支持 `Authorization: Bearer`。
- `FlClashVpnDetector`：识别 `FlClash` / `FlClashCore` / `FlClashHelperService` 三个真实进程；从 `%APPDATA%\com.follow\clash\shared_preferences.json` + `config.yaml` 读取 TUN、系统代理、mixed-port、external-controller。没开外部控制时返回 `FlClashVpnController`，显示“运行中 · TUN/系统代理 · 切节点请在 FlClash 里操作”，不再误报未识别。
- `ConfiguredVpnDetector`：优先探测 `VpnControllerUrl`；`ClashVpnDetector`：按进程名 + 常见端口 9090/9097/9091/6170/9099；`V2rayNVpnDetector`：系统代理开关。
- `WebStatusMonitor`：只在 VPN 已开启**且最近 2 分钟停留在外网站点**时探测 gstatic；每 20 秒一次，失败一次就切最低延迟节点（2 分钟冷却）。看抖音等国内页面不会探测/换节点。
- 探测是异步的：失败返回时会**重新读取实时前台窗口**，如果已经切到抖音/国内页面，直接忽略这次失败，不换节点、不弹“网页加载失败”。
- 通用“需要翻墙”识别：错误页标题（无法访问/ERR_/site can't be reached 等）或标题卡在裸域名 20 秒（`BareDomainOfTitle`）→ 自动开 VPN 并提示刷新，3 分钟冷却，不依赖网址名单。
- `VpnAutoPolicy`：切到新的外网站点（GitHub/YouTube 等）时主动 `SelectFastestAsync` 全节点测速（同一站点 2 分钟内不重复），解决“gstatic 正常但 GitHub 慢”不换节点的问题。
- 订阅信息条目（剩余流量/套餐到期/流量/到期等）会被 `IsSelectableNode` 过滤，不会切换过去。
- `VpnService.EnsureHealthyAsync`：外网站点停留时每 60 秒检查当前节点延迟，>1500ms 自动换最低延迟；策略组（自动选择/节点选择）跳过直接测延迟。
- 聊天输入「网络不好」「换节点」会立刻触发最低延迟节点选择。
- `VpnAutoPolicy`：前台浏览器标题命中 Google/YouTube/GitHub 等才尝试开；离开外网 5 分钟（`VpnIdleDisableMinutes`）自动关。接管边界由 `VpnAdoptExisting` 决定：true（默认）连手动开的 VPN 也接管并在不在外网时关掉；false 只关 Butler 自己开的。
- **Clash Verge**：`ClashVergeVpnDetector` 读取 `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml` 的 external-controller/secret/mixed-port，通过系统代理注册表开关 VPN（不碰 TUN），`CanAutoToggle=true`，已实测 Google/YouTube 自动开启。
- `ClashVergeSetupService`：FlClash 用户自动迁移。安装包**不进仓库**，运行时从 GitHub Releases 下载（`InstallerUrls`，镜像兜底，SHA256 校验，下载带进度），缓存到 `%LOCALAPPDATA%\Butler\installers`；`/S` 静默安装 + UAC；把 FlClash `profiles\*.yaml` 复制为 Clash Verge local 配置并写 `profiles.yaml`；写 `verge.yaml`（external-controller、auto launch、静默启动）；启动后探测 9097；成功后关闭 FlClash。`ClashVergeAutoSetup=true` 时每 12 小时检查一次，安装进行中不重入。`scripts/bootstrap-clashverge.ps1` 可手动预下载。
- **FlClash 限制**：FlClash 会把它自己的 VPN 开关状态同步回配置，external-controller 的 `PATCH /configs tun` 会被改回 false；FlClash 下 Butler 只能检测并提示“请打开 FlClash 的 VPN 开关”，不能真正自动开。
- 启动时立即刷新一次 VPN 状态，避免界面先显示“未识别”再等 60 秒。
- 已知限制：FlClash 未开启 external-controller 时无法自动切节点；v2rayN 只能开关系统代理。

### 4.8 本地模型 ✅

沿用核心路由：本地 Ollama → DeepSeek → 规则。游戏状态通过 `GamingAwareLLMProvider.IsGaming` 触发 `UnloadAsync`，并把推理切到 API 链。配置项与核心文档一致。

### 4.9 主动建议 ✅

`ProactiveSuggestionService` 输出：
- HKCU 启动项中「行为记录里从没主动用过」的项 → 建议 `autostart=off:<name>`；
- 无窗口、占内存 ≥500MB、运行 ≥30 分钟且从未在前台出现过的后台程序 → 建议关闭；
- 学习状态但通知仍开启 → 建议关通知。
- 6 小时冷却 + 标题去重；冷启动事件 <10 条时不判断「从没用过」。
- 「不再提醒」持久化到 `settings.json` 的 `DismissedSuggestionKeys`，重启后不再问。
- 正在运行的启动项视为「在用」；KuGou/QQ 音乐/网易云/Spotify 等媒体启动项不参与建议。

### 4.10 学习状态特殊交互 ✅

- `ForegroundAppClassifier`：刷题站/编辑器/视频站/浏览器/游戏。
- `LearningAssistant`：同一刷题/编辑器窗口 + 空闲 ≥3 分钟 + 停留 ≥8 分钟 → 卡住提示（20 分钟冷却）。
- 视频学习 ≥10 分钟且切走 → 出题；LLM 不可用降级为「概括 + 自测」开放题。
- 提示/出题走 LLM 链，失败用规则文案。

### 4.11 本地 API 内嵌 ✅

`Butler.Server.ButlerApiHost` 在桌面进程内启动 Kestrel，只监听 `127.0.0.1`，端口被占自动顺延 10 个。桌面端与 API 共享同一个 `ButlerServices`（同一 SQLite、同一 LLM 路由），避免两套数据。

## 5. 已有 API 端点

| 方法 | 路径 | 说明 |
|------|------|------|
| GET | `/health` | 健康检查 + gaming + 事件数 |
| POST | `/events` | 写一条行为事件 |
| GET | `/events` | 读全部事件 |
| GET | `/mine` | 挖掘候选状态 |
| GET | `/sessions?minutes=30` | 会话切分 |
| POST | `/predict` | 预测下一步 |
| POST | `/intent` | 意图识别 |
| POST | `/name` | 候选状态命名 |
| POST | `/gaming` | 切游戏模式 |

## 6. 配置项

`%APPDATA%\Butler\settings.json`（`AppSettings`）：

- `ApiEnabled` / `ApiPort`
- `AlwaysOnTop` / `AutoStart` / `StartMinimized`
- `Permission`：ReadOnly / SemiAuto / FullAuto
- `AllowAutoCloseBackgroundApps`
- `OllamaEnabled` / `OllamaBaseUrl` / `OllamaModel` / `OllamaKeepAlive`
- `DeepSeekApiKey`（建议用环境变量 `DEEPSEEK_API_KEY`）
- `VpnAutoDetect` / `VpnControllerUrl` / `VpnSecret` / `VpnGroup` / `VpnAutoAdjust`
- `IdleMinutes` / `IdleBehavior`
- `ForegroundPollSeconds` / `MetricsPollSeconds` / `SuggestionIntervalMinutes`
- `CurrentStateId` / `CustomStates`
- `GamingProcesses`（默认内置常见游戏）

## 7. 关键数据模型

- `BehaviorEvent(Timestamp, StateId, ActionType, Payload, ForegroundApp, DurationMs)`
- `ButlerAction(Type, Payload)`
- `CandidateState(...)`
- `ButlerSuggestion(Kind, Title, Description, Action, Confidence, Risk, Payload)`
- `StateDefinition(Id, Name, Description, Sequence)`

## 8. 决策规则

- 低风险 ≥0.8、中风险 ≥0.9 才允许自动；高风险永不自动。
- 默认只读；半自动/全自动需用户显式切换。
- 后台自动关闭需要同时满足：设置允许 + 非只读 + 置信度 ≥0.9 + 不在保护名单 + 不在启动项。
- 冷启动只建议不执行。
- 关机/重启/跑脚本/关 VPN 永远二次确认。

## 9. 发布

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

默认参数：`win-x64`、self-contained、single-file、压缩、包含原生 SQLite 库。产物 `publish\Butler.exe`，双击即用。

## 10. 验收清单

- [x] 开机自启 + 托盘常驻。
- [x] 前台采集器写入 `ForegroundApp` + `DurationMs`。
- [x] 游戏识别触发游戏模式（`/gaming` + 本地模型卸载 + 高性能电源）。
- [x] 悬浮窗显示状态 / 显存 / VPN，能聊天、给建议、高风险确认。
- [x] 资源清理按 90% 规则自动关 / 询问 / 不动（自动关默认关闭）。
- [x] VPN 自动识别并切换节点 / 开关（Clash 系完整，v2rayN 仅系统代理）。
- [x] 空闲降能耗 + 回来询问状态。
- [x] 内嵌本地 API 可用。
- [x] 179 个测试通过。
- [ ] 代码签名 / 安装包（可选，当前为绿色单文件）。
- [ ] 浏览器插件上报网页失败（当前用 gstatic 探测近似）。
- [ ] 锁屏/解锁事件监听（当前用空闲边沿检测唤醒）。

## 11. 验证命令

```powershell
dotnet build Butler.sln
dotnet test Butler.sln

# 无界面自检：启动 API/采集/指标循环，7 秒后写 selftest.log 退出
dotnet run --project src/Butler.Windows -- --selftest

# 启动界面后 8 秒自动退出（用于冒烟）
dotnet run --project src/Butler.Windows -- --smoke
```

自检结果：`%APPDATA%\Butler\selftest.log`；运行日志：`%APPDATA%\Butler\logs\butler.log`。

## 12. 后续可做

1. 把状态目录/持久化收敛到核心层（当前状态目录在 Windows 端，内置 4 个示例状态）。
2. 浏览器扩展：真实上报“网页加载失败”，替代 gstatic 探测。
3. 锁屏/解锁 `SystemEvents.SessionSwitch` + 电源恢复事件。
4. 安装包（MSIX/Inno Setup）+ 代码签名，减少 SmartScreen 提示。
5. macOS / Linux 适配层（核心已平台无关）。
