using System.Text;

namespace ProductMatcher.Core;

/// <summary>CSVを読む。「"」で囲まれたカンマや改行にも対応する。</summary>
public static class CsvReader
{
    public static List<List<string>> Read(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var value = new StringBuilder();
        var isQuoted = false;
        text = text.TrimStart('\uFEFF');        // 先頭のBOMを除く

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (isQuoted)
            {
                if (c != '"')
                {
                    value.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    value.Append('"');          // 「""」は「"」1文字を表す
                    i++;
                }
                else
                {
                    isQuoted = false;
                }
            }
            else if (c == '"')
            {
                isQuoted = true;
            }
            else if (c == ',')
            {
                EndValue();
            }
            else if (c == '\n')
            {
                EndRow();
            }
            else if (c != '\r')
            {
                value.Append(c);
            }
        }
        if (value.Length > 0 || row.Count > 0)
        {
            EndRow();
        }
        return rows;

        void EndValue()
        {
            row.Add(value.ToString());
            value.Clear();
        }

        void EndRow()
        {
            EndValue();
            if (row.Count > 1 || row[0].Length > 0)     // 空行は無視する
            {
                rows.Add(row);
            }
            row = [];
        }
    }
}
