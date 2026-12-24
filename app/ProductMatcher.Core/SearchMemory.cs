using System.Text.Json;

namespace ProductMatcher.Core;

/// <summary>検索語と、その検索で選ばれた商品の種類。</summary>
public sealed record MemoryEntry(string Query, string Category, int Count);

/// <summary>
/// 検索で選ばれた結果を覚える。内容はPCの中のファイルにだけ保存する。
/// 新しく使ったものほど、後ろに並べる。
/// </summary>
public sealed class SearchMemory
{
    private const int MaxEntries = 500;
    private readonly string? _path;
    private readonly List<MemoryEntry> _entries = [];

    /// <param name="path">保存先。nullなら保存せず、アプリを閉じると忘れる。</param>
    public SearchMemory(string? path = null)
    {
        _path = path;
        if (path is null || !File.Exists(path))
        {
            return;
        }
        try
        {
            _entries.AddRange((JsonSerializer.Deserialize<List<MemoryEntry>>(File.ReadAllText(path)) ?? [])
                .Where(e => e is { Query.Length: > 0, Category.Length: > 0, Count: > 0 }));
        }
        catch (JsonException)
        {
            // 壊れたファイルで検索が使えなくならないように、別名で残して空から始める
            File.Move(path, path + ".broken", overwrite: true);
        }
    }

    public IReadOnlyList<MemoryEntry> Entries => _entries;

    public void Add(string query, string category)
    {
        var index = _entries.FindIndex(e => e.Query == query && e.Category == category);
        var count = index < 0 ? 0 : _entries[index].Count;
        if (index >= 0)
        {
            _entries.RemoveAt(index);
        }
        _entries.Add(new MemoryEntry(query, category, count + 1));
        if (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(0);
        }
        Save();
    }

    public void Clear()
    {
        _entries.Clear();
        Save();
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        // 書いている途中で止まっても前の内容が残るように、別のファイルに書いてから入れ替える
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_entries));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }
}
