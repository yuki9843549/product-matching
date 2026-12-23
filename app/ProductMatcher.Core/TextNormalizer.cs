using System.Text;

namespace ProductMatcher.Core;

/// <summary>文字の書き方をそろえる（Pythonの common.normalize と同じ処理）。</summary>
public static class TextNormalizer
{
    /// <summary>半角カナ→全角カナ、全角英数→半角英数、小文字→大文字にそろえる。</summary>
    public static string Normalize(string text)
    {
        text = text.Normalize(NormalizationForm.FormKC).ToUpperInvariant()
            .Replace('×', 'X').Replace('/', ' ');
        return string.Join(' ', SplitWords(text));
    }

    public static string[] SplitWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
