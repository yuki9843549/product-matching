using System.Text;

namespace ProductMatcher.Core;

/// <summary>商品マスターのCSVを読み込む。</summary>
public static class ProductCatalog
{
    private static readonly string[] Columns =
        ["code", "name", "maker", "category", "model", "spec", "color"];

    public static List<Product> Load(string path)
    {
        var rows = CsvReader.Read(File.ReadAllText(path, Encoding.UTF8));
        if (rows.Count == 0)
        {
            throw new InvalidDataException("商品マスターが空です。");
        }
        // 列の順番が変わっても読めるように、見出しの名前で探す
        var places = Columns.Select(c => rows[0].IndexOf(c)).ToArray();
        if (places.Contains(-1))
        {
            throw new InvalidDataException(
                $"商品マスターに必要な列がありません。必要な列: {string.Join(", ", Columns)}");
        }
        return rows.Skip(1).Select(row =>
        {
            string Get(int i) => places[i] < row.Count ? row[places[i]] : "";
            return new Product(Get(0), Get(1), Get(2), Get(3), Get(4), Get(5), Get(6));
        }).ToList();
    }
}
