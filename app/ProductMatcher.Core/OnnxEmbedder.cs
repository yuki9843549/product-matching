using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ProductMatcher.Core;

/// <summary>AIモデル（ONNX）で、文章を「意味を表す数値の並び」に変える。PCの中だけで動く。</summary>
public sealed class OnnxEmbedder : IDisposable
{
    private const int BatchSize = 64;
    private readonly InferenceSession _session;
    private readonly UnigramTokenizer _tokenizer;

    public OnnxEmbedder(string modelPath, string tokenizerPath)
    {
        _session = new InferenceSession(modelPath);
        _tokenizer = new UnigramTokenizer(tokenizerPath);
    }

    public float[][] Embed(IReadOnlyList<string> texts)
    {
        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(BatchSize))
        {
            vectors.AddRange(EmbedBatch(batch));
        }
        return vectors.ToArray();
    }

    private IEnumerable<float[]> EmbedBatch(string[] texts)
    {
        var tokens = texts.Select(_tokenizer.Encode).ToArray();
        var length = tokens.Max(t => t.Length);
        var ids = new DenseTensor<long>([texts.Length, length]);
        var mask = new DenseTensor<long>([texts.Length, length]);
        for (var row = 0; row < tokens.Length; row++)
        {
            for (var column = 0; column < length; column++)
            {
                // 短い文章は余白で長さをそろえ、maskで「ここは余白」と伝える
                var isText = column < tokens[row].Length;
                ids[row, column] = isText ? tokens[row][column] : _tokenizer.PadId;
                mask[row, column] = isText ? 1 : 0;
            }
        }

        using var results = _session.Run(
        [
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
        ]);
        var output = results.First().AsTensor<float>();
        var values = output.ToArray();
        var size = output.Dimensions[1];
        return Enumerable.Range(0, texts.Length)
            .Select(row => values[(row * size)..((row + 1) * size)]).ToArray();
    }

    public void Dispose() => _session.Dispose();
}
