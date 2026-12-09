using Butler.Core.Predictors;
using Xunit;

namespace Butler.Core.Tests;

public class NGramPredictorTests
{
    [Fact]
    public void Predicts_MostFrequentNext()
    {
        var predictor = new NGramPredictor(1);
        predictor.Train(new[] { "A", "B", "A", "B", "A", "C" });

        var result = predictor.Predict(new[] { "A" });

        Assert.NotNull(result);
        Assert.Equal("B", result!.Next);
        Assert.Equal(2.0 / 3.0, result.Probability, 6);
        Assert.Equal(2, result.EvidenceCount);
    }

    [Fact]
    public void ReturnsNull_WhenContextUnknown()
    {
        var predictor = new NGramPredictor(1);
        predictor.Train(new[] { "A", "B" });

        Assert.Null(predictor.Predict(new[] { "C" }));
    }

    [Fact]
    public void ReturnsNull_WhenNotEnoughContext()
    {
        var predictor = new NGramPredictor(2);

        Assert.Null(predictor.Predict(new[] { "A" }));
    }
}
