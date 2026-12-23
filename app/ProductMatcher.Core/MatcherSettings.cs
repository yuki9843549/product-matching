using System.Text.Json;

namespace ProductMatcher.Core;

/// <summary>Python側で決めた設定（settings.json）。</summary>
public sealed record MatcherSettings(
    double Threshold, double ConflictLine, string QueryPrefix, string DocumentPrefix,
    double SearchTextWeight, Dictionary<string, string[]> ColorWords)
{
    public static MatcherSettings Load(string path)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<MatcherSettings>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException($"設定を読み込めません: {path}");
    }

    /// <summary>「黄」→「イエロー」のように、色の言い換えから正しい名前を引く表を作る。</summary>
    public Dictionary<string, string> MakeColorTable() => ColorWords
        .SelectMany(c => c.Value.Select(word => (Word: word, Color: c.Key)))
        .ToDictionary(p => p.Word, p => p.Color, StringComparer.Ordinal);
}
