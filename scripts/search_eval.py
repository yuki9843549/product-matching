"""商品検索の「もしかして」が、正しい商品の種類を出せるかを測るツール。

検索語と、種類の名前・説明文（data/category_descriptions.csv）を比べ、近い順に並べる。
比べる方法 : A 部分一致（商品名に検索語がそのまま含まれるか）
             B 文字の近さ（種類の名前と説明文）
             C AI（種類の名前だけ。説明文なし）
             D AI＋文字の近さ（種類の名前と説明文）… アプリで使う方法
使うモデル : 追加学習していない元のモデル。追加学習したモデルは注文の照合に特化していて、
             普通の言葉での検索には向かなかった。
注意       : --final はテスト用データで一度だけ測る。結果があれば止まる。
出力       : --final のとき output/search_test.csv

使い方: python scripts/search_eval.py
        python scripts/search_eval.py --final
"""

import argparse
import csv
import sys

import numpy as np

from ai_match import DOCUMENT_PREFIX, QUERY_PREFIX, embed, load_model
from baseline import TextSimilarity
from common import OUTPUT_DIR, load_products, normalize, read_csv

TEXT_WEIGHT = 0.2       # 文字の近さを足す割合（valで決めた）
SHOW_COUNT = 3          # 「もしかして」に出す種類の数


def category_documents():
    """[(種類, AIに渡す文章), ...]"""
    return [(r["category"], normalize(f"{r['category']}。{r['description']}"))
            for r in read_csv("category_descriptions.csv")]


def text_scores(documents, texts):
    similarity = TextSimilarity(documents)
    table = np.zeros((len(texts), len(documents)))
    for row, text in zip(table, texts):
        for i, score in similarity.scores(text).items():
            row[i] = score
    return table


def ai_scores(model, documents, texts):
    return (embed(model, texts, QUERY_PREFIX)
            @ embed(model, documents, DOCUMENT_PREFIX).T)


def search_scores(model, documents, texts):
    """アプリで使う点数。"""
    return ai_scores(model, documents, texts) + TEXT_WEIGHT * text_scores(documents, texts)


def choose_line(scores, listed):
    """対象の検索語と対象外の検索語を、最もよく分けられる境目を選ぶ。"""
    top = scores.max(axis=1)
    lines = np.unique(top)
    balance = [(top[listed] >= x).mean() + (top[~listed] < x).mean() for x in lines]
    return float(lines[int(np.argmax(balance))])


def main():
    parser = argparse.ArgumentParser(description="商品検索の精度を測ります")
    parser.add_argument("--final", action="store_true", help="テスト用データで一度だけ測る")
    args = parser.parse_args()
    result_path = OUTPUT_DIR / "search_test.csv"
    if args.final and result_path.exists():
        sys.exit(f"[エラー] 最終確認は済んでいます: {result_path}")

    names, documents = zip(*category_documents())
    model = load_model()
    val = read_csv("search_val.csv")
    val_scores = search_scores(model, documents, [normalize(q["text"]) for q in val])
    line = choose_line(val_scores, np.array([bool(q["category"]) for q in val]))

    queries = read_csv("search_test.csv") if args.final else val
    texts = [normalize(q["text"]) for q in queries]
    listed = np.array([bool(q["category"]) for q in queries])
    products = load_products()
    partial = np.array([[any(t in normalize(p["name"]) for p in products if p["category"] == n)
                         for n in names] for t in texts], float)
    methods = {
        "A 部分一致": partial,
        "B 文字の近さ＋説明文": text_scores(documents, texts),
        "C AI（説明文なし）": ai_scores(model, [normalize(n) for n in names], texts),
        "D AI＋文字の近さ＋説明文": search_scores(model, documents, texts),
    }

    rows = []
    for name, scores in methods.items():
        # 正解が「書類」のように複数ある検索語は、どれか1つが出ればよい
        # 正解より点数の高い種類がいくつあるか（0なら1位）。点数0は「見つからない」
        ranks = np.array([
            min((s > s[names.index(c)]).sum() if s[names.index(c)] > 0 else 99
                for c in q["category"].split(";"))
            for q, s in zip(queries, scores) if q["category"]
        ])
        kinds = np.array([q["kind"] for q in queries if q["category"]])
        rows.append([name, f"{(ranks < 1).mean():.1%}", *[
            f"{(ranks[kinds == k] < SHOW_COUNT).mean():.1%}" for k in dict.fromkeys(kinds)]])
    head = ["方法", "1位が正解", *[f"{k}の{SHOW_COUNT}位以内" for k in dict.fromkeys(kinds)]]
    print(f"検索語 {listed.sum()}件（ほかに対象外 {(~listed).sum()}件）\n" + " / ".join(head))
    for row in rows:
        print("  ".join(row))

    top = scores.max(axis=1)
    print(f"\n境目 {line:.4f}: 対象の検索語で候補を出せた {(top[listed] >= line).mean():.1%}"
          + (f" / 対象外で何も出さなかった {(top[~listed] < line).mean():.1%}"
             if (~listed).any() else ""))
    print("\n--- Dで1位が違ったもの ---")
    for q, s in zip(queries, scores):
        order = [names[i] for i in np.argsort(-s)[:SHOW_COUNT]]
        if q["category"] and order[0] not in q["category"].split(";"):
            print(f"{q['text']} → {' / '.join(order)}（正解: {q['category']}）")
    if args.final:
        with result_path.open("w", encoding="utf-8-sig", newline="") as f:
            csv.writer(f).writerows([head, *rows])


if __name__ == "__main__":
    main()
