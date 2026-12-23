using System.Collections.ObjectModel;
using ProductMatcher.Core;

namespace ProductMatcher.App;

/// <summary>「もしかして」に出す商品の種類。押すと、その種類の商品を探し直す。</summary>
public sealed class SuggestionButton(CategorySuggestion suggestion, Action<string> search)
{
    public string Label { get; } = $"{suggestion.NextText}（{suggestion.Count}件）";
    public Command SelectCommand { get; } = new(() =>
    {
        search(suggestion.NextText);
        return Task.CompletedTask;
    }, () => true);
}

/// <summary>商品検索の動き。</summary>
public sealed class SearchViewModel : Observable, IDisposable
{
    private const int MaxProducts = 100;
    private const int WaitMilliseconds = 250;
    private const string Guide = "商品名・型番・使い道で探せます。\n例：「A4 ピンク」「貼ってはがせる紙」";

    private readonly Func<Product, bool> _assign;
    private ProductSearch? _search;
    private string _text = "";
    private string _message = Guide;
    private string _targetLabel = "";
    private bool _hasTarget;
    private Product? _selected;
    private int _version;

    /// <param name="assign">選んだ商品を注文の行に設定する処理。設定できたらtrueを返す。</param>
    public SearchViewModel(Func<Product, bool> assign)
    {
        _assign = assign;
        AssignCommand = new Command(AssignAsync, () => _hasTarget && _selected is not null);
        SetTarget(null);
    }

    public Command AssignCommand { get; }
    public ObservableCollection<Product> Products { get; } = [];
    public ObservableCollection<SuggestionButton> Suggestions { get; } = [];
    public bool IsReady => _search is not null;
    public bool HasSuggestions => Suggestions.Count > 0;
    public bool IsTextEmpty => _text.Length == 0;
    public string Message { get => _message; private set => Set(ref _message, value); }
    public string TargetLabel { get => _targetLabel; private set => Set(ref _targetLabel, value); }

    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value ?? ""))
            {
                Raise(nameof(IsTextEmpty));
                _ = SearchAsync(WaitMilliseconds);
            }
        }
    }

    public Product? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                AssignCommand.Refresh();
            }
        }
    }

    public void Start(ProductSearch search)
    {
        _search = search;
        Raise(nameof(IsReady));
    }

    /// <summary>商品を設定する相手の行を知らせる。</summary>
    public void SetTarget(OrderRow? row)
    {
        _hasTarget = row is not null;
        TargetLabel = row is null ? "一覧で行を選ぶと設定できます" : $"No.{row.Number} に設定";
        AssignCommand.Refresh();
    }

    public void Dispose() => _search?.Dispose();

    private Task AssignAsync()
    {
        if (_selected is { } product && _assign(product))
        {
            Message = $"設定しました: {product.Name}";
        }
        return Task.CompletedTask;
    }

    private async Task SearchAsync(int wait)
    {
        // 入力の途中では動かさず、手が止まってから探す。古い検索の結果は捨てる
        var version = ++_version;
        await Task.Delay(wait);
        if (version != _version || _search is not { } search)
        {
            return;
        }
        var text = _text;
        try
        {
            var result = await Task.Run(() => search.Search(text));
            if (version == _version)
            {
                Show(result);
            }
        }
        catch (Exception e) when (version == _version)
        {
            Show(new SearchResult([], []));
            Message = $"検索に失敗しました: {e.Message}";
        }
    }

    private void Show(SearchResult result)
    {
        Selected = null;
        Products.Clear();
        foreach (var product in result.Products.Take(MaxProducts))
        {
            Products.Add(product);
        }
        Suggestions.Clear();
        foreach (var suggestion in result.Suggestions)
        {
            Suggestions.Add(new SuggestionButton(suggestion, text => Text = text));
        }
        Raise(nameof(HasSuggestions));
        Message = result.Products.Count > MaxProducts
                ? $"{result.Products.Count}件のうち、{MaxProducts}件を表示しています。言葉を足すと絞り込めます。"
            : result.Products.Count > 0 ? $"{result.Products.Count}件見つかりました。"
            : HasSuggestions ? "その言葉を含む商品はありません。近い種類を選んでください。"
            : Guide;
    }
}
