"""AIを使わない照合の成績を測り、比較の基準（ベースライン）にするツール。

比べる方法 : A 文字の近さだけ / B 型番のルールを追加 / C 色の言い換え辞書も追加
注意       : 調整用（val）で測る。テスト用（test）は最後まで使わない。
出力       : output/baseline_errors.csv … 一番良い方法が間違えたものの一覧

使い方: python scripts/baseline.py
"""

import csv
import math
import re
from collections import Counter, defaultdict

from common import (
    OUTPUT_DIR, choose_threshold, load_products, load_queries, normalize,
    print_table, run, summarize,
)

# 色の言い換え辞書（人が用意するもの）
COLOR_WORDS = {
    "ブラック": ["黒", "BK", "K"], "シアン": ["C", "CY"], "マゼンタ": ["M", "MG"],
    "イエロー": ["黄", "Y", "YE"], "レッド": ["赤", "RED"], "ブルー": ["青", "BL"],
    "ピンク": ["桃", "PK"], "グリーン": ["緑", "GR"], "グレー": ["灰", "灰色"],
    "ホワイト": ["白", "WH"], "クラフト": ["茶", "茶色"], "クリア": ["透明", "CL"],
}
TO_COLOR = {word: color for color, words in COLOR_WORDS.items() for word in words}

# 型番らしい文字列（英字2～3文字＋数字3～4文字。読み間違いも考えて広めに拾う）
MODEL_PATTERN = re.compile(
    r"(?<![A-Z0-9])([A-Z0-9]{2,3})[- ]?[0-9OIBSZ]{3,4}(?:H|XL)?"
    r"(?![A-Z0-9.]|枚|本|面|シート|ミリ)"      # 「BK 100枚」の 100 は枚数なので除く
)
LOOKALIKE = str.maketrans("OIBSZ", "01852")


# ===== 1. 文字の近さ（文字2-gramのTF-IDF） =====
def bigrams(text):
    """「トナー」→ ト, ナ, ー, トナ, ナー のように細かく分ける。"""
    words = text.replace("-", "").split()
    return Counter(
        g for w in words for g in [*w, *(w[i:i + 2] for i in range(len(w) - 1))]
    )


class TextSimilarity:
    """珍しい文字の一致ほど重く数えて、文字列どうしの近さを0～1で表す。"""

    def __init__(self, texts):
        grams = [bigrams(t) for t in texts]
        seen = Counter(g for gram in grams for g in gram)
        self.weight = {g: math.log(len(texts) / n) + 1 for g, n in seen.items()}
        self.unknown = math.log(len(texts)) + 1
        self.index = defaultdict(list)          # 文字の並び → それを含む商品
        for i, gram in enumerate(grams):
            for g, value in self.vector(gram).items():
                self.index[g].append((i, value))

    def vector(self, gram):
        values = {g: n * self.weight.get(g, self.unknown) for g, n in gram.items()}
        length = math.sqrt(sum(v * v for v in values.values())) or 1
        return {g: v / length for g, v in values.items()}

    def scores(self, text):
        totals = defaultdict(float)
        for g, value in self.vector(bigrams(text)).items():
            for i, product_value in self.index.get(g, []):
                totals[i] += value * product_value
        return totals


# ===== 2. 照合の方法 =====
def fold_model(text):
    """型番を比べるために、記号を除き、見間違えやすい文字をそろえる。"""
    return re.sub(r"[- ]", "", text).translate(LOOKALIKE)


def find_models(text):
    """文字列の中から、型番らしい部分をすべて取り出す。"""
    found = []
    for m in MODEL_PATTERN.finditer(text):
        prefix = m.group(1)
        # 「B5 1000」のような用紙サイズ＋数字や、数字だけのものは型番ではない
        is_paper_size = re.fullmatch(r"[AB]\d", prefix) and "-" not in m.group(0)
        if any(c.isalpha() for c in prefix) and not is_paper_size:
            found.append(fold_model(m.group(0)))
    return found


def make_matcher(products, use_model=False, use_color=False):
    similarity = TextSimilarity([normalize(p["name"]) for p in products])
    codes = [p["code"] for p in products]
    models = defaultdict(list)
    for i, p in enumerate(products):
        models[fold_model(p["model"])].append(i)

    def match(text):
        text = normalize(text)
        color = ""
        if use_color:
            words = [TO_COLOR.get(w, w) for w in text.split()]
            color = next((w for w in words if w in COLOR_WORDS), "")
            text = " ".join(words)
        scores = similarity.scores(text)

        if use_model:
            found = find_models(text)
            hits = [i for m in found for i in models.get(m, [])]
            if hits:                    # 型番が一致した商品を大きく優先する
                for i in hits:
                    scores[i] = scores.get(i, 0) + 1
            elif found:                 # 型番があるのにマスターにない → 点数を下げる
                scores = {i: s * 0.5 for i, s in scores.items()}
        if color:
            for i in scores:
                if products[i]["color"] and products[i]["color"] != color:
                    scores[i] -= 0.3    # 色が違う商品の点数を下げる
        ranking = sorted(scores.items(), key=lambda x: -x[1])[:10]
        return [(codes[i], s) for i, s in ranking] or [("", 0.0)]

    return match


# ===== 3. 全体の流れ =====
def main():
    products, queries = load_products(), load_queries("val")
    methods = {
        "文字の近さだけ": make_matcher(products),
        "＋ 型番のルール": make_matcher(products, use_model=True),
        "＋ 型番のルール ＋ 色の辞書": make_matcher(products, True, True),
    }
    print(f"商品 {len(products)}件に対して、調整用の {len(queries)}件を照合します。\n")

    summaries = {}
    for name, match in methods.items():
        results = run(match, queries)
        threshold = choose_threshold(results)
        summaries[name] = summarize(results, threshold)
    print_table(summaries)

    # 最後の方法が間違えたものを保存する
    names = {p["code"]: p["name"] for p in products}
    OUTPUT_DIR.mkdir(exist_ok=True)
    path = OUTPUT_DIR / "baseline_errors.csv"
    errors = []
    for r in results:
        answer = r["answer"] if r["score"] >= threshold else ""
        if answer != r["code"]:
            errors.append([
                r["text"], names.get(r["code"], "該当なし"),
                names.get(answer, "該当なし"), f"{r['score']:.3f}", r["kinds"],
            ])
    with path.open("w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["text", "truth", "answer", "score", "kinds"])
        writer.writerows(errors)
    print(f"\n{name}の間違い: {len(errors)}件\n保存先: {path}")


if __name__ == "__main__":
    main()
