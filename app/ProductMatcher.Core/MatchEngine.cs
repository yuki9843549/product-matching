namespace ProductMatcher.Core;

/// <summary>
/// 注文の文章を商品マスターと照合する。
/// 型番があればルールで、なければAIで照合し、仕様が食い違う商品は候補から外す。
/// （ai_match.py の make_hybrid_matcher で ai_weight=1.0 とした方法と同じ）
/// </summary>
public sealed class MatchEngine : IDisposable
{
    private const double ColorPenalty = 0.3;        // 色が違う商品の減点
    private const double ConflictPenalty = 2.0;     // 仕様が食い違う商品の減点
    private const int MaxCandidates = 3;

    private readonly IReadOnlyList<Product> _products;
    private readonly MatcherSettings _settings;
    private readonly OnnxEmbedder _embedder;
    private readonly SpecChecker _specChecker;
    private readonly TextSimilarity _nameSimilarity;
    private readonly float[][] _productVectors;
    private readonly Dictionary<string, List<int>> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _toColor = new(StringComparer.Ordinal);

    public MatchEngine(IReadOnlyList<Product> products, MatcherSettings settings, OnnxEmbedder embedder)
    {
        _products = products;
        _settings = settings;
        _embedder = embedder;
        _specChecker = new SpecChecker(products);
        _nameSimilarity = new TextSimilarity(
            products.Select(p => TextNormalizer.Normalize(p.Name)).ToList());

        for (var i = 0; i < products.Count; i++)
        {
            // CSVの型番が小文字や全角でも一致するように、先に書き方をそろえる
            var model = ModelNumberFinder.Fold(TextNormalizer.Normalize(products[i].Model));
            if (model.Length > 0)
            {
                if (!_models.TryGetValue(model, out var list))
                {
                    _models[model] = list = [];
                }
                list.Add(i);
            }
        }
        foreach (var (color, words) in settings.ColorWords)
        {
            foreach (var word in words)
            {
                _toColor[word] = color;
            }
        }

        // 商品側の計算は最初に1回だけ行い、使い回す。型番は意味を持たないので除く
        _productVectors = embedder.Embed(products.Select(p => settings.DocumentPrefix
            + TextNormalizer.Normalize($"{p.Maker} {p.Category} {p.Spec} {p.Color}")).ToList());
    }

    /// <summary>assetsフォルダのファイルから、照合の準備をする。</summary>
    public static MatchEngine Load(string assetsFolder) => new(
        ProductCatalog.Load(Path.Combine(assetsFolder, "products.csv")),
        MatcherSettings.Load(Path.Combine(assetsFolder, "settings.json")),
        new OnnxEmbedder(
            Path.Combine(assetsFolder, "product-matcher.onnx"),
            Path.Combine(assetsFolder, "tokenizer.json")));

    public MatchResult Match(string text) => Match([text])[0];

    /// <summary>まとめて照合する。AIの計算をまとめて行うので、1件ずつより速い。</summary>
    public IReadOnlyList<MatchResult> Match(IReadOnlyList<string> texts)
    {
        var orders = texts.Select(Prepare).ToArray();
        var needsAi = orders.Where(o => o.Models.Count == 0 && o.Clean.Length > 0).ToArray();
        var vectors = _embedder.Embed(needsAi.Select(o => _settings.QueryPrefix + o.Clean).ToList());
        var vectorOf = needsAi.Zip(vectors).ToDictionary(p => p.First, p => p.Second);

        return orders.Select(order =>
        {
            if (order.Clean.Length == 0)
            {
                return new MatchResult(order.Text, MatchDecision.None, [], 0, false);
            }
            return order.Models.Count > 0
                ? MatchByModel(order)
                : MatchByMeaning(order, vectorOf[order]);
        }).ToArray();
    }

    private Order Prepare(string text)
    {
        // 「BK」→「ブラック」のように、色の言い換えだけを辞書でそろえる
        var words = TextNormalizer.SplitWords(TextNormalizer.Normalize(text))
            .Select(w => _toColor.GetValueOrDefault(w, w)).ToArray();
        var clean = string.Join(' ', words);
        var color = words.FirstOrDefault(_settings.ColorWords.ContainsKey) ?? "";
        return new Order(text, clean, color, ModelNumberFinder.Find(clean));
    }

    private MatchResult MatchByModel(Order order)
    {
        var hits = order.Models.SelectMany(m => _models.GetValueOrDefault(m, [])).ToHashSet();
        if (hits.Count == 0)
        {
            // 型番が書かれているのにマスターにない → 似た商品は答えない
            return new MatchResult(order.Text, MatchDecision.None, [], -1, true);
        }
        var scores = _nameSimilarity.GetScores(order.Clean);
        foreach (var i in hits)
        {
            scores[i] += 1;
        }
        ApplyColorPenalty(scores, order.Color);
        return MakeResult(order.Text, scores, hits.Contains, usedModel: true);
    }

    private MatchResult MatchByMeaning(Order order, float[] vector)
    {
        // 長さ1のベクトルどうしの掛け算が、意味の近さ（コサイン類似度）になる
        var scores = _productVectors.Select(product => (double)Dot(vector, product)).ToArray();
        ApplyColorPenalty(scores, order.Color);
        var conflicts = _specChecker.FindConflicts(order.Clean);
        for (var i = 0; i < scores.Length; i++)
        {
            scores[i] -= conflicts[i] ? ConflictPenalty : 0;
        }
        return MakeResult(order.Text, scores, i => !conflicts[i], usedModel: false);
    }

    private void ApplyColorPenalty(double[] scores, string color)
    {
        if (color.Length == 0)
        {
            return;
        }
        for (var i = 0; i < scores.Length; i++)
        {
            if (_products[i].Color.Length > 0 && _products[i].Color != color)
            {
                scores[i] -= ColorPenalty;
            }
        }
    }

    private MatchResult MakeResult(
        string text, double[] scores, Func<int, bool> canShow, bool usedModel)
    {
        var order = Enumerable.Range(0, scores.Length).OrderByDescending(i => scores[i]).ToArray();
        var top = scores[order[0]];
        var decision = top >= _settings.Threshold ? MatchDecision.Auto
            : top > _settings.ConflictLine ? MatchDecision.Review
            : MatchDecision.None;
        var candidates = decision == MatchDecision.None ? [] : order.Where(canShow)
            .Take(MaxCandidates).Select(i => new Candidate(_products[i], scores[i])).ToArray();
        return new MatchResult(text, decision, candidates, top, usedModel);
    }

    private static float Dot(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }

    public void Dispose() => _embedder.Dispose();

    private sealed class Order(string text, string clean, string color, List<string> models)
    {
        public string Text { get; } = text;
        public string Clean { get; } = clean;
        public string Color { get; } = color;
        public List<string> Models { get; } = models;
    }
}
