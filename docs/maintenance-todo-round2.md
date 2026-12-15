# 维护待办（第二轮）

> 基线：commit `9613170` 之后（2026-12-16）。对照第一轮评审意见的 5 条可改点。

## 一、5 条评审意见与处理

### P1 死代码：`QuizReviewService.IsAcceptable(IEnumerable<...>)` 🔴
- 问题：没有任何调用处；且 `Any` 语义与名字矛盾（读起来像“全部可接受”）。
- 处理：**已删除**（单题审核 `IsAcceptable(KnowledgeQuestion)` 保留）。

### P2 关键词黑名单“打补丁式过滤” 🟠
- 问题：约 50 个词的黑名单误杀风险高（如“目录/章节/作者/网站”会误伤 Linux、Git 等正常技术题）。
- 处理：
  - 移除过宽的通用词：`章节 / 目录 / 作者 / 网站 / 链接 / 观看`，改为更具体的短语（`哪一章`、`本书`、`资料中` 等）；
  - 新增 **DeepSeek 语义复审**：规则过滤后，把整批题目交给强模型判断是否考查技术知识，返回 `keepIndexes`；解析失败/调用失败时保留原题（不误删）；
  - 保留 11 个规则用例 + 3 个 LoopScheduler 用例。

### P3 `LoopScheduler.StopAsync` 静默 catch 🟠
- 问题：`catch { }` 把超时也当正常吞掉。
- 处理：区分 `TimeoutException`（`_log.Warn("后台循环未在 {timeout} 内全部退出")`）、`OperationCanceledException`（正常）、其他异常（记日志）；行为不变仍会继续停机。

### P4 `LoopScheduler` 没有测试 🟡
- 新增 `tests/Butler.Windows.Tests/LoopSchedulerTests.cs`：
  - `StopAsync_ReturnsEvenIfLoopIgnoresCancellation`（超时不会挂住）
  - `StopAsync_CancelsCooperativeLoops`
  - `LoopException_IsLogged`（循环异常写日志）

### P5 文档收尾 🟡
- `docs/maintenance-todo.md` 7 个验收项已勾选并标记第一轮完成；
- 本文件补齐第二轮记录。

## 二、验收

- [x] `dotnet build` 0 警告 0 错误
- [x] `dotnet test` 全部通过（Core 42 + Windows 168 = 210）
- [x] 关键词误杀回归：`查看目录`、`Git 提交作者`、`Linux 章节` 等正常技术题不再被拦
- [x] 题库导入时 DeepSeek 语义复审生效（无 key / 失败时保留原题）

## 三、后续（下一轮）

1. `ButlerRuntime` 继续拆分（SettingsService / ConversationService / ActionExecutor / VpnCoordinator）
2. `AskAsync`（约 330 行）拆成意图解析 / 模型调用 / 降级 / 记录
3. 题目黑名单词表迁到 `settings.json` 或 `quiz-review.json`，允许用户自定义
