using Butler.Core.Abstractions;
using Butler.Core.Infrastructure;

namespace Butler.Server;

/// <summary>
/// 后端服务容器：SQLite 事件库 + LLM 多级链 + 游戏感知路由。
/// 同一个实例既供 HTTP API 使用，也可被桌面端直接调用，避免两套数据。
/// </summary>
public sealed class ButlerServices : IDisposable
{
    private readonly SqliteEventStore _store;
    private readonly OllamaLLMProvider? _ollama;
    private readonly DeepSeekLLMProvider? _deepseek;

    public ButlerServices(
        SqliteEventStore store,
        OllamaLLMProvider? ollama,
        DeepSeekLLMProvider? deepseek,
        GamingAwareLLMProvider llm)
    {
        _store = store;
        _ollama = ollama;
        _deepseek = deepseek;
        Llm = llm;
    }

    public SqliteEventStore Store => _store;

    public OllamaLLMProvider? Ollama => _ollama;

    /// <summary>强模型（DeepSeek），本地模型结果不可用时用于兜底重试。</summary>
    public DeepSeekLLMProvider? DeepSeek => _deepseek;

    public GamingAwareLLMProvider Llm { get; }

    /// <summary>本地模型是否可用（配置开启且能连上 Ollama 时才会真正返回内容）。</summary>
    public bool LocalModelEnabled => _ollama is not null;

    public static ButlerServices Create(ButlerBackendOptions options)
    {
        var store = new SqliteEventStore($"Data Source={options.DbPath}");

        OllamaLLMProvider? ollama = null;
        if (options.OllamaEnabled)
        {
            ollama = OllamaLLMProvider.Create(
                options.OllamaBaseUrl,
                options.OllamaModel,
                options.OllamaKeepAlive);
        }

        DeepSeekLLMProvider? deepseek = null;
        if (!string.IsNullOrWhiteSpace(options.DeepSeekApiKey))
            deepseek = DeepSeekLLMProvider.Create(options.DeepSeekApiKey);

        var nullProvider = new NullLLMProvider();

        var localChain = new FallbackLLMProvider(
            new ILLMProvider?[] { ollama, deepseek, nullProvider }
                .Where(p => p is not null)
                .Cast<ILLMProvider>()
                .ToArray());
        var apiChain = new FallbackLLMProvider(
            new ILLMProvider?[] { deepseek, nullProvider }
                .Where(p => p is not null)
                .Cast<ILLMProvider>()
                .ToArray());

        var gamingAware = new GamingAwareLLMProvider(localChain, apiChain, ollama);
        return new ButlerServices(store, ollama, deepseek, gamingAware);
    }

    public void Dispose()
    {
        _store.Dispose();
        _ollama?.Dispose();
    }
}
