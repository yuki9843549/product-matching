using System.Text.RegularExpressions;

namespace ProductMatcher.Core;

/// <summary>注文の文章から型番らしい部分を取り出す（baseline.py の find_models と同じ）。</summary>
public static class ModelNumberFinder
{
    // 英字2～3文字＋数字3～4文字。0とOなどの読み間違いも考えて、広めに拾う
    private static readonly Regex Pattern = new(
        "(?<![A-Z0-9])([A-Z0-9]{2,3})[- ]?[0-9OIBSZ]{3,4}(?:H|XL)?" +
        "(?![A-Z0-9.]|枚|本|面|シート|ミリ)", RegexOptions.Compiled);
    private static readonly Regex PaperSize = new(@"\A[AB][0-9]\z", RegexOptions.Compiled);

    public static List<string> Find(string text)
    {
        var found = new List<string>();
        foreach (Match match in Pattern.Matches(text))
        {
            var prefix = match.Groups[1].Value;
            // 「B5 1000」のような用紙サイズ＋数字や、数字だけのものは型番ではない
            var isPaperSize = PaperSize.IsMatch(prefix) && !match.Value.Contains('-');
            if (prefix.Any(char.IsAsciiLetter) && !isPaperSize)
            {
                found.Add(Fold(match.Value));
            }
        }
        return found;
    }

    /// <summary>型番を比べるために、記号を除き、見間違えやすい文字をそろえる。</summary>
    public static string Fold(string model) => string.Concat(
        model.Where(c => c is not ('-' or ' ')).Select(c => c switch
        {
            'O' => '0', 'I' => '1', 'B' => '8', 'S' => '5', 'Z' => '2', _ => c,
        }));
}
