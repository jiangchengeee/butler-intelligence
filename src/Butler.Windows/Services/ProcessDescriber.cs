using System.Collections.Concurrent;
using System.Diagnostics;

namespace Butler.Windows.Services;

/// <summary>关闭进程前的“体检报告”：这个进程是什么、谁做的、在哪、占多少内存。</summary>
public static class ProcessDescriber
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kspdfocrworker"] = "WPS PDF 的 OCR 识别后台进程（用 WPS 做 PDF 文字识别时启动，空闲会自动退出）",
        ["ksolaunch"] = "WPS 的快速启动辅助进程",
        ["wpscloudsvr"] = "WPS 云文档同步服务",
        ["ollama"] = "Ollama 本地模型宿主（Butler 的本地模型依赖它）",
        ["llama-server"] = "Ollama 的推理后端，正在跑本地模型",
        ["l-connect-service"] = "联力 L-Connect 的风扇/灯效控制服务",
        ["node"] = "Node.js 运行时，可能承载开发工具或 DSH"
    };

    public static string Describe(string? processName)
    {
        var name = ForegroundAppClassifier.Normalize(processName);
        if (string.IsNullOrWhiteSpace(name) || name == "未知程序")
            return "无法识别这个进程。";

        return Cache.GetOrAdd(name, Build);
    }

    private static string Build(string name)
    {
        try
        {
            var processes = Process.GetProcessesByName(name);
            if (processes.Length == 0)
            {
                return Known.TryGetValue(name, out var idleInfo)
                    ? $"进程说明：{name} 当前没有在运行。{idleInfo}。"
                    : $"进程说明：{name} 当前没有在运行。";
            }

            var process = processes
                .OrderByDescending(p =>
                {
                    try { return p.WorkingSet64; }
                    catch { return 0; }
                })
                .First();

            var path = string.Empty;
            try { path = process.MainModule?.FileName ?? string.Empty; } catch { }

            var memory = 0d;
            try { memory = process.WorkingSet64 / 1024d / 1024d; } catch { }

            var started = string.Empty;
            try { started = process.StartTime.ToString("HH:mm"); } catch { }

            var company = string.Empty;
            var product = string.Empty;
            var description = string.Empty;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    company = info.CompanyName ?? string.Empty;
                    product = info.ProductName ?? string.Empty;
                    description = info.FileDescription ?? string.Empty;
                }
                catch
                {
                    // 读不到版本信息不影响主流程。
                }
            }

            var friendly = Known.TryGetValue(name, out var known) ? known : string.Empty;
            var who = string.Join(" / ", new[] { product, company }
                .Where(x => !string.IsNullOrWhiteSpace(x)))
                .Trim(' ', '/');

            var parts = new List<string> { $"进程说明：{name}" };
            if (friendly.Length > 0)
                parts.Add(friendly);
            else if (who.Length > 0 || description.Length > 0)
                parts.Add(string.IsNullOrWhiteSpace(who) ? description : $"{who}（{description}）");

            if (path.Length > 0)
                parts.Add($"路径 {path}");
            if (started.Length > 0)
                parts.Add($"启动于 {started}");
            parts.Add($"当前占用 {memory:F0} MB");

            return string.Join("；", parts) + "。";
        }
        catch
        {
            return $"进程说明：{name}（暂时读不到详细信息）。";
        }
    }
}
