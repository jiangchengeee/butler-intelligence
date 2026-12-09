using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Butler.Server;

/// <summary>为桌面端内嵌一个只监听本机回环地址的 Kestrel 服务。</summary>
public static class ButlerApiHost
{
    public static WebApplication Create(ButlerServices services, string url)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(url);

        var app = builder.Build();
        ButlerApiEndpoints.Map(app, services);
        return app;
    }
}
