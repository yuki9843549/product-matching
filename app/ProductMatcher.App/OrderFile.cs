using System.IO;
using System.Text;
using ProductMatcher.Core;

namespace ProductMatcher.App;

/// <summary>注文の読み込みと、結果の保存。</summary>
public static class OrderFile
{
    private static readonly string[] HeaderNames = ["注文", "注文内容", "商品名", "品名", "text"];

    /// <summary>CSVから注文の文章を読む。Excelで保存したShift_JISのCSVにも対応する。</summary>
    public static List<string> Read(string path)
    {
        var rows = CsvReader.Read(Decode(File.ReadAllBytes(path)));
        if (rows.Count == 0)
        {
            return [];
        }
        // 見出しがあればその列を、なければ1列目を注文として読む
        var column = rows[0].FindIndex(
            h => HeaderNames.Contains(h.Trim(), StringComparer.OrdinalIgnoreCase));
        return rows.Skip(column >= 0 ? 1 : 0)
            .Select(r => Math.Max(column, 0) < r.Count ? r[Math.Max(column, 0)].Trim() : "")
            .Where(t => t.Length > 0).ToList();
    }

    /// <summary>貼り付けた文章を1行ずつに分ける。Excelの表なら1列目を使う。</summary>
    public static List<string> Split(string text) => text.Split('\n')
        .Select(line => line.Split('\t')[0].Trim()).Where(t => t.Length > 0).ToList();

    /// <summary>結果をCSVに保存する。Excelで開けるようにBOMを付ける。</summary>
    public static void Write(string path, IEnumerable<OrderRow> rows)
    {
        var lines = new List<string> { "注文,商品コード,商品名,状態,方法" };
        lines.AddRange(rows.Select(r => string.Join(',', new[]
        {
            r.Text, r.Selected?.Product?.Code ?? "", r.Selected?.Product?.Name ?? "",
            r.Status, r.Method,
        }.Select(Quote))));
        File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932).GetString(bytes);
        }
    }

    private static string Quote(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
}
