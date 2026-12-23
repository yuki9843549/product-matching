using System.Text.Json;

namespace ProductMatcher.Core;

/// <summary>Python側で決めた設定（settings.json）。</summary>
public sealed record MatcherSettings(
    double Threshold, double ConflictLine, string QueryPrefix, string DocumentPrefix,
    Dictionary<string, string[]> ColorWords)
{
    public static MatcherSettings Load(string path)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<MatcherSettings>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException($"設定を読み込めません: {path}");
    }
}
