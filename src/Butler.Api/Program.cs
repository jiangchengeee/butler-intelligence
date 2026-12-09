using Butler.Server;

var builder = WebApplication.CreateBuilder(args);

var options = new ButlerBackendOptions(
    DbPath: builder.Configuration["DbPath"] ?? "butler.db",
    OllamaEnabled: builder.Configuration["Ollama:Enabled"] != "false",
    OllamaBaseUrl: builder.Configuration["Ollama:BaseUrl"] ?? "http://localhost:11434",
    OllamaModel: builder.Configuration["Ollama:Model"] ?? "qwen2.5:3b",
    OllamaKeepAlive: builder.Configuration["Ollama:KeepAlive"] ?? "5m",
    DeepSeekApiKey: builder.Configuration["DeepSeek:ApiKey"]
        ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY"));

using var services = ButlerServices.Create(options);

var app = builder.Build();
ButlerApiEndpoints.Map(app, services);
app.Run();
