"""検索で選ばれた結果の記憶を、どこまで「似た言葉」に効かせるかを決めるツール。

調べ方 : 検索語の半分を「覚えた言葉」とし、残りの検索がどう変わるかを見る（40回の平均）。
         あわせて、覚えた言葉の言い方を少し変えたもの（VARIANTS）に効くかも見る。
注意   : 検索語はすべて調整用として使う。実力を測るものではない。

使い方: python scripts/search_memory_eval.py
"""

import numpy as np

from ai_match import QUERY_PREFIX, embed, load_model
from common import normalize, read_csv
from search_eval import category_documents, search_scores

LINES = [0.86, 0.88, 0.90, 0.92, 0.94, 0.96]
REPEAT = 40
VARIANTS = {
    "サインするやつ": ["サインするもの", "サインするペン"], "貼るやつ": ["貼るもの", "貼る紙"],
    "留めるやつ": ["留めるもの", "紙を留めるやつ"], "印刷に使う": ["印刷に使うもの"],
    "字を書く": ["字を書くやつ", "文字を書くもの"], "はがきじゃない": ["はがきじゃないやつ"],
    "コピー紙": ["コピーの紙"], "パッチン": ["パッチンするやつ"], "ガッチャン": ["ガッチャンするやつ"],
    "プリンターの交換品": ["プリンターの交換部品"], "色ペン": ["色のペン"], "強調線": ["強調する線"],
    "メモを書く道具": ["メモを書くやつ"], "書類を送るときに入れる": ["書類を送るやつ"],
    "手紙を出す": ["手紙を出すやつ"], "穴を開けた書類をまとめて保管する": ["穴を開けた書類を入れる"],
    "2穴ファイル": ["2穴のファイル"], "棚に貼る名前シールを作る": ["名前シール"],
}


def rank(scores, answers):
    return min((scores > scores[a]).sum() for a in answers)


def add_memory(scores, similarity, memory, answers, line):
    """覚えた言葉に似ているほど、その種類の点数を上げる（アプリと同じ考え方）。"""
    bonus = np.zeros_like(scores)
    for i in memory:
        if similarity[i] > line:
            category = answers[i][0]
            bonus[category] = max(bonus[category], (similarity[i] - line) / (1 - line))
    return scores + bonus


def main():
    names, documents = zip(*category_documents())
    queries = [q for q in read_csv("search_val.csv") + read_csv("search_test.csv") if q["category"]]
    answers = [[names.index(c) for c in q["category"].split(";")] for q in queries]
    texts = [normalize(q["text"]) for q in queries]
    place = {q["text"]: i for i, q in enumerate(queries)}
    variants = [(place[k], normalize(w)) for k, words in VARIANTS.items() for w in words]
    variant_texts = [w for _, w in variants]

    model = load_model()
    vectors = embed(model, texts, QUERY_PREFIX)
    base, similarity = search_scores(model, documents, texts), vectors @ vectors.T
    variant_base = search_scores(model, documents, variant_texts)
    variant_similarity = embed(model, variant_texts, QUERY_PREFIX) @ vectors.T

    everything = range(len(queries))
    print(f"記憶なし: ほかの検索 {np.mean([rank(b, a) < 1 for b, a in zip(base, answers)]):.1%}"
          f" / 似た言葉 {np.mean([rank(b, answers[i]) < 1 for b, (i, _) in zip(variant_base, variants)]):.1%}"
          "（1番目が正解の割合）")
    for line in LINES:
        rng = np.random.default_rng(0)
        others = []
        for _ in range(REPEAT):
            order = rng.permutation(len(queries))
            memory, tests = order[:len(order) // 2], order[len(order) // 2:]
            others += [rank(add_memory(base[t], similarity[t], memory, answers, line), answers[t]) < 1
                       for t in tests]
        similar = [rank(add_memory(b, s, everything, answers, line), answers[i]) < 1
                   for b, s, (i, _) in zip(variant_base, variant_similarity, variants)]
        print(f"境目 {line:.2f}: ほかの検索 {np.mean(others):.1%} / 似た言葉 {np.mean(similar):.1%}")


if __name__ == "__main__":
    main()
