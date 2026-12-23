"""学習済みのAIモデル（追加学習なし）で照合し、ルールだけの方法と比べるツール。

使うモデル : cl-nagoya/ruri-v3-30m（日本語の文章を256個の数値に変えるモデル、Apache 2.0）
比べる方法 : A ルール（型番なしの注文は、文字の近さで比べる）
             B Aに、仕様（枚数・サイズ・メーカー名など）の照合を追加
             C Bの「文字の近さ」をAIに替えたもの
             D 文字の近さとAIを半分ずつ混ぜたもの
             （BとC・Dの違いはAIの有無だけなので、差がそのままAIの効果になる）
注意       : 初回だけインターネットからモデルを取得し、models/ に保存する。
             2回目からはネットにつながずに動く。
出力       : output/ai_errors_<評価データ>.csv … 方法Dが間違えたものの一覧

使い方: python scripts/ai_match.py
        python scripts/ai_match.py --split unseen_val   … 未知の書き方で測る
        python scripts/ai_match.py --split unseen_val --tuned   … 追加学習後のモデルで測る
"""

import argparse
import csv
import os
import time

import numpy as np

from baseline import (
    COLOR_WORDS, TO_COLOR, TextSimilarity, find_models, make_matcher,
)
from common import (
    OUTPUT_DIR, PROJECT_DIR, choose_threshold, load_products, load_queries,
    normalize, print_table, run, summarize,
)
from specs import SpecChecker

MODEL_NAME = "cl-nagoya/ruri-v3-30m"
MODEL_DIR = PROJECT_DIR / "models" / "ruri-v3-30m"
TUNED_DIR = PROJECT_DIR / "models" / "ruri-v3-30m-tuned"        # 追加学習したモデル
QUERY_PREFIX, DOCUMENT_PREFIX = "検索クエリ: ", "検索文書: "   # モデルが決めている合図の言葉
AI_WEIGHT = 0.5         # 方法Dで、AIの点数と文字の近さを混ぜる割合


# ===== 1. モデルの準備 =====
def load_model(path=MODEL_DIR):
    """保存済みのモデルを読む。なければ取得して保存する。"""
    is_saved = (path / "modules.json").exists()
    if is_saved:
        os.environ["HF_HUB_OFFLINE"] = "1"      # ネットにつながない設定
    from sentence_transformers import SentenceTransformer

    if is_saved:
        return SentenceTransformer(str(path), device="cpu")
    print(f"モデルを取得しています（初回だけ）: {MODEL_NAME}")
    model = SentenceTransformer(MODEL_NAME, device="cpu")
    model.save(str(path))
    return model


def embed(model, texts, prefix):
    """文章を、意味を表す数値の並び（長さ1のベクトル）に変える。"""
    return np.asarray(model.encode(
        [prefix + t for t in texts],
        batch_size=64, normalize_embeddings=True, show_progress_bar=False,
    ))


# ===== 2. 照合の方法 =====
def expand_colors(text):
    """「BK」→「ブラック」のように、色の言い換えだけを辞書でそろえる。"""
    words = [TO_COLOR.get(w, w) for w in text.split()]
    return " ".join(words), next((w for w in words if w in COLOR_WORDS), "")


def product_document(p):
    """商品をAIに渡す文章にする。型番は意味を持たない記号なので除く。"""
    return normalize(" ".join([p["maker"], p["category"], p["spec"], p["color"]]))


def make_ai_scorer(model, products, queries):
    """{文字列: 全商品との意味の近さ} を、まとめて計算しておく。"""
    documents = [product_document(p) for p in products]
    texts = [expand_colors(normalize(q["text"]))[0] for q in queries]
    product_vectors = embed(model, documents, DOCUMENT_PREFIX)
    query_vectors = embed(model, texts, QUERY_PREFIX)
    # 長さ1のベクトルどうしの掛け算が、向きの近さ（コサイン類似度）になる
    table = query_vectors @ product_vectors.T
    return {q["text"]: row for q, row in zip(queries, table)}


def make_hybrid_matcher(products, ai_scores, ai_weight, use_spec=True):
    """型番があればルール、なければ文字の近さとAIで照合する。

    ai_weight: AIの割合。0なら文字の近さだけ、1ならAIだけ。
    use_spec : 仕様が食い違う商品を、候補から外すかどうか。
    """
    rule = make_matcher(products, use_model=True, use_color=True)
    documents = [product_document(p) for p in products]
    similarity = TextSimilarity(documents)
    checker = SpecChecker(products)

    def match(text):
        clean, color = expand_colors(normalize(text))
        if find_models(clean):
            ranking = rule(text)
            # 型番が一致すれば点数は1を超える。一致しなければ「該当なし」とする
            is_hit = ranking[0][1] >= 1
            return ranking if is_hit else [(code, -1.0) for code, _ in ranking]

        scores = ai_weight * ai_scores[text]
        for i, s in similarity.scores(clean).items():
            scores[i] += (1 - ai_weight) * s
        if color:
            different = [bool(p["color"]) and p["color"] != color for p in products]
            scores = scores - 0.3 * np.array(different)
        if use_spec:
            # 食い違う商品は点数を大きく下げる。全商品が食い違えば「該当なし」になる
            scores = scores - 2.0 * np.array(checker.conflicts(clean))
        order = np.argsort(-scores)[:10]
        return [(products[i]["code"], float(scores[i])) for i in order]

    return match


# ===== 3. 全体の流れ =====
def main():
    parser = argparse.ArgumentParser(description="ルールとAIの照合を比べます")
    parser.add_argument("--split", default="val", choices=["val", "unseen_val"])
    parser.add_argument("--tuned", action="store_true", help="追加学習したモデルを使う")
    args = parser.parse_args()
    if args.tuned and not (TUNED_DIR / "modules.json").exists():
        raise SystemExit("[エラー] 追加学習したモデルがありません。先に finetune.py を実行してください。")

    products = load_products()
    val_queries, queries = load_queries("val"), load_queries(args.split)
    model = load_model(TUNED_DIR if args.tuned else MODEL_DIR)
    started = time.time()
    ai_scores = make_ai_scorer(model, products, val_queries + queries)
    seconds = time.time() - started
    print(f"商品 {len(products)}件と注文を数値に変換: {seconds:.1f}秒")
    print(f"評価データ: {args.split}（{len(queries)}件）\n")

    methods = {
        "ルール": make_hybrid_matcher(products, ai_scores, 0.0, use_spec=False),
        "ルール＋仕様の照合": make_hybrid_matcher(products, ai_scores, 0.0),
        "AI＋仕様の照合": make_hybrid_matcher(products, ai_scores, 1.0),
        "AI＋文字の近さ＋仕様の照合": make_hybrid_matcher(products, ai_scores, AI_WEIGHT),
    }
    summaries, no_model = {}, {}
    for name, match in methods.items():
        # 「該当なし」の境目は、いつも通常のvalで決める（未知のデータに合わせない）
        threshold = choose_threshold(run(match, val_queries))
        results = run(match, queries)
        summaries[name] = summarize(results, threshold)
        no_model[name] = summarize(
            [r for r in results if "型番なし" in r["kinds"]], threshold
        )
    print_table(summaries)

    print("\n--- 型番なしの注文だけの成績 ---")
    for label, key in [("1位が正解", "top1"), ("3位以内に正解", "top3"),
                       ("該当なしを見抜けた", "rejected"), ("全体の正解率", "overall"),
                       ("間違った商品を答えた", "wrong")]:
        print(" ".join(f"{no_model[n][key]:7.1%}" for n in methods) + f"  {label}")

    # 最後の方法が間違えたものを保存する
    names = {p["code"]: p["name"] for p in products}
    errors = []
    for r in results:
        answer = r["answer"] if r["score"] >= threshold else ""
        if answer != r["code"]:
            errors.append([
                r["text"], names.get(r["code"], "該当なし"),
                names.get(answer, "該当なし"), f"{r['score']:.3f}", r["kinds"],
            ])
    OUTPUT_DIR.mkdir(exist_ok=True)
    path = OUTPUT_DIR / f"ai_errors_{args.split}.csv"
    with path.open("w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["text", "truth", "answer", "score", "kinds"])
        writer.writerows(errors)
    print(f"\n{name}の間違い: {len(errors)}件\n保存先: {path}")


if __name__ == "__main__":
    main()
