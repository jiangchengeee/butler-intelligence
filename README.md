# Butler Intelligence 🧠

一个给自己用的 Windows 桌面智能管家：它默默记录你每天怎么用电脑，然后**自己长出**「状态」和「操作序列」，在合适的时候提醒你、或直接帮你做。

> 比如它发现你每个工作日晚上 19 点都打开 Steam 打游戏，就会生成一个「游戏」状态；下次到点弹出建议「要打开 Steam 吗？」

## 现在能干什么

**核心大脑**（跨平台 .NET 8）：

- 行为记录：每次操作 / 前台程序 + 时长存进 SQLite
- 行为挖掘：按时段 + 前台程序 + 工作日/周末，聚类出「候选状态」
- 序列挖掘：从行为里挖出「典型操作序列」
- 会话切分：把连续操作按空闲间隔切成一段段会话
- 下一步预测：n-gram 猜你接下来要干嘛
- 意图识别：说一句「我想打游戏」就映射到状态
- 候选状态命名：用 LLM 给自动挖出来的状态起名字
- LLM 可插拔：本地 Ollama 优先 → DeepSeek 兜底 → 规则兜底
- 资源优化：置信度 90% 自动清理后台、否则先问

**Windows 桌面层**（`src/Butler.Windows`）：

- WPF 悬浮窗：当前状态、显存/内存/CPU、VPN、建议卡片、聊天输入；聊天消息可选中复制
- 托盘常驻 + 开机自启（HKCU，无需管理员）；任务栏显示 Butler 图标，最小化后点任务栏恢复；`--background` 开机启动时最小化到任务栏，不会凭空消失
- 3 分钟没操作管家窗口会自动最小化到任务栏（不是关闭）；设置里可关，`UiAutoMinimizeMinutes` 可调
- 应用图标 + 桌面快捷方式（`scripts/create-shortcut.ps1`）
- 前台窗口采集器：进程名、窗口标题、持续时长，5 分钟自动落一段
- 空闲检测：超过阈值切省电电源计划 / 关显示器；回来后询问进入什么状态
- 服务器状态：点击立即熄屏，主机保持在线、不自动休眠，方便远程连接
- 系统动作：开网页、启动/关闭程序、跑 PowerShell、改电源计划/通知/音量/主题、清缓存、关机/重启/锁屏/睡眠
- 游戏识别：切高性能电源、卸载本地模型、让出显存
- 资源清理：结合行为记录判断「长期没用过」，按 90% 规则自动关 / 询问 / 不动
- VPN：识别 FlClash（FlClash / FlClashCore / FlClashHelperService）/ Clash Verge / v2rayN；FlClash 没开 external-controller 时也会显示真实运行状态（TUN/系统代理）；开启外部控制后支持列节点、测速切节点、开关
- 按需 VPN：只有前台浏览器标题命中 Google / YouTube / GitHub 等外网站点时才尝试开，国内网页不会因为 gstatic 探测失败被误开；Clash Verge 通过系统代理自动开关（实测 Google/YouTube 可用）；FlClash 的 VPN 开关不受 external-controller 控制，会明确提示手动打开
- FlClash 自动迁移：检测到 FlClash 而没装 Clash Verge 时，自动下载官方安装包（GitHub Releases → 镜像兜底，SHA256 校验后 `/S` 静默安装），把 FlClash 订阅配置迁移成 Clash Verge local 配置，开启 external-controller 后关闭 FlClash；设置里可关。安装包二进制不进仓库，可运行 `scripts/bootstrap-clashverge.ps1` 预下载
- 开机接管：Clash Verge 已安装但没在跑、或 FlClash 又抢了 VPN 时，自动启动 Clash Verge、注册它的开机自启、关闭 FlClash
- 节点自动恢复：只在外网站点前台时探测；网络探测失败/节点延迟 >2 秒才换最低延迟（4 分钟冷却）；**切到新外网站点不再全节点测速**，避免打断 Codex/ChatGPT 这类长连接；**扫描 Clash 组里的全部节点**（并发 16）；看抖音等国内页面不会换节点，也不会被「剩余流量/套餐到期」这类订阅信息条目误导；从 Google 快速切回抖音时，已发出的探测会被忽略
- 通用“需要翻墙”识别：外网站点名单约 45 个；**不在名单里的站点只要打不开**（错误页，或标题卡在裸域名 20 秒）也会自动开 VPN 并提示刷新，不用一个个网址加；错误页换区域节点 30 分钟最多 3 次，避免反复打断连接
- 按需关闭：离开外网 5 分钟自动关 VPN；默认连手动/上次遗留的 VPN 也接管，不在外网就关掉（`VpnAdoptExisting=false` 则只关 Butler 自己开的）
- 主动建议：开机自启项、长期挂着的后台程序、学习时通知没关
- 建议可忽略：点「不再提醒」会持久化，重启后也不再问；正在运行的启动项和音乐类应用不会被建议关闭
- 聊天可复制：每条消息都是只读文本框，拖选后 Ctrl+C；问「你是谁 / 能干什么」会给结构化介绍，说「没听懂」会给更短的解释
- 每条回复标注来源：模型回答标「本地模型 qwen2.5:3b / DeepSeek」，固定话术、VPN 开关、状态切换标「Butler 规则」，题库题目标「本地题库」，判分标「规则判分（未调用模型）」
- 学习助手：刷题卡住提示、视频看完自测题；**本地题库**支持「出题 <网址>」从网页生成题目、「随机出题」抽题、答题后判分给解析；学习时每 15 分钟自动从题库出题（`AutoQuizMinutes`，0=关），答错的题下次优先、10 分钟内不重复
- 内嵌本地 API：桌面端和 HTTP API 共享同一个 SQLite / LLM

## 快速开始

### 方式一：直接跑源码

需要 .NET 8 SDK。

```bash
dotnet run --project src/Butler.Windows
```

### 方式二：发布成双击即用的 exe

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

产物在 `publish\Butler.exe`，自包含单文件，目标机器不需要预装 .NET。双击运行即可；首次启动会在 `%APPDATA%\Butler` 创建设置、日志和行为库。想生成桌面快捷方式：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/create-shortcut.ps1
```

更详细的操作见 [docs/使用说明.md](docs/使用说明.md)。

### 方式三：只跑本地后端

```bash
dotnet run --project src/Butler.Api --urls http://localhost:5000
curl http://localhost:5000/health
```

## 使用要点

- **默认只读**：只记录、只建议，不自动执行。设置里可切「半自动 / 全自动」。
- **二进制不入仓库**：超过 1MB 的安装包/二进制走 GitHub Releases 或按需下载；`.githooks/pre-commit` 会拦截误提交（启用：`git config core.hooksPath .githooks`）。
- **默认状态是「日常」**：开机不会切高性能电源、也不会关通知；只有你选「游戏」或检测到游戏时才会做那些调整。
- **高风险永不自动**：关机 / 重启 / 跑脚本 / 关 VPN 必须二次确认；关机/重启默认先等 60 秒，可用 `delay=0` 显式立即执行。
- **自动关后台默认关闭**：打开后也只有置信度 ≥ 90%、且不在游戏平台/通讯/网盘等保护名单里的程序才会被关。
- **开发环境永久保护**：`node` / `dotnet` / `python` / `java` / 终端 / IDE / Docker / 数据库等进程既不会被建议关闭，也不会被自动关；Butler 自己的所有祖先进程同样受保护。
- **Butler 自身不参与学习**：前台切到管家园地时只显示「管家自身（不参与学习）」，不会写入前台记录或生成候选状态。
- **VPN/代理客户端不参与学习**：Clash Verge / FlClash / mihomo 等只作为基础设施，不生成使用序列、不建议关闭。
- **默认先学 24 小时**：新装或刚有行为数据时只记录不打扰；`LearningWarmupHours` 可调，0 = 立即建议。候选状态还要求至少跨 2 天出现，避免一个下午就下结论。
- 关闭悬浮窗只是收到托盘；真正退出请右键托盘「退出 Butler」。
- 数据都在本地：`%APPDATA%\Butler\butler.db`；日志 `%APPDATA%\Butler\logs\butler.log`。

## API

桌面端运行时，`http://127.0.0.1:5080`（端口可在设置里改）提供同一套 API：

| 方法 | 路径 | 说明 |
|------|------|------|
| GET | `/health` | 健康检查 + 游戏状态 + 事件数 |
| POST | `/events` | 写一条行为事件（JSON 为 `BehaviorEvent`） |
| GET | `/events` | 读全部事件 |
| GET | `/mine` | 挖掘候选状态 |
| GET | `/sessions?minutes=30` | 按空闲间隔切会话 |
| POST | `/predict` | 预测下一步（body: `{recent:[...]}`） |
| POST | `/intent` | 意图识别（body: `{input, states:[...]}`） |
| POST | `/name` | 给候选状态起名（body: `CandidateState`） |
| POST | `/gaming` | 切游戏模式（body: `{gaming:true/false}`） |

## 配置

`%APPDATA%\Butler\settings.json` 首次启动自动生成，常用项：

- `Permission`：`ReadOnly` / `SemiAuto` / `FullAuto`
- `AllowAutoCloseBackgroundApps`：是否允许按 90% 规则自动关后台
- `Ollama`：本地模型地址/模型名；DeepSeek key 建议放环境变量 `DEEPSEEK_API_KEY`
- `VpnControllerUrl` / `VpnSecret` / `VpnGroup`：Clash 外部控制地址与密钥
- `IdleMinutes` / `IdleBehavior`：空闲阈值与动作（省电 / 关屏 / 睡眠）
- `GamingProcesses`：追加自己的游戏进程名

## 测试

```bash
dotnet build Butler.sln
dotnet test Butler.sln
```

当前：179 个测试（核心 42 + Windows 137）全部通过。Windows 测试覆盖前台切段、动作解析、空闲边沿、游戏识别、资源决策、进程安全边界、主动建议、学习助手、Clash 控制、设置持久化、内嵌 API。

## 架构

```
┌─────────────────────────────┐
│ WPF 悬浮窗 / 托盘（Butler.Windows） │
│  采集 · 空闲 · 资源 · VPN · 学习    │
└──────────────┬──────────────┘
               │ 进程内直接调用 + 本地 HTTP API
┌──────────────▼──────────────┐
│ Butler.Server（Kestrel，仅回环）     │
│  /events /mine /predict /intent ... │
└──────────────┬──────────────┘
               │
┌──────────────▼──────────────┐
│ Butler.Core（状态机 / 挖掘 / 预测 / LLM）│
│ SQLite 行为库 + n-gram + 规则兜底        │
└─────────────────────────────┘
```

- `src/Butler.Windows`：WinExe，`net8.0-windows`，WPF + WinForms 托盘。
- `src/Butler.Server`：端点定义，供 API 和桌面端内嵌服务共用。
- `src/Butler.Core`：平台无关核心。
- `src/Butler.Api`：控制台后端（调试/单独部署）。
- `tests/`：xUnit。

Windows 侧实现细节和验收清单见 [docs/WINDOWS_HANDOFF.md](docs/WINDOWS_HANDOFF.md)，完整设计见 [策划书.md](策划书.md)。

## 为什么做

给自己做个用得爽的工具，顺便把「记录 → 学习 → 建议 → 执行」这条链路完整做一遍。

- 题库脚本：`scripts/build-quiz-bank.ps1` 批量抓站生成题目（默认 `https://xiaolincoding.com/`，40 页 × 4 题），写入 `%APPDATA%\Butler\knowledge.json`；参数 `-Url -MaxPages -PerPage -Force`
