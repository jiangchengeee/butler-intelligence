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

    private readonly ILLMProvider _llm;
    private readonly IAppLog _log;
    private readonly object _gate = new();
    private readonly List<KnowledgeSource> _sources = new();
    private readonly string _path;

    public QuizKnowledgeService(ILLMProvider llm, IAppLog log, string? path = null)
    {
        _llm = llm;
        _log = log;
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Butler", "knowledge.json");
        Load();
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

    public KnowledgeQuestion? RandomQuestion()
    {
        lock (_gate)
        {
            var all = _sources.SelectMany(s => s.Questions).ToList();
            return all.Count == 0 ? null : all[Random.Shared.Next(all.Count)];
        }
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
            "每题 4 个选项、答案唯一、answerIndex 是 0-3；解析要说明为什么。";

        var user = $"资料标题：{title}\n请出 {count} 道题，覆盖资料里的核心知识点。\n\n资料正文：\n"
                   + content[..Math.Min(content.Length, MaxContentChars)];

        string? raw;
        try
        {
            raw = await _llm.CompleteAsync(system, user, ct);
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

                result.Add(new KnowledgeQuestion(question.Trim(), options, answer, explanation));
                if (result.Count >= count)
                    break;
            }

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

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            var sources = JsonSerializer.Deserialize<List<KnowledgeSource>>(File.ReadAllText(_path));
            if (sources is not null)
                _sources.AddRange(sources.Where(s => s.Questions.Count > 0));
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
}
