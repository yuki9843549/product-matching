namespace ProductMatcher.Core;

/// <summary>
/// 文字の近さを0～1で表す（文字2-gramのTF-IDF。baseline.py の TextSimilarity と同じ）。
/// 珍しい文字が一致するほど、点数が高くなる。
/// </summary>
public sealed class TextSimilarity
{
    private readonly Dictionary<string, double> _weights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(int Index, double Value)>> _index =
        new(StringComparer.Ordinal);
    private readonly double _unknownWeight;
    private readonly int _count;

    public TextSimilarity(IReadOnlyList<string> texts)
    {
        _count = texts.Count;
        var grams = texts.Select(CountGrams).ToList();
        foreach (var group in grams.SelectMany(g => g.Keys).GroupBy(g => g, StringComparer.Ordinal))
        {
            _weights[group.Key] = Math.Log((double)_count / group.Count()) + 1;
        }
        _unknownWeight = Math.Log(_count) + 1;

        for (var i = 0; i < grams.Count; i++)
        {
            foreach (var (gram, value) in ToVector(grams[i]))
            {
                if (!_index.TryGetValue(gram, out var list))
                {
                    _index[gram] = list = [];
                }
                list.Add((i, value));
            }
        }
    }

    /// <summary>全商品との近さを、商品と同じ順番で返す。</summary>
    public double[] GetScores(string text)
    {
        var scores = new double[_count];
        foreach (var (gram, value) in ToVector(CountGrams(text)))
        {
            if (_index.TryGetValue(gram, out var list))
            {
                foreach (var (index, productValue) in list)
                {
                    scores[index] += value * productValue;
                }
            }
        }
        return scores;
    }

    private static Dictionary<string, int> CountGrams(string text)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in TextNormalizer.SplitWords(text.Replace("-", "")))
        {
            for (var i = 0; i < word.Length; i++)
            {
                Add(word.Substring(i, 1));
                if (i + 1 < word.Length)
                {
                    Add(word.Substring(i, 2));
                }
            }
        }
        return counts;

        void Add(string gram) => counts[gram] = counts.GetValueOrDefault(gram) + 1;
    }

    private Dictionary<string, double> ToVector(Dictionary<string, int> counts)
    {
        var values = counts.ToDictionary(
            c => c.Key, c => c.Value * _weights.GetValueOrDefault(c.Key, _unknownWeight),
            StringComparer.Ordinal);
        var length = Math.Sqrt(values.Values.Sum(v => v * v));
        return length == 0
            ? values
            : values.ToDictionary(v => v.Key, v => v.Value / length, StringComparer.Ordinal);
    }
}
