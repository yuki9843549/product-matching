using System.Text.RegularExpressions;

namespace ProductMatcher.Core;

/// <summary>
/// 枚数・サイズ・メーカー名などの仕様が食い違う商品を見つける（specs.py と同じ）。
/// </summary>
public sealed class SpecChecker
{
    // 上から順に調べ、見つけた部分は文章から消していく
    private static readonly (string Kind, Regex Pattern)[] Patterns =
    [
        ("寸法", new(@"([0-9]+)\s*[X*]\s*([0-9]+)\s*(?:MM)?")),
        ("とじ枚数", new(@"([0-9]+)\s*枚とじ")),
        ("枚数", new(@"([0-9]+)\s*(?:枚|シート)")),
        ("本数", new(@"([0-9]+)\s*本")),
        ("面数", new(@"([0-9]+)\s*面")),
        ("用紙", new(@"(?<![A-Z0-9])([AB][0-9])(?![0-9])")),
        ("封筒", new(@"([長角][0-9])")),
        ("長さ", new(@"([0-9]+(?:\.[0-9]+)?)\s*(?:MM|ミリ)")),
        // 単位のない数字だけの語は、長さとみなす（「0.7」「30」など）
        ("長さ", new(@"(?<!\S)([0-9]+(?:\.[0-9]+)?)(?!\S)")),
    ];

    private readonly string[] _makers;
    private readonly string[] _words;       // 「油性」「標準」など、数字ではない仕様の言葉
    private readonly Dictionary<string, string>[] _productSpecs;

    public SpecChecker(IReadOnlyList<Product> products)
    {
        // 辞書を人が作らず、マスターに出てくる言葉を集めて使う
        _makers = products.Select(p => TextNormalizer.Normalize(p.Maker))
            .Where(m => m.Length > 0).Distinct().Order(StringComparer.Ordinal).ToArray();
        _words = products
            .SelectMany(p => TextNormalizer.SplitWords(TextNormalizer.Normalize(p.Spec)))
            .Where(word => ExtractNumbers(word).Count == 0)
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        _productSpecs = products.Select(p => Extract($"{p.Maker} {p.Spec}")).ToArray();
    }

    /// <summary>商品ごとに、注文と食い違えばtrueを返す。注文にない仕様は調べない。</summary>
    public bool[] FindConflicts(string text)
    {
        var query = Extract(text);
        return _productSpecs.Select(product => query.Any(
            spec => product.GetValueOrDefault(spec.Key) != spec.Value)).ToArray();
    }

    /// <summary>文章から仕様を取り出す。例：「付箋 75×25mm 100枚」→ 寸法=75X25, 枚数=100</summary>
    public Dictionary<string, string> Extract(string text)
    {
        text = TextNormalizer.Normalize(text);
        var specs = ExtractNumbers(text);
        foreach (var maker in _makers.Where(m => text.Contains(m, StringComparison.Ordinal)))
        {
            specs["メーカー"] = maker;
        }
        foreach (var word in _words.Where(w => text.Contains(w, StringComparison.Ordinal)))
        {
            specs["種類"] = word;
        }
        return specs;
    }

    private static Dictionary<string, string> ExtractNumbers(string text)
    {
        var specs = new Dictionary<string, string>();
        foreach (var (kind, pattern) in Patterns)
        {
            foreach (Match match in pattern.Matches(text))
            {
                specs.TryAdd(kind, string.Join('X', match.Groups.Values.Skip(1).Select(g => g.Value)));
            }
            text = pattern.Replace(text, " ");
        }
        return specs;
    }
}
