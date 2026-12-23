using System.Text;

namespace ProductMatcher.Core;

/// <summary>検索語に近い商品の種類。</summary>
/// <param name="NextText">この種類を選んだときに、検索窓に入れる言葉。</param>
/// <param name="Count">NextTextで見つかる商品の数。</param>
public sealed record CategorySuggestion(string Category, string NextText, int Count);

/// <summary>検索結果。商品が見つからないときだけ、近い種類をSuggestionsに入れる。</summary>
public sealed record SearchResult(
    IReadOnlyList<Product> Products, IReadOnlyList<CategorySuggestion> Suggestions);

/// <summary>
/// 商品マスターを言葉で探す。
/// まず商品名などに言葉が含まれる商品を探し、なければAIで意味の近い種類を出す。
/// （AIの点数は search_eval.py の search_scores と同じ）
/// </summary>
public sealed class ProductSearch : IDisposable
{
    private const int MaxSuggestions = 3;

    private readonly IReadOnlyList<Product> _products;
    private readonly string[] _productTexts;
    private readonly MatcherSettings _settings;
    private readonly OnnxEmbedder _embedder;
    private readonly string[] _categories;
    private readonly TextSimilarity _textSimilarity;
    private readonly float[][] _categoryVectors;
    private readonly Dictionary<string, string> _toColor;

    public ProductSearch(
        IReadOnlyList<Product> products, IReadOnlyList<(string Category, string Description)> categories,
        MatcherSettings settings, OnnxEmbedder embedder)
    {
        _products = products;
        _settings = settings;
        _embedder = embedder;
        _toColor = settings.MakeColorTable();
        // 型番はハイフンを省いて書かれることがあるので、ない形でも探せるようにする
        _productTexts = products.Select(p => TextNormalizer.Normalize(
            $"{p.Code} {p.Name} {p.Category} {p.Model.Replace("-", "")}")).ToArray();

        // 商品が1件もない種類は、選んでも何も出ないので除く
        var used = products.Select(p => p.Category).ToHashSet(StringComparer.Ordinal);
        var shown = categories.Where(c => used.Contains(c.Category)).ToArray();
        _categories = shown.Select(c => c.Category).ToArray();
        var documents = shown
            .Select(c => TextNormalizer.Normalize($"{c.Category}。{c.Description}")).ToArray();
        _textSimilarity = new TextSimilarity(documents);
        _categoryVectors = embedder.Embed(
            documents.Select(d => settings.DocumentPrefix + d).ToList());
    }

    /// <summary>assetsフォルダのファイルから、検索の準備をする。</summary>
    public static ProductSearch Load(string assetsFolder)
    {
        var rows = CsvReader.Read(File.ReadAllText(
            Path.Combine(assetsFolder, "category_descriptions.csv"), Encoding.UTF8));
        return new ProductSearch(
            ProductCatalog.Load(Path.Combine(assetsFolder, "products.csv")),
            rows.Skip(1).Where(r => r.Count >= 2).Select(r => (r[0], r[1])).ToList(),
            MatcherSettings.Load(Path.Combine(assetsFolder, "settings.json")),
            new OnnxEmbedder(
                Path.Combine(assetsFolder, "product-search.onnx"),
                Path.Combine(assetsFolder, "tokenizer.json")));
    }

    public SearchResult Search(string text)
    {
        var words = TextNormalizer.SplitWords(TextNormalizer.Normalize(text));
        if (words.Length == 0)
        {
            return new SearchResult([], []);
        }
        var products = Find(words);
        return products.Count > 0
            ? new SearchResult(products, [])
            : new SearchResult([], Suggest(words));
    }

    /// <summary>種類ごとの点数。PythonとC#の結果を比べるときにも使う。</summary>
    public IReadOnlyDictionary<string, double> ScoreCategories(string text)
    {
        var clean = TextNormalizer.Normalize(text);
        var vector = _embedder.Embed([_settings.QueryPrefix + clean])[0];
        var textScores = _textSimilarity.GetScores(clean);
        return Enumerable.Range(0, _categories.Length).ToDictionary(
            i => _categories[i],
            i => VectorMath.Dot(vector, _categoryVectors[i]) + _settings.SearchTextWeight * textScores[i]);
    }

    private List<Product> Find(IReadOnlyList<string> words) => Enumerable.Range(0, _products.Count)
        .Where(i => words.All(w => IsMatch(i, w))).Select(i => _products[i]).ToList();

    private bool IsMatch(int index, string word) =>
        _productTexts[index].Contains(word, StringComparison.Ordinal)
        // 「黄」と書かれたら、色が「イエロー」の商品も探す
        || (_toColor.TryGetValue(word, out var color) && _products[index].Color == color);

    private List<CategorySuggestion> Suggest(string[] words)
    {
        // 色は種類を決める手がかりにならないので、AIには渡さない
        var meaning = words.Where(w => !_settings.ColorWords.ContainsKey(w) && !_toColor.ContainsKey(w))
            .DefaultIfEmpty(string.Join(' ', words));
        return ScoreCategories(string.Join(' ', meaning)).OrderByDescending(s => s.Value)
            .Take(MaxSuggestions).Select(s => MakeSuggestion(s.Key, words)).ToList();
    }

    private CategorySuggestion MakeSuggestion(string category, string[] words)
    {
        // 「貼るやつ ピンク」なら、使える「ピンク」を残して「付箋 ピンク」にする
        List<string> next = [category];
        var count = Find(next).Count;
        foreach (var word in words)
        {
            var narrowed = Find([.. next, word]).Count;
            if (narrowed > 0)
            {
                next.Add(word);
                count = narrowed;
            }
        }
        return new CategorySuggestion(category, string.Join(' ', next), count);
    }

    public void Dispose() => _embedder.Dispose();
}
