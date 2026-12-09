using Butler.Core.Abstractions;
using Butler.Core.Models;

namespace Butler.Cli;

/// <summary>Mac 上的假实现：只打印动作，不真正操作系统。</summary>
public sealed class ConsoleSystemAdapter : ISystemAdapter
{
    public void Execute(ButlerAction action)
    {
        Console.WriteLine($"[system] {action.Type}: {action.Payload}");
    }
}
