# Butler Intelligence 🧠

一个给自己用的 Windows 桌面智能管家：它默默记录你每天怎么用电脑，然后**自己长出**「状态」和「操作序列」，在合适的时候提醒你、或直接帮你做。

> 比如它发现你每个工作日晚上 19 点都打开 Steam 打游戏，就会生成一个「游戏」状态；下次到点弹出建议「要打开 Steam 吗？」

## 现在能干什么

目前完成的是**核心大脑 + 本地后端**（Windows 图形界面还在做）：

- 行为记录：把每次操作存进 SQLite
- 行为挖掘：按时段 + 前台程序 + 工作日/周末，聚类出「候选状态」
- 序列挖掘：从行为里挖出「典型操作序列」
- 会话切分：把连续操作按空闲间隔切成一段段会话
- 下一步预测：n-gram 猜你接下来会干嘛
- 意图识别：说一句「我想打游戏」就映射到状态
- 候选状态命名：用 LLM 给自动挖出来的状态起名字
- LLM 可插拔：本地 Ollama 优先 → DeepSeek 兜底 → 规则兜底
- 资源优化：置信度 90% 自动清理后台、否则先问你

## 快速开始

需要 .NET 8 SDK。

```bash
# 跑本地后端
dotnet run --project src/Butler.Api --urls http://localhost:5000
```

然后玩几个接口：

```bash
curl http://localhost:5000/health

curl -X POST http://localhost:5000/events \
  -H "Content-Type: application/json" \
  -d '{"timestamp":"2026-12-09T19:30:00Z","stateId":"game","actionType":"launch_app","payload":"Steam","foregroundApp":"Steam","durationMs":1000}'

curl http://localhost:5000/mine
```

或者跑一个控制台演示：

```bash
dotnet run --project src/Butler.Cli
```

## 当前进度

- ✅ 核心引擎（状态机、执行、行为记录、SQLite）
- ✅ 行为挖掘 + 预测 + 意图识别 + LLM 路由
- ⬜ Windows 图形界面（悬浮窗、托盘）
- ⬜ Windows 系统适配层（开程序、调设置、关通知等）
- ⬜ 前台采集器（采集你正在用什么程序）

Windows 部分要做什么，见 [docs/WINDOWS_HANDOFF.md](docs/WINDOWS_HANDOFF.md)。

## 架构

```
WPF 悬浮窗（待做）
        ↓
本地后端 ASP.NET Core（/events /mine /predict /intent /name /gaming）
        ↓
SQLite 行为存储 + 挖掘 / 预测 / LLM 服务
```

详细设计见 [策划书.md](策划书.md)。

## 为什么做

给自己做个用得爽的工具，顺便把「记录 → 学习 → 建议 → 执行」这条链路完整做一遍。
