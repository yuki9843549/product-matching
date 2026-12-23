"""C#のアプリで使うファイルを app/assets/ にまとめるツール。

出力 : app/assets/product-matcher.onnx  … 注文の照合に使うAIモデル
       app/assets/product-search.onnx   … 商品の検索に使うAIモデル
       app/assets/tokenizer.json        … 文章を区切るための単語一覧（モデルに付属）
       app/assets/products.csv          … 商品マスター
       app/assets/category_descriptions.csv … 商品の種類ごとの説明文（検索に使う）
       app/assets/settings.json         … 「該当なし」の境目、色の辞書などの設定
       app/assets/tokenizer_cases.json  … C#版の確認用：文章と番号の組
       app/assets/match_cases.json      … C#版の確認用：注文とPythonの答えの組
       app/assets/search_cases.json     … C#版の確認用：検索語とPythonの答えの組

使い方: python scripts/export_app_data.py
"""

import json
import shutil
import sys
from collections import Counter

from tokenizers import Tokenizer

from ai_match import (
    DOCUMENT_PREFIX, QUERY_PREFIX, TUNED_DIR, load_model, make_ai_scorer,
    make_hybrid_matcher, product_document,
)
from baseline import COLOR_WORDS
from common import (
    DATA_DIR, PROJECT_DIR, choose_threshold, load_products, load_queries, normalize,
    read_csv, run,
)
from export_onnx import ONNX_PATH, SEARCH_ONNX_PATH
from search_eval import TEXT_WEIGHT, category_documents, search_scores

ASSETS_DIR = PROJECT_DIR / "app" / "assets"
# この点数より低い商品は仕様が食い違っているので、候補として見せない
CONFLICT_LINE = -0.5
# 境目は実際の注文の点数と同じ値になるので、わずかな計算誤差（0.000001ほど）で
# 判定が変わらないように、少しだけ下げておく
MARGIN = 0.0001
# 注文に混ざるかもしれない、変わった文字（単語一覧にない文字の処理を確かめる）
SPECIAL_CASES = [
    "", " ", "  二つの空白  ", "\t", "①②③㈱", "髙島﨑", "𠮷野家", "😀付箋", "👨‍👩‍👧",
    "Ａ４", "ｶﾞｷﾞｸﾞ", "é ü ñ", "한국어", "中文简体", "▁", "\u3000全角空白\u3000", "A\nB",
]


def write_json(name, value):
    with (ASSETS_DIR / name).open("w", encoding="utf-8") as f:
        json.dump(value, f, ensure_ascii=False, indent=1)


def make_tokenizer_cases(products):
    texts = [DOCUMENT_PREFIX + product_document(p) for p in products]
    for split in ("train", "val", "unseen_val"):
        for q in load_queries(split):
            texts += [q["text"], QUERY_PREFIX + normalize(q["text"])]
    tokenizer = Tokenizer.from_file(str(TUNED_DIR / "tokenizer.json"))
    tokenizer.no_padding()
    tokenizer.no_truncation()
    return [
        {"text": t, "ids": tokenizer.encode(t).ids}
        for t in dict.fromkeys(texts + SPECIAL_CASES)
    ]


def make_search_cases():
    """検索語ごとの、種類の点数を記録する。"""
    names, documents = zip(*category_documents())
    texts = [q["text"] for q in read_csv("search_val.csv") + read_csv("search_test.csv")]
    scores = search_scores(load_model(), documents, [normalize(t) for t in texts])
    return [
        {"text": t, "scores": {n: float(s) for n, s in zip(names, row)}}
        for t, row in zip(texts, scores)
    ]


def decide(score, threshold):
    """アプリでの扱いを決める。auto=自動で入力、review=人が候補から選ぶ、none=該当なし"""
    if score >= threshold:
        return "auto"
    return "review" if score > CONFLICT_LINE else "none"


def main():
    if not (ONNX_PATH.exists() and SEARCH_ONNX_PATH.exists()):
        sys.exit("[エラー] ONNXモデルがありません。先に export_onnx.py を実行してください。")
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(ONNX_PATH, ASSETS_DIR / "product-matcher.onnx")
    shutil.copyfile(SEARCH_ONNX_PATH, ASSETS_DIR / "product-search.onnx")
    shutil.copyfile(TUNED_DIR / "tokenizer.json", ASSETS_DIR / "tokenizer.json")
    shutil.copyfile(DATA_DIR / "products.csv", ASSETS_DIR / "products.csv")
    shutil.copyfile(DATA_DIR / "category_descriptions.csv",
                    ASSETS_DIR / "category_descriptions.csv")

    products = load_products()
    write_json("tokenizer_cases.json", make_tokenizer_cases(products))

    # Pythonの照合結果を記録する（境目は、いつもどおり通常のvalで決める）
    val, unseen = load_queries("val"), load_queries("unseen_val")
    scores = make_ai_scorer(load_model(TUNED_DIR), products, val + unseen)
    match = make_hybrid_matcher(products, scores, ai_weight=1.0)
    threshold = float(choose_threshold(run(match, val))) - MARGIN
    cases = []
    for name, queries in [("通常", val), ("未知の書き方", unseen)]:
        counts = Counter()
        for q in queries:
            ranking = match(q["text"])
            best = ranking[0][1]
            decision = decide(best, threshold)
            counts[decision] += 1
            cases.append({
                "text": q["text"], "score": best, "decision": decision,
                # 同点の商品は、どれを1位にしても正しいとみなす
                "bestCodes": [code for code, s in ranking if best - s < 1e-4],
            })
        print(f"{name}: 自動 {counts['auto']}件 / 人が確認 {counts['review']}件"
              f" / 該当なし {counts['none']}件")
    write_json("match_cases.json", cases)
    search_cases = make_search_cases()
    write_json("search_cases.json", search_cases)
    print(f"検索の確認用: {len(search_cases)}件")
    write_json("settings.json", {
        "threshold": threshold, "conflictLine": CONFLICT_LINE,
        "queryPrefix": QUERY_PREFIX, "documentPrefix": DOCUMENT_PREFIX,
        "searchTextWeight": TEXT_WEIGHT, "colorWords": COLOR_WORDS,
    })
    print(f"境目の点数: {threshold:.4f}\n保存先: {ASSETS_DIR}")


if __name__ == "__main__":
    main()
