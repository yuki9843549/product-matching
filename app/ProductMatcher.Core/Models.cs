namespace ProductMatcher.Core;

/// <summary>商品マスターの1件。</summary>
public sealed record Product(
    string Code, string Name, string Maker, string Category,
    string Model, string Spec, string Color);

/// <summary>照合結果の扱い方。</summary>
public enum MatchDecision
{
    /// <summary>自信があるので、自動で入力してよい。</summary>
    Auto,
    /// <summary>自信がないので、人が候補から選ぶ。</summary>
    Review,
    /// <summary>仕様や型番の合う商品がマスターにない。</summary>
    None,
}

/// <summary>候補の商品と点数。</summary>
public sealed record Candidate(Product Product, double Score);

/// <summary>1件の注文に対する照合結果。Candidatesは点数の高い順。</summary>
/// <param name="TopScore">1位の点数。仕様が食い違う商品しかない場合も、確認用に残す。</param>
/// <param name="UsedModelNumber">型番のルールで照合したか（falseならAIで照合）。</param>
public sealed record MatchResult(
    string Text, MatchDecision Decision, IReadOnlyList<Candidate> Candidates,
    double TopScore, bool UsedModelNumber);
