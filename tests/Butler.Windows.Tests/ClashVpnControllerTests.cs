using System.Net;
using Butler.Windows.Services.Vpn;

namespace Butler.Windows.Tests;

public class ClashVpnControllerTests
{
    private const string ProxiesJson = """
        {
          "proxies": {
            "PROXY": {
              "type": "Selector",
              "now": "node-a",
              "all": ["node-a", "node-b", "DIRECT", "REJECT"]
            }
          }
        }
        """;

    private const string GlobalProxiesJson = """
        {
          "proxies": {
            "GLOBAL": {
              "type": "Selector",
              "now": "node-a",
              "all": ["node-a", "node-b", "DIRECT", "REJECT"]
            }
          }
        }
        """;

    [Fact]
    public async Task ProxiedConnectionForForegroundProcess_IsDetected()
    {
        var handler = new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path == "connections")
            {
                return StubHttpHandler.Json("""
                    {
                      "connections": [
                        {"metadata":{"host":"www.google.com","process":"chrome.exe"},
                         "chains":["节点选择","香港HK-HY2","谷歌服务"]},
                        {"metadata":{"host":"www.baidu.com","process":"chrome.exe"},
                         "chains":["DIRECT"]}
                      ]
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        Assert.True(await controller.HasActiveProxiedConnectionAsync("chrome"));
        Assert.False(await controller.HasActiveProxiedConnectionAsync("notepad"));
    }

    [Fact]
    public async Task DevHostChildProcessProxyConnection_IsDetected()
    {
        var handler = new StubHttpHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.TrimStart('/') == "connections")
            {
                return StubHttpHandler.Json("""
                    {"connections":[{"metadata":{"host":"api.openai.com","process":"node.exe"},
                     "chains":["节点选择","美国LA-优化-GPT"]}]}
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        Assert.True(await controller.HasActiveProxiedConnectionAsync("WindowsTerminal"));
    }

    private static (ClashVpnController Controller, StubHttpHandler Handler) Create()
    {
        var handler = new StubHttpHandler((request, body) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            return (request.Method.Method, path) switch
            {
                ("GET", "proxies") => StubHttpHandler.Json(ProxiesJson),
                ("GET", "proxies/node-a/delay") => StubHttpHandler.Json("{\"delay\":120}"),
                ("GET", "proxies/node-b/delay") => StubHttpHandler.Json("{\"delay\":40}"),
                ("GET", "configs") => StubHttpHandler.Json("{\"mode\":\"rule\"}"),
                ("PUT", "proxies/PROXY") => new HttpResponseMessage(HttpStatusCode.NoContent),
                ("PATCH", "configs") => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        return (new ClashVpnController(http, "PROXY"), handler);
    }

    [Fact]
    public async Task ListNodes_ExcludesDirectAndReject()
    {
        var (controller, _) = Create();

        var nodes = await controller.ListNodesAsync();

        Assert.Equal(new[] { "node-a", "node-b" }, nodes);
    }

    [Fact]
    public async Task ListNodes_ExcludesSubscriptionInfoEntries()
    {
        const string json = """
            {
              "proxies": {
                "PROXY": {
                  "type": "Selector",
                  "now": "node-a",
                  "all": ["node-a", "剩余流量：20.54 GB", "套餐到期：长期有效", "DIRECT"]
                }
              }
            }
            """;

        var handler = new StubHttpHandler((_, _) => StubHttpHandler.Json(json));
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        var nodes = await controller.ListNodesAsync();

        Assert.Equal(new[] { "node-a" }, nodes);
        Assert.True(ClashVpnController.IsRealNode("node-a"));
        Assert.False(ClashVpnController.IsRealNode("剩余流量：20.54 GB"));
        Assert.False(ClashVpnController.IsRealNode("套餐到期：长期有效"));
    }

    [Fact]
    public async Task SelectFastestNode_PicksLowestDelay_AndSelectsIt()
    {
        var (controller, handler) = Create();

        var selected = await controller.SelectFastestNodeAsync();

        Assert.Equal("node-b", selected);
        var put = Assert.Single(handler.Requests.Where(r =>
            r.Method == HttpMethod.Put && r.Path == "proxies/PROXY"));
        Assert.Contains("node-b", put.Body);
    }

    [Fact]
    public async Task SelectFastestNode_ScansAllNodes_NotJustFirst16()
    {
        var nodes = Enumerable.Range(1, 20).Select(i => $"node-{i}").ToList();
        var all = string.Join(",", nodes.Select(n => $"\"{n}\""));
        var json = $$"""
            {
              "proxies": {
                "PROXY": {
                  "type": "Selector",
                  "now": "node-1",
                  "all": [{{all}}]
                }
              }
            }
            """;

        var handler = new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            return (request.Method.Method, path) switch
            {
                ("GET", "proxies") => StubHttpHandler.Json(json),
                ("PUT", "proxies/PROXY") => new HttpResponseMessage(HttpStatusCode.NoContent),
                ("GET", var p) when p.StartsWith("proxies/") && p.EndsWith("/delay") =>
                    StubHttpHandler.Json(p.Contains("node-20")
                        ? "{\"delay\":30}"
                        : "{\"delay\":9999}"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        var selected = await controller.SelectFastestNodeAsync();

        Assert.Equal("node-20", selected);
        Assert.Contains(handler.Requests, r => r.Path == "proxies/node-20/delay");
    }

    [Fact]
    public async Task SelectFastestNode_FallsBackToActualGroup_WhenConfiguredGroupMissing()
    {
        var handler = new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            return (request.Method.Method, path) switch
            {
                ("GET", "proxies") => StubHttpHandler.Json(GlobalProxiesJson),
                ("GET", "proxies/node-a/delay") => StubHttpHandler.Json("{\"delay\":120}"),
                ("GET", "proxies/node-b/delay") => StubHttpHandler.Json("{\"delay\":40}"),
                ("PUT", "proxies/GLOBAL") => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        var selected = await controller.SelectFastestNodeAsync("PROXY");

        Assert.Equal("node-b", selected);
        Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Put && r.Path == "proxies/GLOBAL");
    }

    [Fact]
    public async Task SelectNode_RetriesActualGroup_WhenConfiguredGroupReturns404()
    {
        var handler = new StubHttpHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            return (request.Method.Method, path) switch
            {
                ("PUT", "proxies/PROXY") => new HttpResponseMessage(HttpStatusCode.NotFound),
                ("PUT", "proxies/GLOBAL") => new HttpResponseMessage(HttpStatusCode.NoContent),
                ("GET", "proxies") => StubHttpHandler.Json(GlobalProxiesJson),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        var controller = new ClashVpnController(http, "PROXY");

        await controller.SelectNodeAsync("PROXY", "node-a");

        Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Put && r.Path == "proxies/GLOBAL");
    }

    [Fact]
    public async Task FlClashManageTun_EnablesTunAndKeepsMixedPort()
    {
        var handler = new StubHttpHandler((request, _) =>
            (request.Method.Method, request.RequestUri!.AbsolutePath.TrimStart('/')) switch
            {
                ("PATCH", "configs") => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });

        var http = new HttpClient(handler) { BaseAddress = new Uri("http://clash.local/") };
        bool? proxyEnabled = null;
        var controller = new ClashVpnController(
            http, "PROXY", null, "FlClash", manageTun: true, mixedPort: 7890,
            systemProxySetter: (enabled, _) => proxyEnabled = enabled);

        await controller.SetEnabledAsync(true);

        var patch = Assert.Single(handler.Requests.Where(r =>
            r.Method == HttpMethod.Patch && r.Path == "configs"));
        Assert.Contains("\"enable\":true", patch.Body);
        Assert.Contains("\"auto-route\":true", patch.Body);
        Assert.Contains("\"mixed-port\":7890", patch.Body);
        Assert.False(proxyEnabled);
    }

    [Fact]
    public async Task SetEnabled_WritesDirectMode()
    {
        var (controller, handler) = Create();

        await controller.SetEnabledAsync(false);

        var patch = Assert.Single(handler.Requests.Where(r =>
            r.Method == HttpMethod.Patch && r.Path == "configs"));
        Assert.Contains("\"mode\":\"direct\"", patch.Body);
    }

    [Fact]
    public async Task GetStatus_ReturnsCurrentNodeAndMode()
    {
        var (controller, _) = Create();

        var status = await controller.GetStatusAsync();

        Assert.NotNull(status);
        Assert.Equal("PROXY", status!.Group);
        Assert.Equal("node-a", status.Node);
        Assert.Equal("rule", status.Mode);
    }

    [Fact]
    public async Task Secret_IsSentAsBearerToken()
    {
        System.Net.Http.Headers.AuthenticationHeaderValue? captured = null;
        var handler = new StubHttpHandler((request, _) =>
        {
            captured = request.Headers.Authorization;
            return StubHttpHandler.Json(ProxiesJson);
        });

        var http = ClashVpnController.CreateHttpClient("http://clash.local", "s3cret", handler);
        var controller = new ClashVpnController(http);
        await controller.ListNodesAsync();

        Assert.NotNull(captured);
        Assert.Equal("Bearer", captured!.Scheme);
        Assert.Equal("s3cret", captured.Parameter);
    }
}
