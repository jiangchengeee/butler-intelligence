using System.Net;
using System.Text;
using Butler.Windows.Services;

namespace Butler.Windows.Tests;

internal static class TestPaths
{
    public static string NewDir(string prefix)
    {
        var dir = Path.Combine(
            AppContext.BaseDirectory, "test-tmp", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}

internal sealed class FakeProcessInventory : IProcessInventory
{
    public List<ProcessInfo> Items { get; } = new();

    public IReadOnlyList<ProcessInfo> GetProcesses() => Items;
}

internal sealed class FakeStartupSource : IStartupItemSource
{
    public List<StartupItem> Items { get; } = new();

    public IReadOnlyList<StartupItem> GetStartupItems() => Items;
}

internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

    public StubHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        => _responder = responder;

    public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);
        var path = request.RequestUri?.AbsolutePath.TrimStart('/') ?? string.Empty;
        Requests.Add((request.Method, path, body));
        return _responder(request, body ?? string.Empty);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}
