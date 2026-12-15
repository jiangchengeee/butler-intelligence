using System.Text.RegularExpressions;

namespace Butler.Windows.Services;

/// <summary>
/// 题目审核：入库/出题前过滤“关于资料/本书/阅读方式/目录/购买”的元问题，
/// 以及结构不完整、明显重复的题，避免把营销页/目录页生成的水题问给用户。
/// </summary>
public static class QuizReviewService
{
    private static readonly string[] MetaMarkers =
    {
        "资料中", "资料里", "本资料", "本书", "书中", "本文", "文章", "该视频", "视频中",
        "阅读方式", "阅读顺序", "阅读建议", "怎么阅读", "如何阅读", "阅读本书",
        "章节", "目录", "作者", "训练营", "课程介绍", "报名", "购买", "扫码", "公众号",
        "版权", "网站", "链接", "课件", "ppt", "配套", "面试题中",
        "课程时", "观看", "哪门课", "播放器", "标签页", "刷新页面", "界面操作",
        "内容特点", "基础篇", "扩展篇", "面试篇", "教科书", "说人话", "零基础",
        "初学者", "只包含", "仅适合", "知识体系", "完全没必要", "覆盖大量面试"
    };

    private static readonly Regex BookTitle = new("《[^》]+》");

    private static readonly Regex TooGeneric = new(
        "以下(哪个|哪项|何种)说法(是)?正确|下列说法(是)?正确|哪个是正确",
        RegexOptions.IgnoreCase);

    public static bool IsAcceptable(KnowledgeQuestion question)
    {
        if (string.IsNullOrWhiteSpace(question.Question))
            return false;

        var q = question.Question.Trim();
        if (q.Length < 8 || q.Length > 300)
            return false;

        if (question.Options.Count < 2 || question.AnswerIndex is null)
            return false;

        var text = q + " " + string.Join(" ", question.Options) + " " + question.Explanation;
        if (MetaMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return false;

        // 问“某本书/某篇文章”的题基本都是资料元问题。
        if (BookTitle.IsMatch(text))
            return false;

        // 全是“以下哪个正确”且没有任何学科信息，容易是水题。
        if (TooGeneric.IsMatch(q) && q.Length < 20)
            return false;

        return true;
    }

    public static bool IsAcceptable(IEnumerable<KnowledgeQuestion> questions) =>
        questions.Any(IsAcceptable);
}
