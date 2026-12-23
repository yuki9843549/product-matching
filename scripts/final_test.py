"""とっておいたテスト用データで、最後に一度だけ実力を測るツール。

比べる方法 : ルールだけ / AI（追加学習なし） / AI（追加学習あり）
             どれも仕様の照合を使い、型番がある注文はルールで処理する。
注意       : 「該当なし」の境目は、調整用（val）で決めたものをそのまま使う。
             結果を見てから設定を直すと実力が測れなくなるため、2回目は止まる。
出力       : output/final_test.csv        … 成績の表
             output/final_test_errors.csv … 追加学習ありのAIが間違えたもの

使い方: python scripts/final_test.py
"""

import csv
import sys

from ai_match import MODEL_DIR, TUNED_DIR, load_model, make_ai_scorer, make_hybrid_matcher
from common import (
    OUTPUT_DIR, choose_threshold, load_products, load_queries, run, summarize,
)

SPLITS = {"test": "これまでと同じ書き方", "unseen_test": "未知の書き方"}
METRICS = [
    ("overall", "全体の正解率"), ("top1", "1位が正解（商品ありのみ）"),
    ("top3", "3位以内に正解（同上）"), ("rejected", "該当なしを見抜けた"),
    ("wrong", "間違った商品を答えた"),
]


def write_csv(path, header, rows):
    with path.open("w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(header)
        writer.writerows(rows)


def main():
    result_path = OUTPUT_DIR / "final_test.csv"
    if result_path.exists():
        sys.exit(f"[中止] 最終テストは実施済みです。結果: {result_path}")
    if not (TUNED_DIR / "modules.json").exists():
        sys.exit("[エラー] 追加学習したモデルがありません。先に finetune.py を実行してください。")

    products, val = load_products(), load_queries("val")
    tests = {split: load_queries(split) for split in SPLITS}
    everything = val + [q for queries in tests.values() for q in queries]

    methods = {}
    for name, path, weight in [
        ("ルールだけ", MODEL_DIR, 0.0), ("AI（追加学習なし）", MODEL_DIR, 1.0),
        ("AI（追加学習あり）", TUNED_DIR, 1.0),
    ]:
        scores = make_ai_scorer(load_model(path), products, everything)
        methods[name] = make_hybrid_matcher(products, scores, weight)

    names = {p["code"]: p["name"] for p in products}
    table, errors = [], []
    thresholds = {n: choose_threshold(run(m, val)) for n, m in methods.items()}
    for split, label in SPLITS.items():
        queries = tests[split]
        results = {n: run(m, queries) for n, m in methods.items()}
        summary = {n: summarize(r, thresholds[n]) for n, r in results.items()}
        print(f"\n=== {label}（{len(queries)}件） ===")
        for i, name in enumerate(methods):
            print(f"  [{'ABC'[i]}] {name}")
        print("      A       B       C")
        for key, text in METRICS:
            values = [summary[n][key] for n in methods]
            print(" ".join(f"{v:7.1%}" for v in values) + f"  {text}")
            table.append([label, text, *(f"{v:.4f}" for v in values)])

        for r in results["AI（追加学習あり）"]:
            is_accepted = r["score"] >= thresholds["AI（追加学習あり）"]
            answer = r["answer"] if is_accepted else ""
            if answer != r["code"]:
                errors.append([
                    label, r["text"], names.get(r["code"], "該当なし"),
                    names.get(answer, "該当なし"), f"{r['score']:.3f}",
                ])

    OUTPUT_DIR.mkdir(exist_ok=True)
    write_csv(OUTPUT_DIR / "final_test_errors.csv",
              ["data", "text", "truth", "answer", "score"], errors)
    write_csv(result_path, ["data", "metric", *methods], table)
    print(f"\n保存先: {OUTPUT_DIR}")


if __name__ == "__main__":
    main()
