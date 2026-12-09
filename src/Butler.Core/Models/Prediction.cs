namespace Butler.Core.Models;

/// <summary>下一步预测结果。</summary>
public sealed record Prediction(string Next, double Probability, int EvidenceCount);
