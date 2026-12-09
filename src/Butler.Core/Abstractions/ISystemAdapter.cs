using Butler.Core.Models;

namespace Butler.Core.Abstractions;

/// <summary>平台适配层：负责真正执行系统动作。Windows 实现为 PowerShell/进程/注册表。</summary>
public interface ISystemAdapter
{
    void Execute(ButlerAction action);
}
