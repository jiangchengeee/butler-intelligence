using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Butler.Server;

namespace Butler.Windows.Tests;

public class ApiHostTests
{
    [Fact]
    public async Task EmbeddedApiHost_ServesHealthEventsAndGaming()
    {
        var port = GetFreePort();
        var db = Path.Combine(TestPaths.NewDir("api"), "butler.db");
        var services = ButlerServices.Create(new ButlerBackendOptions(
            DbPath: db,
            OllamaEnabled: false));

        var app = ButlerApiHost.Create(services, $"http://127.0.0.1:{port}");
        try
        {
            await app.StartAsync();

            using var http = new HttpClient
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
                Timeout = TimeSpan.FromSeconds(10)
            };

            var health = await http.GetStringAsync("health");
            Assert.Contains("\"status\":\"ok\"", health);
            Assert.Contains("\"gaming\":false", health);

            var created = await http.PostAsJsonAsync("events", new
            {
                timestamp = DateTimeOffset.Now,
                stateId = "game",
                actionType = "foreground",
                payload = "test",
                foregroundApp = "chrome",
                durationMs = 1000
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

            var events = await http.GetStringAsync("events");
            Assert.Contains("chrome", events);

            var gaming = await http.PostAsJsonAsync("gaming", new { gaming = true });
            Assert.True(gaming.IsSuccessStatusCode);

            var healthAfter = await http.GetStringAsync("health");
            Assert.Contains("\"gaming\":true", healthAfter);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            services.Dispose();
            try { File.Delete(db); } catch { }
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
