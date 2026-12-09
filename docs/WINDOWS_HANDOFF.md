# Butler Intelligence · Windows 开发交接文档

> 目的：让接手 Windows 开发的 AI / 开发者**无需回溯聊天记录**，直接照本文档干活。
> 更新日期：2026-12-09。核心层已完成，本文档只讲 Windows 侧要补的东西。

## 1. 项目是什么

一个 Windows 桌面"智能管家"：学习用户日常行为，自动挖掘出状态和操作序列，在合适时机给建议或代为执行，并管理资源（显存/内存/VPN/能耗）。详细设计见仓库根目录 `策划书.md`，本文档是它的 Windows 实施清单。

## 2. 当前已完成（核心层，平台无关）

- 解决方案 `Butler.sln`：
  - `src/Butler.Core`：类库（领域模型 + 引擎 + 服务 + 抽象接口）
  - `src/Butler.Api`：ASP.NET Core Minimal API（本地后端）
  - `src/Butler.Cli`：控制台演示
  - `tests/Butler.Core.Tests`：xUnit 单测（当前 32 个全过）
- 已实现能力：状态机、执行引擎、SQLite 行为存储、n-gram 预测、行为挖掘（时段+程序+工作日/周末、典型序列、置信度）、意图识别（LLM+规则回退）、候选状态命名、LLM 多级路由（本地 Ollama → DeepSeek → 规则）、游戏感知路由、资源优化决策、VPN 控制抽象。
- 构建：需 .NET 8 SDK。`dotnet build Butler.sln`，`dotnet test Butler.sln`。

## 3. 核心层已定义的抽象（Windows 必须实现）

所有接口都在 `Butler.Core.Abstractions` / `Butler.Core.Vpn`：

- `ISystemAdapter.Execute(ButlerAction action)`：真正执行系统动作。
- `IIdleDetector.GetIdleDuration()`：检测用户空闲时长。
- `IVpnController`：`ListNodesAsync / SelectNodeAsync / SetEnabledAsync`。
- `IVpnDetector`：`DetectAsync()` 返回对应 `IVpnController`。
- `IEventStore`：已有 `SqliteEventStore` 实现，直接用。
- `ILLMProvider`：已有 DeepSeek / Ollama / Null / Fallback / GamingAware，直接用。

## 4. Windows 要做的模块（按依赖顺序）

### 4.1 前台窗口采集器（最关键，先做）

用途：填充 `BehaviorEvent.ForegroundApp` 和 `BehaviorEvent.DurationMs`，这是行为挖掘的输入，没有它挖掘就是空的。

- 周期性（建议 5~10 秒）调用 `GetForegroundWindow` + `GetWindowText` / `QueryFullProcessImageName` 拿当前前台程序名。
- 统计每个前台程序连续持续时间，作为 `DurationMs`。
- 发现状态切换（当前前台程序变化）时，把上一个程序的一段行为通过 `POST /events` 写进后端。
- 同时：检测前台是不是"游戏"（可用已知游戏进程名/GPU 占用判断），是则 `POST /gaming {"gaming":true}`，不是则发 false。

### 4.2 系统执行适配层 `WindowsSystemAdapter`

实现 `ISystemAdapter.Execute(ButlerAction)`，按 `ButlerAction.Type` 分发：

- `open_url` → 默认浏览器打开 Payload。
- `launch_app` → 启动 Payload 里的 exe 路径。
- `close_app` → 关闭指定进程。
- `run_script` → 执行 PowerShell 脚本。
- `set_system` → 解析 Payload（如 `power_plan=high_performance`、`notifications=off`、`volume=30`），调 Windows API / PowerShell。
- `clean_cache` → 清理临时文件（`%TEMP%`、浏览器缓存等，注意安全）。
- `shutdown` → 关机/重启，**必须二次确认**。

### 4.3 空闲检测与休眠（`IIdleDetector`）

- 用 `GetLastInputInfo` 计算空闲时长。
- 超过阈值（建议 10~15 分钟）→ 降能耗（切省电电源计划、关屏幕或睡眠）。
- 监听系统唤醒事件（`SystemEvents.SessionSwitch` / `Resume`）→ 恢复后弹悬浮窗问"现在进入什么状态"。

### 4.4 托盘 + 开机自启

- 托盘图标：右键菜单（打开悬浮窗 / 退出 / 开关 AI / 切状态）。
- 开机自启：写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 注册表项。

### 4.5 WPF 悬浮窗（交互核心）

功能（设计见 `策划书.md` 3 节"建议呈现"）：

- 一个可拖动的轻量窗口，始终置顶可选。
- 内置 AI 聊天输入框：对话 → 调后端 `/intent` 或未来新增的对话接口。
- 电脑面板：显示当前状态、显存占用、VPN 状况。
- 预测到"可能的下一步"时弹建议卡片，带「打开」/「忽略」按钮。
- 置信度 ≥ 0.9（`ConfidencePolicy.AutoExecuteThreshold`）可直接代为执行；低于 0.9 询问；关机/重启永不自动、必须二次确认。

### 4.6 资源监控与清理

- GPU 显存：解析 `nvidia-smi --query-gpu=memory.used --format=csv`（或 NVML）。
- 内存：Windows API（`GlobalMemoryStatusEx`）或按进程读 `Process.WorkingSet64`。
- 对每个后台进程，结合行为挖掘推断"该程序 90% 不需要"（`ResourceDecider.Decide`）：
  - `AutoClose` → 直接 `close_app`。
  - `Ask` → 悬浮窗询问。
  - `Ignore` → 不动。

### 4.10 主动建议未知选项

- 枚举后台程序、开机自启项、系统设置（电源计划 / 通知 / VPN 等），找出"用户从未使用 / 从未改动"的项。
- 生成 `ProactiveSuggestion`（Title、Description、可选 Action、Confidence）。
- 按 `ConfidencePolicy` 决定自动执行还是询问；默认只建议、不擅自改动。

### 4.11 学习状态特殊交互

- 刷题卡住检测：识别前台是 LeetCode / 洛谷 / 编辑器，配合 `IIdleDetector` 长时间无操作，弹悬浮窗问"需要提示吗"。
- 视频学习提问：识别 B 站 / YouTube 等视频平台，优先拿字幕生成基础选择题；无字幕则降级为"看完后考你概括 / 自测"。
- 提示生成走 LLM 链（本地 Ollama → DeepSeek → 规则），本地答不上自动切 DeepSeek。

### 4.7 VPN 检测与控制

- 实现多个 `IVpnDetector`（FlClash / Clash Verge / v2rayN 等），用进程名 + 控制端口探测识别。
- 识别到 Clash 系后，实现 `ClashVpnController` 调本地控制 API：
  - `GET /proxies` 列节点，`GET /proxies/{group}/delay` 测延迟。
  - `PUT /proxies/{group}` 切节点，`PATCH /configs` 切模式。
  - 关闭：切直连或停系统代理 / TUN。
- 注意：本机 FlClash 的 `external-controller` 当前为空，需在 FlClash 设置里开启并设端口（如 `127.0.0.1:9090`）和密钥。
- 网页加载失败自动调整：实现 `IWebStatusDetector`（浏览器插件 / 网络探测），失败时调核心 `VpnAutoAdjuster` 切节点，并在悬浮窗提示用户。

### 4.8 本地模型（Ollama）

- 目标机装 Ollama，`ollama pull qwen2.5:3b`（或 7b）。
- 后端已按"本地优先、DeepSeek 兜底"路由，配置见第 6 节。
- 模型 `keep_alive` 默认 5 分钟，空闲自动卸载；进入游戏状态会自动卸载并直连 DeepSeek。

## 5. 已有 API 端点

| 方法 | 路径 | 说明 |
|------|------|------|
| GET | `/health` | 健康检查 |
| POST | `/events` | 写一条行为事件（JSON 为 `BehaviorEvent`） |
| GET | `/events` | 读全部事件 |
| GET | `/mine` | 挖掘候选状态 |
| POST | `/predict` | 预测下一步（body: `{recent:[...]}`） |
| POST | `/intent` | 意图识别（body: `{input, states:[...]}`） |
| POST | `/name` | 给候选状态起名（body: `CandidateState`） |
| POST | `/gaming` | 切游戏模式（body: `{gaming:true/false}`） |

## 6. 配置项（appsettings 或环境变量）

- `DbPath`：SQLite 文件路径，默认 `butler.db`。
- `Ollama:Enabled` / `Ollama:BaseUrl` / `Ollama:Model` / `Ollama:KeepAlive`。
- `DeepSeek:ApiKey` 或环境变量 `DEEPSEEK_API_KEY`：DeepSeek 兜底 key，可选。

## 7. 关键数据模型

- `BehaviorEvent(Timestamp, StateId, ActionType, Payload, ForegroundApp=null, DurationMs=0)`
- `ButlerAction(Type, Payload)`：动作类型 `open_url / launch_app / close_app / run_script / set_system / clean_cache / shutdown`
- `CandidateState`：挖掘产出（含 `Confidence`、`TypicalSequence`）

## 8. 关键决策规则（务必遵守）

- 置信度按风险分级（`ConfidencePolicy`）：
  - 低风险（打开网页/程序）：≥ 0.8 自动执行。
  - 中风险（调设置/关后台）：≥ 0.9 自动执行。
  - 高风险（关机/重启/关 VPN/删文件）：永不自动，必须用户确认。
  - 无证据（0）→ 不动。
- 冷启动阶段建议一律只建议、不自动。
- AI 每一层都可关闭、可降级，断网/无 key 也必须能用。

## 9. 发布

目标：任意 Windows 电脑双击即用，不要求预装 .NET。

```powershell
dotnet publish src/Butler.Api -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

## 10. 验收清单（Windows 侧做完的标准）

- [ ] 开机自启 + 托盘常驻。
- [ ] 前台采集器稳定写入 `ForegroundApp` + `DurationMs`。
- [ ] 游戏状态能触发 `/gaming`，本地模型卸载、显存让给游戏。
- [ ] 悬浮窗能显示当前状态 / 显存 / VPN 状况，能聊天、能给建议、能按 90% 规则代为执行。
- [ ] 资源清理按 90% 规则自动关 / 询问 / 不动。
- [ ] VPN 能自动识别并切换节点 / 开关。
- [ ] 空闲自动降能耗休眠，唤醒后询问状态。
