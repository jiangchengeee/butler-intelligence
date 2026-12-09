using Butler.Core.Models;

namespace Butler.Core.Predictors;

/// <summary>基于 n-gram/Markov 的下一步预测器，先用最简单的可解释方案。</summary>
public sealed class NGramPredictor
{
    private readonly int _contextLength;
    private readonly Dictionary<string, Dictionary<string, int>> _transitions = new();
    private readonly Dictionary<string, int> _totals = new();

    public NGramPredictor(int contextLength)
    {
        if (contextLength < 1)
            throw new ArgumentOutOfRangeException(nameof(contextLength));
        _contextLength = contextLength;
    }

    public void Train(IEnumerable<string> symbols)
    {
        var list = symbols as IReadOnlyList<string> ?? symbols.ToList();
        for (var i = _contextLength; i < list.Count; i++)
        {
            var context = string.Join('\u0001', list.Skip(i - _contextLength).Take(_contextLength));
            var next = list[i];

            if (!_transitions.TryGetValue(context, out var counter))
            {
                counter = new Dictionary<string, int>();
                _transitions[context] = counter;
            }

            counter[next] = counter.GetValueOrDefault(next) + 1;
            _totals[context] = _totals.GetValueOrDefault(context) + 1;
        }
    }

    public Prediction? Predict(IReadOnlyList<string> recent)
    {
        if (recent.Count < _contextLength)
            return null;

        var context = string.Join('\u0001', recent.TakeLast(_contextLength));
        if (!_transitions.TryGetValue(context, out var counter) || counter.Count == 0)
            return null;

        var (next, count) = counter.OrderByDescending(kv => kv.Value).First();
        return new Prediction(next, (double)count / _totals[context], count);
    }
}
