using System.Text;

namespace ProductMatcher.Core;

/// <summary>検索語に近い商品の種類。</summary>
/// <param name="NextText">この種類を選んだときに、検索窓に入れる言葉。</param>
/// <param name="Count">NextTextで見つかる商品の数。</param>
/// <param name="IsLearned">前に同じような言葉で選ばれた種類か。</param>
public sealed record CategorySuggestion(string Category, string NextText, int Count, bool IsLearned);

/// <summary>検索結果。商品が見つからないときだけ、近い種類をSuggestionsに入れる。</summary>
public sealed record SearchResult(
    IReadOnlyList<Product> Products, IReadOnlyList<CategorySuggestion> Suggestions);

/// <summary>
/// 商品マスターを言葉で探す。
/// まず商品名などに言葉が含まれる商品を探し、なければAIで意味の近い種類を出す。
/// 前に選ばれた種類は覚えておき、同じ言葉や似た言葉で探したときに上に出す。
/// （AIの点数は search_eval.py の search_scores と同じ）
/// </summary>
public sealed class ProductSearch : IDisposable
{
    private const int MaxSuggestions = 3;
    // 覚えた言葉と「似ている」とみなす境目。低くすると、関係のない検索にも影響する
    private const double SimilarLine = 0.94;

    private readonly IReadOnlyList<Product> _products;
    private readonly string[] _productTexts;
    private readonly MatcherSettings _settings;
    private readonly OnnxEmbedder _embedder;
    private readonly string[] _categories;
    private readonly TextSimilarity _textSimilarity;
    private readonly float[][] _categoryVectors;
    private readonly Dictionary<string, string> _toColor;
    private readonly SearchMemory _memory;
    private readonly Dictionary<string, float[]> _memoryVectors = new(StringComparer.Ordinal);
    private readonly object _memoryLock = new();

    public ProductSearch(
        IReadOnlyList<Product> products, IReadOnlyList<(string Category, string Description)> categories,
        MatcherSettings settings, OnnxEmbedder embedder, SearchMemory memory)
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

        _memory = memory;
        var learned = memory.Entries.Select(e => e.Query).Distinct().ToList();
        foreach (var (query, vector) in learned.Zip(EmbedQueries(learned)))
        {
            _memoryVectors[query] = vector;
        }
    }

    /// <summary>assetsフォルダのファイルから、検索の準備をする。</summary>
    /// <param name="memoryPath">選んだ結果を覚えておくファイル。nullなら保存しない。</param>
    public static ProductSearch Load(string assetsFolder, string? memoryPath = null)
    {
        var rows = CsvReader.Read(File.ReadAllText(
            Path.Combine(assetsFolder, "category_descriptions.csv"), Encoding.UTF8));
        return new ProductSearch(
            ProductCatalog.Load(Path.Combine(assetsFolder, "products.csv")),
            rows.Skip(1).Where(r => r.Count >= 2).Select(r => (r[0], r[1])).ToList(),
            MatcherSettings.Load(Path.Combine(assetsFolder, "settings.json")),
            new OnnxEmbedder(
                Path.Combine(assetsFolder, "product-search.onnx"),
                Path.Combine(assetsFolder, "tokenizer.json")),
            new SearchMemory(memoryPath));
    }

    /// <summary>覚えている言葉の数。</summary>
    public int LearnedCount
    {
        get
        {
            lock (_memoryLock)
            {
                return _memory.Entries.Select(e => e.Query).Distinct().Count();
            }
        }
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

    /// <summary>この検索語で選ばれた種類を覚える。</summary>
    public void Remember(string text, string category)
    {
        var query = GetMeaning(TextNormalizer.SplitWords(TextNormalizer.Normalize(text)));
        if (query.Length == 0)
        {
            return;
        }
        var vector = EmbedQueries([query])[0];
        lock (_memoryLock)
        {
            _memoryVectors[query] = vector;
            _memory.Add(query, category);
        }
    }

    public void ForgetAll()
    {
        lock (_memoryLock)
        {
            _memoryVectors.Clear();
            _memory.Clear();
        }
    }

    /// <summary>種類ごとの点数（覚えた結果は含まない）。PythonとC#の結果を比べるときにも使う。</summary>
    public IReadOnlyDictionary<string, double> ScoreCategories(string text)
    {
        var clean = TextNormalizer.Normalize(text);
        return ScoreCategories(clean, EmbedQueries([clean])[0]);
    }

    private float[][] EmbedQueries(IReadOnlyList<string> queries) =>
        _embedder.Embed(queries.Select(q => _settings.QueryPrefix + q).ToList());

    private Dictionary<string, double> ScoreCategories(string clean, float[] vector)
    {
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
        var meaning = GetMeaning(words);
        var vector = EmbedQueries([meaning])[0];
        var bonuses = GetLearnedBonuses(vector);
        return ScoreCategories(meaning, vector)
            .OrderByDescending(s => s.Value + bonuses.GetValueOrDefault(s.Key))
            .Take(MaxSuggestions)
            .Select(s => MakeSuggestion(s.Key, words, bonuses.ContainsKey(s.Key))).ToList();
    }

    /// <summary>色は種類を決める手がかりにならないので除く。色だけなら、そのまま使う。</summary>
    private string GetMeaning(string[] words) => string.Join(' ', words
        .Where(w => !_settings.ColorWords.ContainsKey(w) && !_toColor.ContainsKey(w))
        .DefaultIfEmpty(string.Join(' ', words)));

    /// <summary>前に選ばれた種類に足す点数。同じ言葉なら最大1、似た言葉なら似ているほど大きい。</summary>
    private Dictionary<string, double> GetLearnedBonuses(float[] vector)
    {
        var bonuses = new Dictionary<string, double>(StringComparer.Ordinal);
        lock (_memoryLock)
        {
            foreach (var group in _memory.Entries.GroupBy(e => e.Query, StringComparer.Ordinal))
            {
                var similarity = VectorMath.Dot(vector, _memoryVectors[group.Key]);
                if (similarity <= SimilarLine)
                {
                    continue;
                }
                var strength = Math.Min((similarity - SimilarLine) / (1 - SimilarLine), 1);
                var total = (double)group.Sum(e => e.Count);
                var order = 0;
                foreach (var entry in group)
                {
                    // 違う種類が選ばれたことがあれば回数で分ける。同じ回数なら新しいほうを上にする
                    var bonus = strength * entry.Count / total + ++order * 0.000001;
                    bonuses[entry.Category] = Math.Max(bonuses.GetValueOrDefault(entry.Category), bonus);
                }
            }
        }
        return bonuses;
    }

    private CategorySuggestion MakeSuggestion(string category, string[] words, bool isLearned)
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
        return new CategorySuggestion(category, string.Join(' ', next), count, isLearned);
    }

    public void Dispose() => _embedder.Dispose();
}
