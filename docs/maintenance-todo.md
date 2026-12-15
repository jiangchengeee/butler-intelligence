# 维护待办（第一轮，已完成）

> 基线：commit `9e3ac0e`（2026-12-13）。改之前先 `git branch --show-current && git log -1 --oneline` 确认 HEAD 未漂移；行号基于该 commit。
> 规模（排除 `obj/`、`bin/` 后）：`src/` 82 个 `.cs` / 11,002 行；`tests/` 31 个 `.cs` / 2,662 行；合计 113 个 / 13,664 行。测试 160 个（Core 42 + Windows 118）。

---

## 一、待修问题（按优先级）

### P1-1 设置保存失败被静默吞掉

**位置**：`src/Butler.Windows/ViewModels/MainViewModel.cs:601`

```csharp
private void Save()
{
    try { _runtime.SaveSettings(); } catch { }
}
```

**后果**：磁盘满、权限不足、文件被占用时，用户改了设置但没保存成功，界面上没有任何提示，下次启动设置回滚——属于最难排查的一类 bug。

### P1-2 托盘切换状态失败无记录

**位置**：`src/Butler.Windows/Tray/TrayController.cs:94`

```csharp
try { await _runtime.SwitchStateAsync(state.Id); }
catch { }
```

**后果**：切换状态失败（状态定义缺失、执行引擎异常）时界面无反馈、日志无记录。

### 其余空 catch 属于"故意忽略"（不改）

| 位置 | 为什么不加日志 |
|---|---|
| `Infrastructure/ProcessRunner.cs:36` | `Kill` 时进程可能已退出，抛异常属正常 |
| `Infrastructure/AppLog.cs:67` | 日志回调里再写日志会递归 |
| `Services/ResourceMonitor.cs:169` | 每秒轮询的高频路径，失败写日志会刷爆日志文件 |
| `Services/LocalModelSetupService.cs:248` | 同上，`Kill` 已退出场景 |
| `Services/ButlerRuntime.cs:885` | 退出阶段 `DisposeAsync` 失败，不应再上报 |
| `Services/Vpn/ClashVergeSetupService.cs:407` / `:424` | `CloseMainWindow` / `Kill` 对已退出进程操作，属正常 |

> 建议这 7 处顺手改成显式注释（`catch { /* 进程已退出，忽略 */ }`），让"故意忽略"和"忘记处理"在 review 里可区分。

---

## 二、修复方案

### 任务 A：两处静默失败改为带日志（30–40 分钟）

#### A1. `MainViewModel` 注入 `IAppLog`

`src/Butler.Windows/ViewModels/MainViewModel.cs`

```csharp
// 字段区
private readonly IAppLog _log;

// 构造函数（约 42 行）
public MainViewModel(ButlerRuntime runtime, AppSettings settings, IAppLog log)
{
    _runtime = runtime;
    _settings = settings;
    _log = log;
    _dispatcher = System.Windows.Application.Current.Dispatcher;
```

需要 `using Butler.Windows.Infrastructure;`。

```csharp
// Save()（约 599 行）
private void Save()
{
    try
    {
        _runtime.SaveSettings();
    }
    catch (Exception ex)
    {
        _log?.Warn($"保存设置失败：{ex.Message}");
    }
}
```

#### A2. `TrayController` 注入 `IAppLog`

`src/Butler.Windows/Tray/TrayController.cs`

```csharp
private readonly IAppLog _log;

public TrayController(ButlerRuntime runtime, Action show, Action exit, IAppLog log)
{
    _runtime = runtime;
    _show = show;
    _exit = exit;
    _log = log;
```

```csharp
// 约 92-96 行
try { await _runtime.SwitchStateAsync(state.Id); }
catch (Exception ex) { _log?.Warn($"从托盘切换状态失败：{ex.Message}"); }
```

#### A3. 更新构造调用

`src/Butler.Windows/App.xaml.cs`

```csharp
// 约 106 行
var viewModel = new MainViewModel(_runtime, _settings, _log);

// 约 108 行
_tray = new TrayController(_runtime, ShowWindow, ExitApplication, _log);
```

> `_log` 在 `StartAsync` 开头已赋值（`FileAppLog.CreateDefault()`），两处调用都在其后；统一用 `_log?.` 安全调用，避免签名变更后漏赋值。

### 任务 B：`ExitApplication` 整体兜底（10 分钟）

`src/Butler.Windows/App.xaml.cs:164`

`ExitApplication` 是 `async void`（作为 `Action` 回调传入 `TrayController`），`async void` 的异常无法被上层捕获，会直接终止进程。当前只有中间一段 `try/catch`，前后的 `_tray?.Dispose()`、`_window.ForceClose()` 没有保护。

```csharp
private async void ExitApplication()
{
    try
    {
        if (_exitStarted) return;
        _exitStarted = true;

        _tray?.Dispose();
        _tray = null;

        // ……原有逻辑保持不变……

        Shutdown();
    }
    catch (Exception ex)
    {
        _log?.Error("退出流程异常", ex);
        try { Shutdown(); } catch { /* 退出阶段最后兜底 */ }
    }
}
```

> **注意**：`Shutdown()` 在 try 末尾与 catch 中各有一次调用。`_exitStarted` 已防止"退出流程重入"，但要确认 `Shutdown()` 本身**幂等**（重复调用不会抛异常或重复释放资源）——若不确定，改成 `try { Shutdown(); } catch { }`。

### 任务 C：抽取 `LoopScheduler`（1 小时，本轮一并完成）

**要解决的问题**：`ButlerRuntime.StartAsync` 用 `List<Task> _loops` 维护 5 个 tick 循环；停机时只取消自己启动的部分，四处零散的 `Task.Run` 不在统一生命周期内，存在"停机后仍有循环在跑"的风险。

新增 `src/Butler.Windows/Services/LoopScheduler.cs`：

```csharp
namespace Butler.Windows.Services;

/// <summary>统一管理后台循环：一个取消源，停机时一次性取消并等待全部退出。</summary>
public sealed class LoopScheduler : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _loops = new();
    private readonly IAppLog _log;

    public LoopScheduler(IAppLog log) => _log = log;

    public CancellationToken Token => _cts.Token;

    public void Add(string name, Func<CancellationToken, Task> loop)
    {
        _loops.Add(Task.Run(async () =>
        {
            try { await loop(_cts.Token); }
            catch (OperationCanceledException) { /* 正常停机 */ }
            catch (Exception ex) { _log?.Error($"[循环 {name}] 异常退出", ex); }
        }, _cts.Token));
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        try { await Task.WhenAll(_loops); } catch { /* 已取消 */ }
        _loops.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts.Dispose();
    }
}
```

`ButlerRuntime` 侧改造：
- 字段 `List<Task> _loops` 换成 `LoopScheduler? _loops`
- `StartAsync` 里 `_loops = new LoopScheduler(_log); _loops.Add("foreground", ForegroundTickAsync); ...`
- `StopAsync` / `DisposeAsync` 调 `await _loops.StopAsync()`

---

## 三、验收标准

### 正向

- [x] `dotnet build`：无新增警告
- [x] `dotnet test`：160 个测试全部通过
- [x] 修改任意设置 → 关闭应用 → 重开，设置仍然生效
- [x] 从托盘切换状态正常，无异常弹窗
- [x] 任务 C：应用运行 5 分钟后关闭，进程内无残留循环（任务管理器确认进程已退出、日志无持续写入）

### 负向（证明改动真的生效）

- [x] **保存失败验证**：把 `%APPDATA%\Butler\settings.json` 设为只读，改一个设置触发保存，确认日志文件出现 `保存设置失败：...`（而不是毫无动静）
- [x] **托盘失败验证**：临时把某个状态定义改坏（如删掉 `stateId`），从托盘点该状态，确认日志出现 `从托盘切换状态失败：...`

---

## 四、提交规范

每个任务一个 commit，沿用既有 `type(scope): 说明` 风格：

```powershell
git pull
dotnet build && dotnet test          # 先确认基线是绿的

# 任务 A
git add src/Butler.Windows/ViewModels/MainViewModel.cs src/Butler.Windows/Tray/TrayController.cs src/Butler.Windows/App.xaml.cs
git commit -m "fix(logging): 设置保存与托盘切状态的失败改为记录日志"
git push

# 任务 B
git add src/Butler.Windows/App.xaml.cs
git commit -m "fix(app): 退出流程整体兜底，避免 async void 异常终止进程"
git push

# 任务 C
git add src/Butler.Windows/Services/LoopScheduler.cs src/Butler.Windows/Services/ButlerRuntime.cs
git commit -m "refactor(runtime): 抽出 LoopScheduler 统一管理后台循环与停机取消"
git push
```

---

## 五、后续（下一轮）

1. `ButlerRuntime` 拆分为 `SettingsService` / `ConversationService` / `ActionExecutor` / `VpnCoordinator` / `LoopScheduler`（当前 1921 行 / 146 方法）
2. `AskAsync`（约 330 行）拆分为意图解析 / 模型调用 / 降级兜底 / 记录四个私有方法
3. 题库抓取增加跨调用节流与结果缓存（当前已有 300ms 间隔 + 60 题上限 + robots.txt 校验）
