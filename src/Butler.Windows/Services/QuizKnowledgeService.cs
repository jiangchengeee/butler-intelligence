using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Butler.Core.Abstractions;
using Butler.Windows.Infrastructure;

namespace Butler.Windows.Services;

public sealed record KnowledgeQuestion(
    string Question,
    IReadOnlyList<string> Options,
    int? AnswerIndex,
    string? Explanation);

public sealed record KnowledgeSource(
    string Url,
    string Title,
    DateTimeOffset FetchedAt,
    IReadOnlyList<KnowledgeQuestion> Questions);

/// <summary>从用户给出的网页里提取正文，让模型生成选择题，存到本地题库。</summary>
public sealed class QuizKnowledgeService
{
    private const int MaxContentChars = 8000;
    private const int MaxHtmlBytes = 4 * 1024 * 1024;

    /// <summary>同一道题多少小时内不再重复出现（默认 24 小时）。</summary>
    public int CooldownHours { get; set; } = 24;

    private readonly ILLMProvider _llm;
    private readonly ILLMProvider? _fallbackLlm;
    private readonly IAppLog _log;
    private readonly object _gate = new();
    private readonly List<KnowledgeSource> _sources = new();
    private readonly Dictionary<string, QuestionStat> _stats = new();
    private readonly string _path;
    private readonly string _statsPath;

    public QuizKnowledgeService(ILLMProvider llm, IAppLog log, string? path = null, ILLMProvider? fallback = null)
    {
        _llm = llm;
        _fallbackLlm = fallback;
        _log = log;
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Butler", "knowledge.json");
        _statsPath = Path.Combine(Path.GetDirectoryName(_path)!, "quiz-stats.json");
        Load();
        LoadStats();
    }

    public IReadOnlyList<KnowledgeSource> Sources
    {
        get { lock (_gate) return _sources.ToList(); }
    }

    public int QuestionCount
    {
        get { lock (_gate) return _sources.Sum(s => s.Questions.Count); }
    }

    public string Summary()
    {
        lock (_gate)
        {
            if (_sources.Count == 0)
                return "题库还是空的。可以对我说「出题 <网址>」，例如「出题 https://xiaolincoding.com/interview/cpp.html」。";

            var lines = new List<string> { $"题库共 {_sources.Count} 个来源、{QuestionCount} 道题：" };
            foreach (var source in _sources.Take(10))
                lines.Add($"• {source.Title}（{source.Questions.Count} 题）");
            lines.Add("说「随机出题」抽一道。");
            return string.Join(Environment.NewLine, lines);
        }
    }

    private readonly Dictionary<string, (DateTimeOffset At, KnowledgeQuestion? Question)> _matchCache = new();

    /// <summary>关键词快速匹配；认不出主题时再让模型判断题库来源是否相关。</summary>
    public async Task<KnowledgeQuestion?> PickForContextAsync(
        string? contextTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(contextTitle))
            return null;

        var fast = PickForContext(contextTitle);
        if (fast is not null)
            return fast;

        var key = contextTitle.Trim();
        lock (_gate)
        {
            if (_matchCache.TryGetValue(key, out var cached)
                && DateTimeOffset.UtcNow - cached.At < TimeSpan.FromMinutes(10))
                return cached.Question;
        }

        KnowledgeQuestion? picked = null;
        var sources = Sources;
        if (sources.Count > 0)
        {
            try
            {
                var titles = string.Join(
                    "\n", sources.Select((s, i) => $"{i}. {s.Title}"));
                const string system =
                    "你是学习助手。根据当前学习窗口标题，判断题库里的哪些来源与当前学习内容相关。" +
                    "只输出 JSON：{\"sourceIndex\": 0}（下标从 0 开始）；如果都不相关，输出 {\"sourceIndex\": null}。" +
                    "宁可不匹配，也不要猜：不确定时一律输出 null。";
                var user = $"当前学习窗口：{key}\n题库来源：\n{titles}";

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var raw = await _llm.CompleteAsync(system, user, timeout.Token);
                var index = ParseSourceIndex(raw);
                if (index is >= 0 && index < sources.Count)
                {
                    var pool = sources[index.Value].Questions.ToList();
                    var subtopics = SubtopicsFor(key);
                    if (subtopics.Count > 0)
                    {
                        pool = pool.Where(q => ContainsSubtopic(q, subtopics)).ToList();
                    }

                    if (pool.Count > 0)
                    {
                        lock (_gate)
                            picked = PickFrom(pool);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"模型匹配题库主题失败：{ex.Message}");
            }
        }

        lock (_gate)
            _matchCache[key] = (DateTimeOffset.UtcNow, picked);

        return picked;
    }

    private static int? ParseSourceIndex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var text = raw.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
            text = Regex.Replace(text, "^```[a-zA-Z]*\\s*|```$", string.Empty).Trim();

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("sourceIndex", out var value))
            {
                if (value.ValueKind == JsonValueKind.Null)
                    return null;
                if (value.TryGetInt32(out var index))
                    return index;
            }
        }
        catch
        {
            // 模型没按 JSON 返回就当中立处理。
        }

        return null;
    }

    private KnowledgeQuestion? PickFrom(List<KnowledgeQuestion> questions)
    {
        var now = DateTimeOffset.UtcNow;
        var cooldown = TimeSpan.FromHours(Math.Max(1, CooldownHours));

        // 同一道题可能在多个来源里出现：按归一化题干去重，避免换个来源又问一遍。
        var distinct = questions
            .GroupBy(Key)
            .Select(g => g.First())
            .ToList();

        // 冷却期内问过的题一律不再出（包括答错的题），避免同一道题反复出现。
        var available = distinct
            .Where(q => !_stats.TryGetValue(Key(q), out var stat) || now - stat.LastAsked >= cooldown)
            .ToList();
        if (available.Count == 0)
            return null;

        // 1. 答错过的优先（但仍受冷却期限制）。
        var wrong = available
            .Where(q => _stats.TryGetValue(Key(q), out var stat) && stat.Wrong > 0)
            .OrderBy(q => _stats[Key(q)].LastAsked)
            .ToList();
        if (wrong.Count > 0)
            return wrong[0];

        // 2. 没问过的题。
        var fresh = available.Where(q => !_stats.ContainsKey(Key(q))).ToList();
        if (fresh.Count > 0)
            return fresh[Random.Shared.Next(fresh.Count)];

        // 3. 都问过且已过冷却期：选最久没问的。
        return available.OrderBy(q => _stats[Key(q)].LastAsked).First();
    }

    public KnowledgeQuestion? RandomQuestion()
    {
        lock (_gate)
        {
            var all = _sources.SelectMany(s => s.Questions).ToList();
            return all.Count == 0 ? null : all[Random.Shared.Next(all.Count)];
        }
    }

    private static readonly string[] TopicKeywords =
    {
        "C++", "C#", "Rust", "Java", "Golang", "Go语言", "Python", "JavaScript", "TypeScript",
        "React", "Vue", "MySQL", "Redis", "数据库", "SQL", "PostgreSQL", "Oracle", "MongoDB",
        "网络", "HTTP", "HTTPS", "SSL", "TLS", "TCP", "UDP", "socket", "epoll", "协议",
        "操作系统", "Linux", "Ubuntu", "WSL", "Shell", "多线程", "线程", "并发", "进程",
        "内存", "死锁", "文件", "锁", "链表", "队列", "栈", "排序", "哈希", "面向对象",
        "继承", "多态", "模板", "STL", "指针", "引用", "缓存", "消息队列", "分布式",
        "微服务", "容器", "Docker", "Kubernetes", "Git", "Agent", "RAG", "LLM", "大模型",
        "算法", "数据结构", "测试", "前端"
    };

    private static readonly string[] MetaMarkers =
    {
        "浏览器", "播放器", "标签页", "刷新页面", "视频画面", "关闭浏览器", "页面中的",
        "界面操作", "键盘任意键", "凭视频画面"
    };

    private static readonly Dictionary<string, string[]> TopicFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["数据库"] = new[] { "MySQL", "Redis", "SQL", "PostgreSQL", "Oracle", "MongoDB", "数据库" },
        ["MySQL"] = new[] { "MySQL", "数据库", "SQL" },
        ["网络"] = new[] { "网络", "HTTP", "TCP", "UDP", "IP" },
        ["操作系统"] = new[] { "操作系统", "Linux", "进程", "内存" },
        ["算法"] = new[] { "算法", "数据结构", "LeetCode" }
    };

    private static IEnumerable<string> ExpandTopics(IEnumerable<string> topics) =>
        topics.SelectMany(t => TopicFamilies.TryGetValue(t, out var family) ? family : new[] { t })
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>是不是“关于播放器/浏览器操作”的水题，而不是课程知识点。</summary>
    public static bool IsMetaQuestion(string text) =>
        MetaMarkers.Any(m => text.Contains(m, StringComparison.Ordinal));

    /// <summary>标题里有没有可识别的学科关键词。</summary>
    public static bool HasKnownTopic(string? title) =>
        !string.IsNullOrWhiteSpace(title)
        && TopicKeywords.Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>当前标题命中的学科签名（用于判断学习主题是否切换）。</summary>
    public static string TopicSignature(string? title) =>
        string.IsNullOrWhiteSpace(title)
            ? string.Empty
            : string.Join("|", TopicKeywords
                .Where(t => title.Contains(t, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t, StringComparer.Ordinal));

    private static readonly string[] Subtopics =
    {
        "多态", "继承", "析构", "构造", "虚函数", "纯虚", "模板", "STL", "智能指针",
        "指针", "引用", "重载", "运算符", "友元", "命名空间", "拷贝", "移动", "异常",
        "索引", "事务", "MVCC", "存储引擎", "B+树", "优化", "锁", "日志",
        "持久化", "缓存", "集群", "主从", "哨兵", "淘汰",
        "握手", "挥手", "TCP", "HTTP", "HTTPS", "UDP", "DNS", "拥塞",
        "进程", "线程", "调度", "文件系统", "死锁", "分页",
        "排序", "二分", "动态规划", "链表", "哈希"
    };

    private static List<string> SubtopicsFor(string? contextTitle) =>
        Subtopics
            .Where(t => !string.IsNullOrWhiteSpace(contextTitle)
                        && contextTitle.Contains(t, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static bool ContainsSubtopic(KnowledgeQuestion question, IReadOnlyList<string> subtopics)
    {
        var text = question.Question + " "
                   + string.Join(" ", question.Options) + " "
                   + question.Explanation;
        return subtopics.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>按当前学习内容的主题挑题：优先错过的、再优先没问过的，并避开 12 小时内刚问过的。</summary>
    public KnowledgeQuestion? PickForContext(string? contextTitle)
    {
        lock (_gate)
        {
            var all = _sources.SelectMany(s => s.Questions.Select(q => (Source: s, Question: q))).ToList();
            if (all.Count == 0)
                return null;

            var contextTopics = TopicKeywords
                .Where(t => !string.IsNullOrWhiteSpace(contextTitle)
                            && contextTitle.Contains(t, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // 认不出当前学习主题（标题里没有关键词）就不自动出题，
            // 宁可不出，也不要拿 C++ 的题去问正在看数据库课的人。
            if (contextTopics.Count == 0)
                return null;

            var expandedTopics = ExpandTopics(contextTopics).ToList();
            var matched = all
                .Where(x => expandedTopics.Any(t =>
                    x.Source.Title.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (matched.Count == 0)
                return null;

            all = matched;

            var questions = all.Select(x => x.Question).ToList();
            var subtopics = SubtopicsFor(contextTitle);
            if (subtopics.Count > 0)
            {
                // 正在学「多态」就不要拿「值传递/指针」的题凑数；
                // 题库里没有对应小节就返回 null，让上层按标题现场生成。
                questions = questions.Where(q => ContainsSubtopic(q, subtopics)).ToList();
                if (questions.Count == 0)
                    return null;
            }

            return PickFrom(questions);
        }
    }

    public void RecordResult(KnowledgeQuestion question, bool correct)
    {
        lock (_gate)
        {
            var key = Key(question);
            _stats.TryGetValue(key, out var stat);
            stat ??= new QuestionStat();
            stat.Asked++;
            if (correct)
            {
                stat.Correct++;
                stat.Wrong = 0; // 答对即视为掌握，不再优先重问
            }
            else
            {
                stat.Wrong++;
            }
            stat.LastAsked = DateTimeOffset.UtcNow;
            _stats[key] = stat;
            SaveStats();
        }
    }

    private static string Key(KnowledgeQuestion question) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(NormalizeQuestion(question.Question))))[..16];

    private static string NormalizeQuestion(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch))
                continue;
            builder.Append(ch);
        }

        return builder.ToString();
    }

    public sealed class QuestionStat
    {
        public int Asked { get; set; }
        public int Correct { get; set; }
        public int Wrong { get; set; }
        public DateTimeOffset LastAsked { get; set; }
    }

    /// <summary>抓取一个站点的若干文章页，批量生成题目并存本地（个人学习用途，限制页数）。</summary>
    public async Task<(int Pages, int Questions, string Message)> ImportSiteAsync(
        string url, int maxPages, Action<string>? progress, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var root)
            || (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps))
            return (0, 0, "网址不合法，只支持 http/https。");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124 Safari/537.36");

        try
        {
            var robots = await http.GetStringAsync(new Uri(root, "/robots.txt"), ct);
            if (robots.Contains("Disallow: /", StringComparison.OrdinalIgnoreCase))
                return (0, 0, "这个站的 robots.txt 禁止抓取，我尊重站点设置，不做本地化。");
        }
        catch
        {
            // robots.txt 不存在或拿不到，按允许处理。
        }

        progress?.Invoke($"正在读取 {root.Host} 的页面列表…");
        var home = await FetchPageAsync(http, root, ct);
        if (home is null)
            return (0, 0, "首页抓取失败，检查网址或稍后再试。");

        var links = ExtractLinks(home.Value.Html, root)
            .Where(u => IsProbablyArticle(u))
            .DistinctBy(u => u.ToString(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(u => ScoreLink(u))
            .Take(Math.Clamp(maxPages, 1, 20))
            .ToList();

        if (links.Count == 0)
            return (0, 0, "没在首页找到可抓取的文章链接。");

        var provider = _fallbackLlm ?? _llm;
        var pages = 0;
        var total = 0;
        foreach (var link in links)
        {
            ct.ThrowIfCancellationRequested();

            // 目录页/介绍页/宣传页不出题（首页、xx/ 这类 section index）。
            var linkPath = link.AbsolutePath;
            if (linkPath == "/" || linkPath.EndsWith("/", StringComparison.Ordinal))
                continue;

            progress?.Invoke($"({pages + 1}/{links.Count}) 抓取 {link.Host}{link.AbsolutePath}…");

            var page = await FetchPageAsync(http, link, ct);
            if (page is null || page.Value.Text.Length < 300)
                continue;

            var system =
                "你是出题助手。根据给定的学习资料，出中文选择题。" +
                "只输出 json 数组，格式：" +
                "[{\"question\":\"题干\",\"options\":[\"A选项\",\"B选项\",\"C选项\",\"D选项\"]," +
                "\"answerIndex\":0,\"explanation\":\"解析\"}]。" +
                "每题 4 个选项、答案唯一；不要出浏览器/播放器/界面操作类题目；" +
                "不要出关于资料/书本/目录/章节/课程宣传/阅读方式的问题；" +
                "如果正文只是介绍、目录、广告或课程宣传，直接输出 []。";
            var user = $"资料标题：{page.Value.Title}\n请出 3 道题，覆盖核心知识点。\n\n资料正文：\n"
                       + page.Value.Text[..Math.Min(page.Value.Text.Length, MaxContentChars)];

            var questions = await TryGenerateAsync(provider, system, user, 3, ct);
            if (questions.Count == 0)
                continue;

            lock (_gate)
            {
                _sources.RemoveAll(s => string.Equals(s.Url, link.ToString(), StringComparison.OrdinalIgnoreCase));
                _sources.Add(new KnowledgeSource(link.ToString(), page.Value.Title,
                    DateTimeOffset.Now, questions));
                _sources.Sort((a, b) => b.FetchedAt.CompareTo(a.FetchedAt));
                Save();
            }

            pages++;
            total += questions.Count;
            await Task.Delay(300, ct);

            if (total >= 60)
                break;
        }

        return pages == 0
            ? (0, 0, "没有成功生成题目，换一个站点或稍后再试。")
            : (pages, total, $"本地化完成：{pages} 个页面，生成 {total} 道题，已存入本地题库。");
    }

    private async Task<(string Title, string Text, string Html)?> FetchPageAsync(
        HttpClient http, Uri uri, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > MaxHtmlBytes)
                return null;

            var html = Encoding.UTF8.GetString(bytes);
            return (ExtractTitle(html, uri), ExtractText(html), html);
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<Uri> ExtractLinks(string html, Uri baseUri)
    {
        var host = baseUri.Host;
        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(
                     html, "href\\s*=\\s*[\"']([^\"'#]+)[\"']", RegexOptions.IgnoreCase))
        {
            var raw = match.Groups[1].Value.Trim();
            if (raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!Uri.TryCreate(baseUri, raw, out var absolute))
                continue;

            if (!string.Equals(absolute.Host, host, StringComparison.OrdinalIgnoreCase))
                continue;

            yield return absolute;
        }
    }

    private static bool IsProbablyArticle(Uri uri)
    {
        var path = uri.AbsolutePath.ToLowerInvariant();
        if (path is "/" or "")
            return true; // 首页也可能有内容

        string[] bad = { ".pdf", ".zip", ".exe", ".png", ".jpg", ".jpeg", ".gif", ".svg",
                         ".css", ".js", ".xml", "login", "logout", "account", "signup",
                         "project", "other", "salary", "reader_nb", "cs_learn" };
        if (bad.Any(b => path.Contains(b, StringComparison.OrdinalIgnoreCase)))
            return false;

        return true;
    }

    private static int ScoreLink(Uri uri)
    {
        var path = uri.AbsolutePath.ToLowerInvariant();
        var score = 0;
        foreach (var keyword in new[] { "interview", "mysql", "redis", "network", "os", "cpp",
                                        "java", "python", "agent", "rag", "algorithm" })
        {
            if (path.Contains(keyword, StringComparison.Ordinal))
                score += 10;
        }

        return score;
    }

    /// <summary>抓取一个网址、生成题目并入库；同一网址重复导入会覆盖旧题。</summary>
    public async Task<(int Added, string Title, string Message)> ImportAsync(
        string url, int count, Action<string>? progress, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return (0, string.Empty, "网址不合法，只支持 http/https。");

        progress?.Invoke($"正在抓取 {uri.Host} 的页面…");
        string html;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124 Safari/537.36");
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return (0, string.Empty, $"抓取失败：HTTP {(int)response.StatusCode}");

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > MaxHtmlBytes)
                return (0, string.Empty, "页面太大（>4MB），换一个具体文章页试试。");

            html = Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            _log.Warn($"抓取题库页面失败：{ex.Message}");
            return (0, string.Empty, $"抓取失败：{ex.Message}");
        }

        var title = ExtractTitle(html, uri);
        var text = ExtractText(html);
        if (text.Length < 300)
            return (0, title, "页面正文太少（可能是纯目录页或需要登录），换一个具体文章页。");

        progress?.Invoke($"已抓到《{title}》，正在让模型出 {count} 道题（可能要几十秒）…");
        var questions = await GenerateQuestionsAsync(title, text, count, ct);
        if (questions.Count == 0)
            return (0, title, "模型没有生成有效题目，稍后重试或换一页。");

        lock (_gate)
        {
            _sources.RemoveAll(s => string.Equals(s.Url, uri.ToString(), StringComparison.OrdinalIgnoreCase));
            _sources.Add(new KnowledgeSource(uri.ToString(), title, DateTimeOffset.Now, questions));
            _sources.Sort((a, b) => b.FetchedAt.CompareTo(a.FetchedAt));
            Save();
        }

        return (questions.Count, title, $"已从《{title}》导入 {questions.Count} 道题。");
    }

    private async Task<List<KnowledgeQuestion>> GenerateQuestionsAsync(
        string title, string content, int count, CancellationToken ct)
    {
        const string system =
            "你是出题助手。根据给定的学习资料，出中文选择题，检验核心概念是否真的理解。" +
            "只输出 JSON 数组，不要 markdown 代码块，格式：" +
            "[{\"question\":\"题干\",\"options\":[\"A选项\",\"B选项\",\"C选项\",\"D选项\"]," +
            "\"answerIndex\":0,\"explanation\":\"解析\"}]。" +
            "每题 4 个选项、答案唯一、answerIndex 是 0-3；解析要说明为什么；" +
            "不要出关于资料/书本/目录/章节/课程宣传/阅读方式的问题；" +
            "如果正文只是介绍、目录、广告或课程宣传，直接输出 []。";

        var user = $"资料标题：{title}\n请出 {count} 道题，覆盖资料里的核心知识点。\n\n资料正文：\n"
                   + content[..Math.Min(content.Length, MaxContentChars)];

        var questions = await TryGenerateAsync(_llm, system, user, count, ct);
        if (questions.Count == 0 && _fallbackLlm is not null)
        {
            _log.Info("本地模型没生成有效题目，改用 DeepSeek 重试");
            questions = await TryGenerateAsync(_fallbackLlm, system, user, count, ct);
        }

        return questions;
    }

    /// <summary>用强模型（DeepSeek）对规则审核后的题目做一次语义复审，避免漏网的元问题。</summary>
    private async Task<List<KnowledgeQuestion>> ReviewWithModelAsync(
        List<KnowledgeQuestion> questions, CancellationToken ct)
    {
        if (_fallbackLlm is null || questions.Count == 0)
            return questions;

        try
        {
            var list = string.Join("\n", questions.Select((q, i) => $"[{i}] {q.Question}"));
            const string system =
                "你是题目审核员。判断每道题是否在考查技术知识点（编程、数据库、网络、操作系统、数据结构等），" +
                "而不是在问资料/书籍/课程介绍、阅读方式、目录章节安排、训练营报名。" +
                "只输出 json：{\"keepIndexes\":[0,2]}，列出应保留的题号；全部不合格输出 {\"keepIndexes\":[]}。";
            var raw = await _fallbackLlm.CompleteAsync(system, list, ct);
            if (string.IsNullOrWhiteSpace(raw))
                return questions;

            raw = raw.Trim();
            if (raw.StartsWith("```", StringComparison.Ordinal))
                raw = Regex.Replace(raw, "^```[a-zA-Z]*\\s*|```$", string.Empty).Trim();

            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("keepIndexes", out var array)
                || array.ValueKind != JsonValueKind.Array)
                return questions;

            var keep = new HashSet<int>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.TryGetInt32(out var index) && index >= 0 && index < questions.Count)
                    keep.Add(index);
            }

            return questions.Where((_, i) => keep.Contains(i)).ToList();
        }
        catch (Exception ex)
        {
            _log.Warn($"题目模型审核失败，保留原题：{ex.Message}");
            return questions;
        }
    }

    private async Task<List<KnowledgeQuestion>> TryGenerateAsync(
        ILLMProvider provider, string system, string user, int count, CancellationToken ct)
    {
        string? raw;
        try
        {
            raw = await provider.CompleteAsync(system, user, ct);
        }
        catch (Exception ex)
        {
            _log.Warn($"题库出题调用模型失败：{ex.Message}");
            return new List<KnowledgeQuestion>();
        }

        if (string.IsNullOrWhiteSpace(raw))
            return new List<KnowledgeQuestion>();

        raw = raw.Trim();
        if (raw.StartsWith("```", StringComparison.Ordinal))
            raw = Regex.Replace(raw, "^```[a-zA-Z]*\\s*|```$", string.Empty).Trim();

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var array = doc.RootElement;
            if (array.ValueKind == JsonValueKind.Object
                && array.TryGetProperty("questions", out var nested))
                array = nested;

            if (array.ValueKind != JsonValueKind.Array)
                return new List<KnowledgeQuestion>();

            var result = new List<KnowledgeQuestion>();
            foreach (var item in array.EnumerateArray())
            {
                if (!item.TryGetProperty("question", out var q) || q.GetString() is not { Length: > 0 } question)
                    continue;

                if (IsMetaQuestion(question))
                    continue;

                if (IsMojibake(question))
                    continue;

                var options = new List<string>();
                if (item.TryGetProperty("options", out var opt) && opt.ValueKind == JsonValueKind.Array)
                    options.AddRange(opt.EnumerateArray()
                        .Select(x => x.GetString())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Cast<string>());

                if (options.Count < 2)
                    continue;

                int? answer = null;
                if (item.TryGetProperty("answerIndex", out var a) && a.TryGetInt32(out var idx)
                    && idx >= 0 && idx < options.Count)
                    answer = idx;

                var explanation = item.TryGetProperty("explanation", out var e)
                    ? e.GetString()
                    : null;

                var reviewed = new KnowledgeQuestion(question.Trim(), options, answer, explanation);
                if (!QuizReviewService.IsAcceptable(reviewed))
                    continue;

                result.Add(reviewed);
                if (result.Count >= count)
                    break;
            }

            result = await ReviewWithModelAsync(result, ct);
            return result;
        }
        catch (Exception ex)
        {
            _log.Warn($"题库 JSON 解析失败：{ex.Message}");
            return new List<KnowledgeQuestion>();
        }
    }

    private static string ExtractTitle(string html, Uri uri)
    {
        var match = Regex.Match(html, "<title[^>]*>(.*?)</title>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var title = match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : string.Empty;
        return string.IsNullOrWhiteSpace(title) ? uri.Host : title;
    }

    private static string ExtractText(string html)
    {
        var body = Regex.Replace(html, "<script.*?</script>", " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        body = Regex.Replace(body, "<style.*?</style>", " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        body = Regex.Replace(body, "<nav.*?</nav>|<footer.*?</footer>|<!--.*?-->", " ",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        body = Regex.Replace(body, "<[^>]+>", " ");
        body = WebUtility.HtmlDecode(body);
        body = Regex.Replace(body, "\\s+", " ").Trim();
        return body;
    }

    private static bool IsMojibake(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var count = text.Count(c => c is >= '\u00C0' and <= '\u00FF');
        return count >= 3;
    }

    private static bool IsAcceptableQuestion(KnowledgeQuestion question) =>
        !IsMojibake(question.Question) && QuizReviewService.IsAcceptable(question);

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            var sources = JsonSerializer.Deserialize<List<KnowledgeSource>>(File.ReadAllText(_path));
            if (sources is not null)
            {
                var before = sources.Sum(s => s.Questions.Count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _sources.AddRange(sources
                    .Select(s => s with
                    {
                        Questions = s.Questions
                            .Where(IsAcceptableQuestion)
                            .Where(q => seen.Add(Key(q)))
                            .ToList()
                    })
                    .Where(s => s.Questions.Count > 0));

                var after = _sources.Sum(s => s.Questions.Count);
                if (after < before)
                    _log.Info($"题库审核：加载时过滤/去重掉 {before - after} 道不合格或重复题目。");

                if (after < before)
                    Save();
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"读取题库失败：{ex.Message}");
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_path, JsonSerializer.Serialize(_sources));
        }
        catch (Exception ex)
        {
            _log.Warn($"保存题库失败：{ex.Message}");
        }
    }

    private void LoadStats()
    {
        try
        {
            if (!File.Exists(_statsPath))
                return;

            var stats = JsonSerializer.Deserialize<Dictionary<string, QuestionStat>>(
                File.ReadAllText(_statsPath));
            if (stats is not null)
            {
                foreach (var (key, value) in stats)
                    _stats[key] = value;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"读取题目统计失败：{ex.Message}");
        }
    }

    private void SaveStats()
    {
        try
        {
            var dir = Path.GetDirectoryName(_statsPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_statsPath, JsonSerializer.Serialize(_stats));
        }
        catch (Exception ex)
        {
            _log.Warn($"保存题目统计失败：{ex.Message}");
        }
    }
}
