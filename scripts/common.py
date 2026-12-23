"""照合の各方法で共通して使う、データの読み込みと評価。

どの方法も「1件の文字列 → [(商品コード, 点数), ...]（点数の高い順）」を返す関数に
そろえる。こうすると、ルールでもAIでも同じ物差しで比べられる。
"""

import csv
import sys
import unicodedata
from collections import defaultdict
from pathlib import Path

PROJECT_DIR = Path(__file__).resolve().parent.parent
DATA_DIR = PROJECT_DIR / "data"
OUTPUT_DIR = PROJECT_DIR / "output"


# ===== 1. 読み込みと文字の統一 =====
def read_csv(name):
    path = DATA_DIR / name
    if not path.exists():
        sys.exit(f"[エラー] {path} がありません。先に make_data.py を実行してください。")
    with path.open("r", encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def load_products():
    return read_csv("products.csv")


def load_queries(split):
    return read_csv(f"queries_{split}.csv")


def normalize(text):
    """半角カナ→全角カナ、全角英数→半角英数、小文字→大文字にそろえる。"""
    text = unicodedata.normalize("NFKC", text).upper().replace("×", "X")
    return " ".join(text.replace("/", " ").split())


# ===== 2. 評価 =====
def choose_threshold(results):
    """正しく処理できる件数が最も多くなる、点数の境目を選ぶ。

    境目より低い点数の答えは「該当なし」として扱う。
    """
    # 境目を下げると、点数の高い順に「商品あり」と答える件数が増えていく
    ordered = sorted(results, key=lambda r: -r["score"])
    right = sum(not r["code"] for r in ordered)     # 全部「該当なし」と答えた場合
    best = (right, float("inf"))
    for i, r in enumerate(ordered):
        right += (r["code"] == r["answer"]) - (not r["code"])
        is_last_of_score = i + 1 == len(ordered) or ordered[i + 1]["score"] < r["score"]
        if is_last_of_score and right > best[0]:
            best = (right, r["score"])
    return best[1]


def run(match, queries):
    """全件を照合し、1位の答えと点数、3位以内に正解があるかを記録する。"""
    results = []
    for q in queries:
        ranking = match(q["text"])
        results.append({
            **q,
            "answer": ranking[0][0], "score": ranking[0][1],
            "in_top3": q["code"] in [code for code, _ in ranking[:3]],
        })
    return results


def summarize(results, threshold):
    """成績をまとめる。実務での意味が分かるように、結果を分けて数える。"""
    listed = [r for r in results if r["code"]]
    unlisted = [r for r in results if not r["code"]]
    accepted = [r for r in results if r["score"] >= threshold]
    wrong = [r for r in accepted if r["code"] != r["answer"]]
    correct = len(accepted) - len(wrong)
    rejected = sum(r["score"] < threshold for r in unlisted)

    by_kind = defaultdict(list)
    for r in listed:
        for kind in r["kinds"].split(";"):
            if kind:
                by_kind[kind].append(r["code"] == r["answer"])
    return {
        "top1": sum(r["code"] == r["answer"] for r in listed) / len(listed),
        "top3": sum(r["in_top3"] for r in listed) / len(listed),
        "overall": (correct + rejected) / len(results),
        "wrong": len(wrong) / len(results),
        "rejected": rejected / len(unlisted),
        "by_kind": {k: sum(v) / len(v) for k, v in by_kind.items()},
        "kind_counts": {k: len(v) for k, v in by_kind.items()},
    }


def print_table(summaries):
    """方法ごとの成績を、縦に並べて表示する。"""
    rows = [
        ("1位が正解（商品ありのみ）", "top1"),
        ("3位以内に正解（同上）", "top3"),
        ("該当なしを見抜けた", "rejected"),
        ("全体の正解率", "overall"),
        ("間違った商品を答えた", "wrong"),
    ]
    names = list(summaries)
    for i, name in enumerate(names):
        print(f"  [{'ABCDEFGH'[i]}] {name}")
    print("\n" + " ".join(f"{'ABCDEFGH'[i]:>7}" for i in range(len(names))))
    for label, key in rows:
        print(" ".join(f"{summaries[n][key]:7.1%}" for n in names) + f"  {label}")

    print("\n--- 表記ゆれの種類ごとの「1位が正解」 ---")
    first = summaries[names[0]]
    for kind, count in sorted(first["kind_counts"].items(), key=lambda x: -x[1]):
        print(" ".join(f"{summaries[n]['by_kind'][kind]:7.1%}" for n in names)
              + f"  {kind}（{count}件）")
