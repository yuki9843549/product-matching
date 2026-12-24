// C#の処理がPythonと同じ結果になるかを確かめるプログラム。
// 使い方（product-matchingフォルダで）: dotnet run --project app/ProductMatcher.Check

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ProductMatcher.Core;

Console.OutputEncoding = Encoding.UTF8;

var assets = Path.Combine(Directory.GetCurrentDirectory(), "app", "assets");
if (!File.Exists(Path.Combine(assets, "search_cases.json")))
{
    Console.WriteLine($"[エラー] 確認用のファイルがありません: {assets}");
    Console.WriteLine("product-matchingフォルダで、先に python scripts\\export_app_data.py を実行してください。");
    return 1;
}
var isTokenizerOk = CheckTokenizer();
var isMatchOk = CheckMatching();
var isSearchOk = CheckSearch();
return isTokenizerOk && isMatchOk && isSearchOk ? 0 : 1;

List<T> LoadCases<T>(string name) => JsonSerializer.Deserialize<List<T>>(
    File.ReadAllText(Path.Combine(assets, name)),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

bool CheckTokenizer()
{
    var tokenizer = new UnigramTokenizer(Path.Combine(assets, "tokenizer.json"));
    var cases = LoadCases<TokenizerCase>("tokenizer_cases.json");
    var wrong = cases.Where(c => !tokenizer.Encode(c.Text).SequenceEqual(c.Ids)).ToList();
    Console.WriteLine("=== 文章を区切る処理 ===");
    Console.WriteLine($"Pythonと一致: {cases.Count - wrong.Count}/{cases.Count}件");
    foreach (var item in wrong.Take(5))
    {
        Console.WriteLine($"  違う文章: {item.Text}");
    }
    return wrong.Count == 0;
}

bool CheckMatching()
{
    var watch = Stopwatch.StartNew();
    using var engine = MatchEngine.Load(assets);
    var loadSeconds = watch.Elapsed.TotalSeconds;

    var cases = LoadCases<MatchCase>("match_cases.json");
    watch.Restart();
    var results = engine.Match(cases.Select(c => c.Text).ToList());
    var matchSeconds = watch.Elapsed.TotalSeconds;

    var wrong = new List<(MatchCase Case, MatchResult Result)>();
    var maxDifference = 0.0;
    foreach (var (item, result) in cases.Zip(results))
    {
        var difference = Math.Abs(item.Score - result.TopScore);
        maxDifference = Math.Max(maxDifference, difference);
        var isSame = item.Decision.Equals(result.Decision.ToString(), StringComparison.OrdinalIgnoreCase)
            && difference < 0.001
            && (result.Candidates.Count == 0 || item.BestCodes.Contains(result.Candidates[0].Product.Code));
        if (!isSame)
        {
            wrong.Add((item, result));
        }
    }

    Console.WriteLine("\n=== 商品の照合（ルール＋AI） ===");
    Console.WriteLine($"Pythonと一致: {cases.Count - wrong.Count}/{cases.Count}件（点数の差の最大 {maxDifference:F6}）");
    foreach (var (item, result) in wrong.Take(5))
    {
        Console.WriteLine($"  違う注文: {item.Text}");
        Console.WriteLine($"    Python: {item.Decision} {item.Score:F4} {string.Join(",", item.BestCodes)}");
        Console.WriteLine($"    C#    : {result.Decision} {result.TopScore:F4} {result.Candidates.FirstOrDefault()?.Product.Code}");
    }
    Console.WriteLine($"準備: {loadSeconds:F1}秒 / {cases.Count}件の照合: {matchSeconds:F1}秒");
    if (wrong.Count == 0)
    {
        Console.WriteLine("C#とPythonの照合結果が完全に一致しました！");
    }
    return wrong.Count == 0;
}

bool CheckSearch()
{
    using var search = ProductSearch.Load(assets);
    var cases = LoadCases<SearchCase>("search_cases.json");
    var watch = Stopwatch.StartNew();
    var differences = cases.Select(c =>
    {
        var scores = search.ScoreCategories(c.Text);
        return c.Scores.Max(s => Math.Abs(s.Value - scores[s.Key]));
    }).ToList();
    var seconds = watch.Elapsed.TotalSeconds;
    var same = differences.Count(d => d < 0.001);

    Console.WriteLine("\n=== 商品の検索（AI＋文字の近さ） ===");
    Console.WriteLine($"Pythonと一致: {same}/{cases.Count}件（点数の差の最大 {differences.Max():F6}）");
    Console.WriteLine($"検索1回の時間: 平均{seconds / cases.Count * 1000:F0}ミリ秒");
    foreach (var text in new[] { "貼るやつ ピンク", "付箋 黄", "VW5469", "サインするやつ" })
    {
        var result = search.Search(text);
        Console.WriteLine($"  例「{text}」: " + (result.Products.Count > 0
            ? $"{result.Products.Count}件（{result.Products[0].Name} など）"
            : "もしかして " + string.Join(" / ", result.Suggestions.Select(s => $"{s.NextText}（{s.Count}件）"))));
    }
    return same == cases.Count && CheckMemory();
}

bool CheckMemory()
{
    // 選んだ結果を覚え、開き直しても、同じ言葉と似た言葉で上に出るかを確かめる
    var path = Path.Combine(Path.GetTempPath(), $"search_memory_check_{Guid.NewGuid():N}.json");
    string First(ProductSearch s, string text) => s.Search(text).Suggestions[0].Category;
    try
    {
        string before;
        using (var search = ProductSearch.Load(assets, path))
        {
            before = First(search, "サインするやつ");
            search.Remember("サインするやつ 黒", "ボールペン");
        }
        using var reopened = ProductSearch.Load(assets, path);
        var same = First(reopened, "サインするやつ");
        var similar = First(reopened, "サインするもの");
        var other = First(reopened, "郵便");
        Console.WriteLine("\n=== 選んだ結果の記憶 ===");
        Console.WriteLine($"「サインするやつ」の1番目: 覚える前 {before} → 覚えた後 {same}");
        Console.WriteLine($"似た言葉「サインするもの」: {similar} / 関係のない言葉「郵便」: {other}");
        var isOk = same == "ボールペン" && similar == "ボールペン" && other == "封筒";
        Console.WriteLine(isOk ? "記憶の動きは正常です！" : "[注意] 記憶の動きが想定と違います。");
        return isOk;
    }
    finally
    {
        File.Delete(path);
    }
}

internal sealed record TokenizerCase(string Text, int[] Ids);
internal sealed record MatchCase(string Text, double Score, string Decision, string[] BestCodes);
internal sealed record SearchCase(string Text, Dictionary<string, double> Scores);
