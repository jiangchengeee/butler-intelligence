using Butler.Core.Policy;

namespace Butler.Core.Models;

/// <summary>主动建议：用户从未用过或不知情、但值得尝试的选项。</summary>
public sealed record ProactiveSuggestion(
    string Title,
    string Description,
    ButlerAction? Action,
    double Confidence,
    RiskLevel Risk = RiskLevel.Medium);
