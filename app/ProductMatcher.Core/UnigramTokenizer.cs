using System.Text;
using System.Text.Json;

namespace ProductMatcher.Core;

/// <summary>
/// 文章を単語に区切って番号に変える（SentencePieceのUnigram方式）。
/// 単語ごとの「出やすさ」の点数を使い、合計点が最も高くなる区切り方を選ぶ。
/// Pythonのtokenizersと同じ番号になるように作っている。
/// </summary>
public sealed class UnigramTokenizer
{
    private const char SpaceMark = '▁';         // 空白を表す記号
    private const double UnknownPenalty = 10.0; // 一覧にない文字に付ける減点

    private readonly Dictionary<string, (int Id, double Score)> _vocabulary = new(StringComparer.Ordinal);
    private readonly int[] _byteIds = new int[256];
    private readonly int _maxLength;            // 一番長い単語の文字数
    private readonly double _unknownScore;
    private readonly int _startId;
    private readonly int _endId;

    public int PadId { get; }

    public UnigramTokenizer(string tokenizerJsonPath)
    {
        using var stream = File.OpenRead(tokenizerJsonPath);
        using var json = JsonDocument.Parse(stream);
        var model = json.RootElement.GetProperty("model");
        if (model.GetProperty("type").GetString() != "Unigram")
        {
            throw new InvalidDataException("対応していない形式のtokenizer.jsonです。");
        }

        var id = 0;
        var minScore = 0.0;
        foreach (var entry in model.GetProperty("vocab").EnumerateArray())
        {
            var word = entry[0].GetString()!;
            var score = entry[1].GetDouble();
            _vocabulary[word] = (id++, score);
            _maxLength = Math.Max(_maxLength, word.Length);
            minScore = Math.Min(minScore, score);
        }
        _unknownScore = minScore - UnknownPenalty;

        for (var i = 0; i < 256; i++)
        {
            _byteIds[i] = _vocabulary[$"<0x{i:X2}>"].Id;
        }
        _startId = _vocabulary["<s>"].Id;
        _endId = _vocabulary["</s>"].Id;
        PadId = _vocabulary["<pad>"].Id;
    }

    /// <summary>文章を番号の並びに変える。先頭と末尾に、始まりと終わりの印を付ける。</summary>
    public int[] Encode(string text)
    {
        text = text.Replace(' ', SpaceMark);
        var ids = new List<int> { _startId };
        foreach (var (start, end) in FindBestSplit(text))
        {
            var piece = text[start..end];
            if (_vocabulary.TryGetValue(piece, out var word))
            {
                ids.Add(word.Id);
            }
            else
            {
                // 一覧にない文字は、UTF-8のバイトごとの番号に分ける
                ids.AddRange(Encoding.UTF8.GetBytes(piece).Select(b => _byteIds[b]));
            }
        }
        ids.Add(_endId);
        return ids.ToArray();
    }

    /// <summary>
    /// 各位置について「そこまでの最高点」を左から順に求め、最後に右から逆にたどる
    /// （ビタビアルゴリズム）。すべての区切り方を試さなくても、最良のものが見つかる。
    /// </summary>
    private List<(int Start, int End)> FindBestSplit(string text)
    {
        var bestScore = new double[text.Length + 1];
        var bestStart = new int[text.Length + 1];
        Array.Fill(bestStart, -1);

        var position = 0;
        while (position < text.Length)
        {
            // 「𠮷」や絵文字は、C#の内部では2文字分なので、まとめて1文字と数える
            var charLength = char.IsSurrogatePair(text, position) ? 2 : 1;
            var hasSingleCharacter = false;
            var limit = Math.Min(_maxLength, text.Length - position);
            for (var length = 1; length <= limit; length++)
            {
                if (_vocabulary.TryGetValue(text.Substring(position, length), out var word))
                {
                    Update(position, position + length, word.Score);
                    hasSingleCharacter |= length == charLength;
                }
            }
            if (!hasSingleCharacter)
            {
                Update(position, position + charLength, _unknownScore);
            }
            position += charLength;
        }

        var pieces = new List<(int, int)>();
        for (var end = text.Length; end > 0; end = bestStart[end])
        {
            pieces.Add((bestStart[end], end));
        }
        pieces.Reverse();
        return pieces;

        void Update(int start, int end, double score)
        {
            var candidate = bestScore[start] + score;
            if (bestStart[end] < 0 || candidate > bestScore[end])
            {
                bestScore[end] = candidate;
                bestStart[end] = start;
            }
        }
    }
}
