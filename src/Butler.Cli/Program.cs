using Butler.Core.Engine;
using Butler.Core.Infrastructure;
using Butler.Core.Models;
using Butler.Cli;

var store = new InMemoryEventStore();
var adapter = new ConsoleSystemAdapter();
var machine = new StateMachine();
var engine = new ExecutionEngine(adapter, store);

machine.Register(new State(
    "game",
    "游戏",
    "打开游戏并切换到高性能状态",
    new[]
    {
        new ButlerAction("set_system", "power_plan=high_performance"),
        new ButlerAction("launch_app", "D:\\Games\\example.exe"),
        new ButlerAction("open_url", "https://discord.com")
    }));

Console.WriteLine("Butler Intelligence · Phase 1 demo");

var current = machine.SwitchTo("game");
Console.WriteLine($"切换到状态: {current.Name}");

var executed = engine.Execute(current);
Console.WriteLine($"已执行 {executed} 个动作");

Console.WriteLine("--- 行为记录 ---");
foreach (var e in store.GetAll())
    Console.WriteLine($"{e.Timestamp:HH:mm:ss} | {e.StateId} | {e.ActionType} | {e.Payload}");
