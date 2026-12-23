using ProductMatcher.Core;

namespace ProductMatcher.App;

/// <summary>結果の選択肢。Productがnullなら「該当なし」。</summary>
public sealed record Choice(Product? Product, double? Score)
{
    public string Label => Product is null ? "該当なし"
        : Score is null ? Product.Name : $"{Product.Name}（{Score:P0}）";
}

/// <summary>注文1行分の表示内容。</summary>
public sealed class OrderRow(int number, string text) : Observable
{
    public const string Waiting = "未照合";
    public const string Auto = "自動";
    public const string Review = "要確認";
    public const string None = "該当なし";
    public const string Confirmed = "確認済み";

    private MatchResult? _result;
    private Choice? _selected;
    private bool _isConfirmed;

    public int Number { get; } = number;
    public string Text { get; } = text;
    public IReadOnlyList<Choice> Choices { get; private set; } = [];

    /// <summary>行の状態。この文字によって色を変える。</summary>
    public string Status => _result is null ? Waiting
        : _isConfirmed ? Confirmed
        : _result.Decision switch
        {
            MatchDecision.Auto => Auto,
            MatchDecision.Review => Review,
            _ => None,
        };

    public string Method => _result is null ? "" : _result.UsedModelNumber ? "型番" : "AI";

    /// <summary>選んだ商品。要確認の行は、人が選ぶまでnullのままにする。</summary>
    public Choice? Selected
    {
        get => _selected;
        set
        {
            // 画面の一覧を作り直すときに空の値が届くことがあるので、無視する
            if (value is null || value == _selected)
            {
                return;
            }
            _selected = value;
            _isConfirmed = true;
            RaiseAll();
        }
    }

    /// <summary>検索で見つけた商品を、この行に設定する。</summary>
    public void Choose(Product product)
    {
        var choice = Choices.FirstOrDefault(c => c.Product?.Code == product.Code);
        if (choice is null)
        {
            choice = new Choice(product, null);
            // 「該当なし」は、いつも一番下に置く
            Choices = [.. Choices.Where(c => c.Product is not null), choice, new Choice(null, null)];
        }
        _selected = choice;
        _isConfirmed = true;
        RaiseAll();
    }

    public void Apply(MatchResult result)
    {
        _result = result;
        _isConfirmed = false;
        // 型番で一致した点数は1を超えることがあるので、表示は100%までにする
        var candidates = result.Candidates
            .Select(c => new Choice(c.Product, Math.Clamp(c.Score, 0, 1))).ToList();
        var none = new Choice(null, null);
        Choices = [.. candidates, none];
        _selected = result.Decision switch
        {
            MatchDecision.Auto => candidates[0],
            MatchDecision.Review => null,
            _ => none,
        };
        RaiseAll();
    }

    private void RaiseAll()
    {
        Raise(nameof(Choices));
        Raise(nameof(Selected));
        Raise(nameof(Status));
        Raise(nameof(Method));
    }
}
