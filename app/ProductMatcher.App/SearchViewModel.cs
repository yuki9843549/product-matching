using System.Collections.ObjectModel;
using System.IO;
using ProductMatcher.Core;

namespace ProductMatcher.App;

/// <summary>「もしかして」に出す商品の種類。押すと、その種類の商品を探し直す。</summary>
public sealed class SuggestionButton(CategorySuggestion suggestion, Action<string> search)
{
    public string Label { get; } = (suggestion.IsLearned ? "★ " : "")
        + $"{suggestion.NextText}（{suggestion.Count}件）";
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
    private readonly Func<string, bool> _confirm;
    private ProductSearch? _search;
    private string _text = "";
    private string _message = Guide;
    private string _targetLabel = "";
    private bool _hasTarget;
    private Product? _selected;
    private int _version;
    private string? _unknownText;       // 商品名では見つからなかった、最後の検索語
    private bool _isTargetChanged;

    /// <param name="assign">選んだ商品を注文の行に設定する処理。設定できたらtrueを返す。</param>
    /// <param name="confirm">利用者に確認する処理。</param>
    public SearchViewModel(Func<Product, bool> assign, Func<string, bool> confirm)
    {
        _assign = assign;
        _confirm = confirm;
        ForgetCommand = new Command(ForgetAsync, () => HasLearned);
        AssignCommand = new Command(AssignAsync, () => _hasTarget && _selected is not null);
        SetTarget(null);
    }

    public Command AssignCommand { get; }
    public Command ForgetCommand { get; }
    public ObservableCollection<Product> Products { get; } = [];
    public ObservableCollection<SuggestionButton> Suggestions { get; } = [];
    public bool IsReady => _search is not null;
    public bool HasSuggestions => Suggestions.Count > 0;
    public string SuggestionTitle { get; private set; } = "";
    public bool HasLearned => _search?.LearnedCount > 0;
    public string LearnedLabel => $"覚えた言葉を消す（{_search?.LearnedCount ?? 0}件）";
    public bool IsTextEmpty => _text.Length == 0;
    public string Message { get => _message; private set => Set(ref _message, value); }
    public string TargetLabel { get => _targetLabel; private set => Set(ref _targetLabel, value); }

    public string Text
    {
        get => _text;
        set
        {
            // 別の行に移ってから入力し直したら、前の検索語とは関係がない
            if (_isTargetChanged && value != _text)
            {
                _unknownText = null;
            }
            ChangeText(value ?? "");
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
        RefreshLearned();
    }

    /// <summary>商品を設定する相手の行を知らせる。</summary>
    public void SetTarget(OrderRow? row)
    {
        _hasTarget = row is not null;
        _isTargetChanged = true;
        TargetLabel = row is null ? "一覧で行を選ぶと設定できます" : $"No.{row.Number} に設定";
        AssignCommand.Refresh();
    }

    public void Dispose() => _search?.Dispose();

    private void ChangeText(string text)
    {
        if (Set(ref _text, text, nameof(Text)))
        {
            Raise(nameof(IsTextEmpty));
            _ = SearchAsync(WaitMilliseconds);
        }
    }

    private async Task AssignAsync()
    {
        if (_selected is not { } product || !_assign(product))
        {
            return;
        }
        Message = $"設定しました: {product.Name}";
        if (_unknownText is not { } text || _search is not { } search)
        {
            return;
        }
        _unknownText = null;
        try
        {
            await Task.Run(() => search.Remember(text, product.Category));
            Message += $"\n「{text}」は「{product.Category}」と覚えました。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Message += $"\n覚えた言葉を保存できませんでした: {e.Message}";
        }
        RefreshLearned();
    }

    private Task ForgetAsync()
    {
        if (_search is { } search && _confirm("検索で覚えた言葉をすべて消しますか？"))
        {
            try
            {
                search.ForgetAll();
                Message = "覚えた言葉を消しました。";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Message = $"覚えた言葉を消せませんでした: {e.Message}";
            }
            RefreshLearned();
        }
        return Task.CompletedTask;
    }

    private void RefreshLearned()
    {
        Raise(nameof(HasLearned));
        Raise(nameof(LearnedLabel));
        ForgetCommand.Refresh();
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
                if (text.Trim().Length == 0)
                {
                    _unknownText = null;
                }
                else if (HasSuggestions)
                {
                    _unknownText = text.Trim();
                    _isTargetChanged = false;
                }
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
            Suggestions.Add(new SuggestionButton(suggestion, ChangeText));
        }
        SuggestionTitle = result.Suggestions.Any(s => s.IsLearned)
            ? "もしかして（★は前に選んだ種類）" : "もしかして";
        Raise(nameof(SuggestionTitle));
        Raise(nameof(HasSuggestions));
        Message = result.Products.Count > MaxProducts
                ? $"{result.Products.Count}件のうち、{MaxProducts}件を表示しています。言葉を足すと絞り込めます。"
            : result.Products.Count > 0 ? $"{result.Products.Count}件見つかりました。"
            : HasSuggestions ? "その言葉を含む商品はありません。近い種類を選んでください。"
            : Guide;
    }
}
