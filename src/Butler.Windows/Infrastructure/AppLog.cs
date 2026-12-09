using System.Text;

namespace Butler.Windows.Infrastructure;

public interface IAppLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
    event Action<string>? Written;
}

public sealed class NullAppLog : IAppLog
{
    public static readonly NullAppLog Instance = new();
    public event Action<string>? Written { add { } remove { } }
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message, Exception? exception = null) { }
}

/// <summary>极简滚动文件日志，避免为了日志引入额外依赖。</summary>
public sealed class FileAppLog : IAppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;

    public FileAppLog(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public static FileAppLog CreateDefault() => new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Butler", "logs", "butler.log"));

    public event Action<string>? Written;

    public void Info(string message) => Write("INFO", message, null);
    public void Warn(string message) => Write("WARN", message, null);
    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        if (exception is not null)
            line += Environment.NewLine + exception;

        try
        {
            lock (_gate)
            {
                RotateIfNeeded();
                File.AppendAllText(_path, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不能影响主流程。
        }

        try { Written?.Invoke(line); } catch { }
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length < MaxBytes)
            return;

        var backup = _path + ".1";
        if (File.Exists(backup))
            File.Delete(backup);
        File.Move(_path, backup);
    }
}
