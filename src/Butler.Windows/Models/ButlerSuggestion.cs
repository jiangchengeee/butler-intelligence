using Butler.Core.Models;
using Butler.Core.Policy;

namespace Butler.Windows.Models;

public enum ButlerSuggestionKind
{
    Prediction,
    Proactive,
    Resource,
    SwitchState,
    AddState,
    LearningHint,
    LearningQuiz,
    QuizExplain,
    Resume
}

/// <summary>悬浮窗里呈现的一条建议；Action 为空时由 Kind/Payload 决定点击行为。</summary>
public sealed record ButlerSuggestion(
    ButlerSuggestionKind Kind,
    string Title,
    string Description,
    ButlerAction? Action,
    double Confidence,
    RiskLevel Risk = RiskLevel.Medium,
    string? Payload = null,
    string? Key = null);
