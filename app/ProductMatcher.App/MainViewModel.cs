using System.Collections.ObjectModel;
using System.IO;
using ProductMatcher.Core;

namespace ProductMatcher.App;

/// <summary>ファイル選択やメッセージ表示など、画面に頼む仕事。</summary>
public interface IDialogs
{
    string? AskOpenPath();
    string? AskSavePath();
    string GetClipboardText();
    bool Confirm(string message);
    void ShowError(string message);
}

/// <summary>一覧の絞り込みボタン。</summary>
public sealed class StatusFilter(string name) : Observable
{
    private int _count;

    public string Name { get; } = name;
    public string Label => $"{Name}  {_count}";

    public void SetCount(int count)
    {
        _count = count;
        Raise(nameof(Label));
    }
}

/// <summary>メイン画面の動き。</summary>
public sealed class MainViewModel : Observable, IDisposable
{
    private const string All = "すべて";

    /// <summary>検索で覚えた言葉の保存先（利用者ごと）。</summary>
    private static readonly string MemoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProductMatcher", "search_memory.json");

    private static readonly string[] SampleOrders =
    [
        "トナー　5KT 990H　マゼンタ",
        "３０ｍｍ 黒 Ａ４ ツムギノート リングバインダー",
        "穴あき書類とじ コモレビ紙工 A4 50mm ねずみ色",
        "ﾊｲﾗｲﾀｰ 桃色 ﾂﾑｷﾞﾉｰﾄ 10本 細字",
        "2穴とじ具 ツムギノート A4判 50mm あお",
        "事務用のペン ルリビタ文具 ゲル 0.5ミリ 10本セット あか",
        "ﾐﾔﾏﾘｽ電機 ﾄﾅｰ tv-9595 ｲｴﾛｰ",
        "ホシクズ工業 付箋 50×15mm 100枚 YE",
    ];

    private readonly IDialogs _dialogs;
    private readonly List<OrderRow> _rows = [];
    private readonly Command[] _commands;
    private MatchEngine? _engine;
    private bool _isBusy = true;
    private string _message = "AIモデルを準備しています…";
    private StatusFilter _selectedFilter;
    private OrderRow? _selectedRow;

    public MainViewModel(IDialogs dialogs)
    {
        _dialogs = dialogs;
        _selectedFilter = Filters[0];
        PasteCommand = new Command(() => MatchAsync(OrderFile.Split(_dialogs.GetClipboardText())), CanStart);
        OpenCommand = new Command(OpenAsync, CanStart);
        SampleCommand = new Command(() => MatchAsync(SampleOrders), CanStart);
        SaveCommand = new Command(SaveAsync, () => CanStart() && _rows.Count > 0);
        _commands = [PasteCommand, OpenCommand, SampleCommand, SaveCommand];
        Search = new SearchViewModel(product =>
        {
            _selectedRow?.Choose(product);
            return _selectedRow is not null;
        }, _dialogs.Confirm);
    }

    public Command PasteCommand { get; }
    public Command OpenCommand { get; }
    public Command SampleCommand { get; }
    public Command SaveCommand { get; }
    public SearchViewModel Search { get; }

    public ObservableCollection<OrderRow> VisibleRows { get; } = [];

    public IReadOnlyList<StatusFilter> Filters { get; } =
    [
        new(All), new(OrderRow.Review), new(OrderRow.Auto), new(OrderRow.None), new(OrderRow.Confirmed),
    ];

    public StatusFilter SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (value is not null && Set(ref _selectedFilter, value))
            {
                ShowRows();
            }
        }
    }

    /// <summary>一覧で選んでいる行。検索で見つけた商品は、この行に設定する。</summary>
    public OrderRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (Set(ref _selectedRow, value))
            {
                Search.SetTarget(value);
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                RefreshState();
            }
        }
    }

    public string Message { get => _message; private set => Set(ref _message, value); }

    public bool IsEmpty => _rows.Count == 0;

    /// <summary>AIモデルと商品マスターを読み込む。画面が固まらないよう裏側で行う。</summary>
    public async Task LoadAsync(string assetsFolder)
    {
        try
        {
            var engine = Task.Run(() => MatchEngine.Load(assetsFolder));
            var search = Task.Run(() => ProductSearch.Load(assetsFolder, MemoryPath));
            _engine = await engine;
            Search.Start(await search);
            Message = "準備ができました。注文を貼り付けるか、CSVを開いてください。";
        }
        catch (Exception e)
        {
            Message = "準備に失敗しました。";
            _dialogs.ShowError($"AIモデルか商品マスターを読み込めませんでした。\n\n{e.Message}");
        }
        IsBusy = false;
    }

    public async Task MatchAsync(IReadOnlyList<string> texts)
    {
        if (_engine is null || texts.Count == 0)
        {
            Message = "注文の文章が見つかりませんでした。";
            return;
        }
        if (_rows.Any(r => r.Status == OrderRow.Confirmed)
            && !_dialogs.Confirm("確認済みの行があります。今の結果を消して、新しい注文を照合しますか？"))
        {
            return;
        }

        IsBusy = true;
        Message = $"{texts.Count}件を照合しています…";
        try
        {
            var started = DateTime.Now;
            var engine = _engine;
            var results = await Task.Run(() => engine.Match(texts));
            foreach (var row in _rows)
            {
                row.PropertyChanged -= OnRowChanged;
            }
            _rows.Clear();
            foreach (var (text, result) in texts.Zip(results))
            {
                var row = new OrderRow(_rows.Count + 1, text);
                row.Apply(result);
                row.PropertyChanged += OnRowChanged;
                _rows.Add(row);
            }
            SelectedFilter = Filters[0];
            ShowRows();
            Message = $"{texts.Count}件を{(DateTime.Now - started).TotalSeconds:F1}秒で照合しました。";
        }
        catch (Exception e)
        {
            Message = "照合に失敗しました。";
            _dialogs.ShowError($"照合に失敗しました。\n\n{e.Message}");
        }
        IsBusy = false;
    }

    public void Dispose()
    {
        _engine?.Dispose();
        Search.Dispose();
    }

    private bool CanStart() => !_isBusy && _engine is not null;

    private async Task OpenAsync()
    {
        if (_dialogs.AskOpenPath() is not { } path)
        {
            return;
        }
        try
        {
            await MatchAsync(OrderFile.Read(path));
        }
        catch (IOException e)
        {
            _dialogs.ShowError($"ファイルを読み込めませんでした。\n\n{e.Message}");
        }
    }

    private Task SaveAsync()
    {
        var waiting = _rows.Count(r => r.Status == OrderRow.Review);
        if (waiting > 0 && !_dialogs.Confirm(
            $"要確認の行が{waiting}件残っています。商品が空欄のまま保存しますか？"))
        {
            return Task.CompletedTask;
        }
        if (_dialogs.AskSavePath() is { } path)
        {
            try
            {
                OrderFile.Write(path, _rows);
                Message = $"保存しました: {path}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _dialogs.ShowError($"保存できませんでした。Excelで開いていたら閉じてください。\n\n{e.Message}");
            }
        }
        return Task.CompletedTask;
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 選んだ行がすぐに消えると分かりにくいので、件数だけ直し、一覧はそのままにする
        if (e.PropertyName == nameof(OrderRow.Status))
        {
            UpdateCounts();
        }
    }

    private void ShowRows()
    {
        VisibleRows.Clear();
        foreach (var row in _rows.Where(r => _selectedFilter.Name == All || r.Status == _selectedFilter.Name))
        {
            VisibleRows.Add(row);
        }
        if (_selectedRow is not null && !VisibleRows.Contains(_selectedRow))
        {
            SelectedRow = null;
        }
        UpdateCounts();
        RefreshState();
    }

    private void UpdateCounts()
    {
        foreach (var filter in Filters)
        {
            filter.SetCount(filter.Name == All
                ? _rows.Count : _rows.Count(r => r.Status == filter.Name));
        }
    }

    private void RefreshState()
    {
        Raise(nameof(IsEmpty));
        foreach (var command in _commands)
        {
            command.Refresh();
        }
    }
}
