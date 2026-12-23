"""商品名から仕様（枚数・サイズ・メーカー名など）を取り出し、食い違いを調べる部品。

AIや文字の近さは「100枚」と「500枚」をほぼ同じと見なすので、はっきり決まる
仕様はここで正確に比べる。メーカー名と「油性」などの言葉は、人が辞書を作らず、
商品マスターに出てくる言葉をそのまま使う。直接実行すると、学習用データで正しく取り出せるかを確かめる。

使い方: python scripts/specs.py
"""

import re

from common import load_products, load_queries, normalize

# (仕様の種類, 取り出す形)。上から順に調べ、見つけた部分は文字列から消していく
PATTERNS = [
    ("寸法", r"(\d+)\s*[X*]\s*(\d+)\s*(?:MM)?"),
    ("とじ枚数", r"(\d+)\s*枚とじ"),
    ("枚数", r"(\d+)\s*(?:枚|シート)"),
    ("本数", r"(\d+)\s*本"),
    ("面数", r"(\d+)\s*面"),
    ("用紙", r"(?<![A-Z0-9])([AB]\d)(?![0-9])"),
    ("封筒", r"([長角]\d)"),
    ("長さ", r"(\d+(?:\.\d+)?)\s*(?:MM|ミリ)"),
    # 単位のない数字だけの語は、長さとみなす（「0.7」「30」など）
    ("長さ", r"(?<!\S)(\d+(?:\.\d+)?)(?!\S)"),
]


def extract_specs(text):
    """{仕様の種類: 値} を返す。例：「付箋 75×25MM 100枚」→ {寸法: 75X25, 枚数: 100}"""
    text = normalize(text)
    specs = {}
    for kind, pattern in PATTERNS:
        for m in re.finditer(pattern, text):
            specs.setdefault(kind, "X".join(m.groups()))
        text = re.sub(pattern, " ", text)
    return specs


class SpecChecker:
    """注文と全商品の仕様を比べて、食い違う商品を見つける。"""

    def __init__(self, products):
        self.makers = sorted({normalize(p["maker"]) for p in products})
        # 仕様のうち、数字の形に当てはまらない言葉（油性、標準など）を集める
        self.words = sorted({
            word for p in products for word in normalize(p["spec"]).split()
            if not extract_specs(word)
        })
        self.product_specs = [
            self.extract(f"{p['maker']} {p['spec']}") for p in products
        ]

    def extract(self, text):
        clean = normalize(text)
        specs = extract_specs(clean)
        for kind, words in [("メーカー", self.makers), ("種類", self.words)]:
            for word in words:
                if word in clean:
                    specs[kind] = word
        return specs

    def conflicts(self, text):
        """商品ごとに、食い違えばTrueを返す。注文に書かれていない仕様は調べない。"""
        query = self.extract(text)
        return [
            any(specs.get(kind) != value for kind, value in query.items())
            for specs in self.product_specs
        ]


def main():
    products = load_products()
    checker = SpecChecker(products)
    number = {p["code"]: i for i, p in enumerate(products)}
    print("種類の言葉（マスターから自動で収集）:", "、".join(checker.words))
    print("例:", checker.extract("ルリビタ文具 ふせん 75*25 100枚入 黄"))
    print("例:", checker.extract("ﾎﾞｰﾙPEN 水性 0.7 10本ｾｯﾄ 赤"))

    checked, wrong = 0, []
    for q in load_queries("train"):
        if q["code"] and "型番なし" in q["kinds"]:
            checked += 1
            if checker.conflicts(q["text"])[number[q["code"]]]:
                wrong.append(q["text"])
    print(f"\n正解の商品と仕様が合うか: {checked - len(wrong)}/{checked}件")
    for text in wrong[:10]:
        print(f"  合わない: {text} … {checker.extract(text)}")
    if not wrong:
        print("仕様の取り出しに成功しました！")


if __name__ == "__main__":
    main()
