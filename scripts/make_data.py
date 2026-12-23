"""架空の商品マスターと、表記ゆれのある商品名データを作るツール。

出力 : data/products.csv       … 自社の商品マスター（正しい商品名）
       data/queries_train.csv  … 学習用の表記ゆれデータ
       data/queries_val.csv    … 調整用
       data/queries_test.csv   … 最後に実力を測る用
注意 : メーカー名・型番はすべて架空。標準ライブラリだけで動く。
       出力がすでにあれば止まる。作り直すときは --overwrite を付ける。

使い方: python scripts/make_data.py
"""

import argparse
import csv
import itertools
import random
import re
import sys
import unicodedata
from collections import Counter, defaultdict
from pathlib import Path

PROJECT_DIR = Path(__file__).resolve().parent.parent
DATA_DIR = PROJECT_DIR / "data"

# ===== 1. 設定 =====
QUERIES_PER_PRODUCT = 5
UNLISTED_RATE = 0.15                                 # マスターに載せない商品の割合
SPLIT_RATE = {"train": 0.70, "val": 0.15, "test": 0.15}

PRINT_MAKERS = ["ミヤマリス電機", "カゼノオ精機", "ソラノハ事務機", "ユキワリテック"]
OFFICE_MAKERS = ["ルリビタ文具", "コモレビ紙工", "ホシクズ工業", "ツムギノート"]

# 商品の種類。sets=作る組の数、attrs=仕様の選択肢、colors=同じ型番で作る色
CATEGORIES = [
    {"name": "トナーカートリッジ", "makers": PRINT_MAKERS, "sets": 75, "attrs": [],
     "colors": [["ブラック", "シアン", "マゼンタ", "イエロー"], ["ブラック"]]},
    {"name": "インクカートリッジ", "makers": PRINT_MAKERS, "sets": 60, "attrs": [],
     "colors": [["ブラック", "シアン", "マゼンタ", "イエロー"]]},
    {"name": "ドラムユニット", "makers": PRINT_MAKERS, "sets": 40, "attrs": [],
     "colors": [[]]},
    {"name": "ボールペン", "makers": OFFICE_MAKERS, "sets": 45,
     "attrs": [["油性", "水性", "ゲル"], ["0.38mm", "0.5mm", "0.7mm"], ["1本", "10本入"]],
     "colors": [["ブラック", "レッド", "ブルー"]]},
    {"name": "蛍光ペン", "makers": OFFICE_MAKERS, "sets": 12,
     "attrs": [["太字", "細字"], ["1本", "10本入"]],
     "colors": [["イエロー", "ピンク", "グリーン"]]},
    {"name": "付箋", "makers": OFFICE_MAKERS, "sets": 30,
     "attrs": [["75×75mm", "75×25mm", "50×15mm"], ["100枚", "500枚"]],
     "colors": [["イエロー", "ピンク", "ブルー"]]},
    {"name": "クリアホルダー", "makers": OFFICE_MAKERS, "sets": 18,
     "attrs": [["A4", "A5", "B5"], ["10枚", "100枚"]],
     "colors": [["クリア", "ブルー", "ピンク"]]},
    {"name": "リングファイル", "makers": OFFICE_MAKERS, "sets": 30,
     "attrs": [["A4", "B5"], ["20mm", "30mm", "50mm"]],
     "colors": [["ブルー", "グレー", "ブラック"]]},
    {"name": "コピー用紙", "makers": OFFICE_MAKERS, "sets": 40,
     "attrs": [["A3", "A4", "B4", "B5"], ["標準", "高白色"], ["500枚", "2500枚"]],
     "colors": [[]]},
    {"name": "ラベルシート", "makers": OFFICE_MAKERS, "sets": 40,
     "attrs": [["A4"], ["10面", "12面", "24面", "44面"], ["20枚", "100枚", "500枚"]],
     "colors": [[]]},
    {"name": "封筒", "makers": OFFICE_MAKERS, "sets": 24,
     "attrs": [["長3", "角2", "角3"], ["100枚", "1000枚"]],
     "colors": [["ホワイト", "クラフト"]]},
    {"name": "ホチキス", "makers": OFFICE_MAKERS, "sets": 12,
     "attrs": [["20枚とじ", "40枚とじ", "70枚とじ"]],
     "colors": [["ブルー", "ブラック", "ホワイト"]]},
]

# 言い換え（取引先が書きそうな別の呼び方）
CATEGORY_WORDS = {
    "トナーカートリッジ": ["トナー", "トナーCT"],
    "インクカートリッジ": ["インク", "インクタンク"],
    "ドラムユニット": ["ドラム", "感光体ユニット"],
    "ボールペン": ["BP", "ボールPEN"],
    "蛍光ペン": ["マーカー", "ラインマーカー"],
    "付箋": ["ふせん", "スティッキーノート"],
    "クリアホルダー": ["クリアファイル", "クリヤーホルダー"],
    "リングファイル": ["リングバインダー", "バインダー"],
    "コピー用紙": ["PPC用紙", "コピーペーパー"],
    "ラベルシート": ["ラベル用紙", "シール用紙"],
    "封筒": ["ふうとう", "エンベロープ"],
    "ホチキス": ["ステープラー", "ホッチキス"],
}
COLOR_WORDS = {
    "ブラック": ["黒", "BK", "K"], "シアン": ["C", "CY"], "マゼンタ": ["M", "MG"],
    "イエロー": ["黄", "Y", "YE"], "レッド": ["赤", "RED"], "ブルー": ["青", "BL"],
    "ピンク": ["桃", "PK"], "グリーン": ["緑", "GR"], "グレー": ["灰", "灰色"],
    "ホワイト": ["白", "WH"], "クラフト": ["茶", "茶色"], "クリア": ["透明", "CL"],
}
OTHER_WORDS = {
    "油性": ["油"], "ゲル": ["ジェル", "ゲルインク"], "太字": ["太"], "細字": ["細"],
    "標準": ["普通", "スタンダード"], "高白色": ["ホワイトタイプ", "高白"],
}

# 読み間違えやすい文字の組（FAXや手入力を想定）
CONFUSABLE = [("0", "O"), ("1", "I"), ("8", "B"), ("5", "S"), ("2", "Z")]
SWAP = {a: b for pair in CONFUSABLE for a, b in (pair, pair[::-1])}


# ===== 2. 型番 =====
def fold_model(model):
    """見間違い・大文字小文字・ハイフンの違いをなくした形にする。"""
    text = model.upper().replace("-", "")
    for digit, letter in CONFUSABLE:
        text = text.replace(letter, digit)
    return text


def make_model(rng, used):
    """架空の型番を作る。見間違えても、別の商品と同じにならないものだけを使う。"""
    while True:
        prefix = "".join(rng.choices("ABCDEFGHKLMNPRSTVWX", k=rng.choice([2, 3])))
        number = "".join(rng.choices("0123456789", k=rng.choice([3, 4])))
        model = f"{prefix}-{number}{rng.choice(['', '', 'H', 'XL'])}"
        if fold_model(model) not in used:
            used.add(fold_model(model))
            return model


# ===== 3. 商品を作る =====
def make_products(rng):
    """商品のリストを作る。familyが同じものは、型番が同じ色違い。"""
    products, used, family = [], set(), 0
    for category in CATEGORIES:
        specs = list(itertools.product(category["makers"], *category["attrs"]))
        if category["attrs"]:
            specs = rng.sample(specs, min(category["sets"], len(specs)))
        else:
            specs = [rng.choice(specs) for _ in range(category["sets"])]
        for maker, *attrs in specs:
            model = make_model(rng, used)
            colors = rng.choice(category["colors"]) or [""]
            for color in colors:
                products.append({
                    "family": family, "maker": maker, "category": category["name"],
                    "model": model, "attrs": attrs, "color": color,
                    "has_variants": len(colors) > 1,
                })
            family += 1
    return products


def product_name(p):
    return " ".join(
        x for x in [p["maker"], p["category"], p["model"], *p["attrs"], p["color"]] if x
    )


# ===== 4. 表記ゆれを作る =====
def make_half_kana_table():
    """「カ」→「ｶ」、「ガ」→「ｶﾞ」のような変換表を作る。"""
    table = {}
    for code in range(0xFF61, 0xFFA0):
        half = chr(code)
        table.setdefault(unicodedata.normalize("NFKC", half), half)
        for mark in "ﾞﾟ":
            full = unicodedata.normalize("NFKC", half + mark)
            if len(full) == 1:
                table[full] = half + mark
    return table


HALF_KANA = make_half_kana_table()


def to_half_kana(text):
    return "".join(HALF_KANA.get(c, c) for c in text)


def to_full_width(text):
    return "".join(chr(ord(c) + 0xFEE0) if "!" <= c <= "~" else c for c in text)


def attr_words(value):
    """仕様の書き方の候補を返す。"""
    if value in OTHER_WORDS:
        return OTHER_WORDS[value]
    if "×" in value:
        return [value.replace("×", "x"), value.replace("×", "*").removesuffix("mm")]
    if value.endswith("mm"):
        return [value.removesuffix("mm"), value.replace("mm", "ミリ")]
    if value.endswith("本入"):
        return [value.removesuffix("入"), value.replace("本入", "本セット")]
    if re.fullmatch(r"\d+枚", value):
        return [value + "入", value.replace("枚", "シート")]
    if re.fullmatch(r"[AB]\d", value):
        return [value + "判", value + "サイズ"]
    return [value]


def make_query(p, no_model_level, rng):
    """1つの商品から、表記ゆれのある商品名を1つ作る。(文字列, ゆれの種類) を返す。

    no_model_level: 0=型番は省けない、1=メーカー名があれば省ける、2=両方省ける
    """
    kinds = set()
    use_model = no_model_level == 0 or rng.random() > 0.4
    if not use_model:
        kinds.add("型番なし")

    # 省略：残りの情報だけで商品が1つに決まる場合に限って省く
    keep_maker = (rng.random() < 0.4) or (not use_model and no_model_level < 2)
    keep_category = not use_model or rng.random() < 0.8
    attrs = [a for a in p["attrs"] if not use_model or rng.random() < 0.6]
    keep_color = p["color"] and (p["has_variants"] or not use_model or rng.random() < 0.5)
    if not keep_maker or not keep_category or len(attrs) < len(p["attrs"]):
        kinds.add("省略")

    def reword(value, words):
        if rng.random() < 0.5:
            new = rng.choice(words)
            if new != value:
                kinds.add("言い換え")
            return new
        return value

    parts = []
    if keep_maker:
        parts.append(p["maker"])
    if keep_category:
        parts.append(reword(p["category"], CATEGORY_WORDS[p["category"]]))
    if use_model:
        model = p["model"]
        spots = [i for i, c in enumerate(model) if c in SWAP]
        if spots and rng.random() < 0.2:
            i = rng.choice(spots)
            model = model[:i] + SWAP[model[i]] + model[i + 1:]
            kinds.add("読み間違い")
        if rng.random() < 0.4:
            model = model.replace("-", rng.choice(["", " "]))
            kinds.add("記号")
        if rng.random() < 0.2:
            model = model.lower()
            kinds.add("記号")
        parts.append(model)
    parts += [reword(a, attr_words(a)) for a in attrs]
    if keep_color:
        parts.append(reword(p["color"], COLOR_WORDS[p["color"]]))

    if len(parts) > 1 and rng.random() < 0.4:
        before = parts[:]
        rng.shuffle(parts)
        if parts != before:
            kinds.add("語順")

    text = rng.choice([" ", " ", "　", "/"]).join(parts)
    if rng.random() < 0.3 and to_half_kana(text) != text:
        text = to_half_kana(text)
        kinds.add("半角カナ")
    if rng.random() < 0.2:
        text = to_full_width(text)
        kinds.add("全角")
    return text, kinds


def no_model_levels(products):
    """型番なしでも1つに決まる商品かどうかを、全商品と見比べて調べる。"""
    def key(p, with_maker):
        return (p["category"], *p["attrs"], p["color"], p["maker"] if with_maker else "")

    with_maker = Counter(key(p, True) for p in products)
    without_maker = Counter(key(p, False) for p in products)
    levels = []
    for p in products:
        if not p["attrs"] or with_maker[key(p, True)] > 1:
            levels.append(0)
        else:
            levels.append(2 if without_maker[key(p, False)] == 1 else 1)
    return levels


# ===== 5. 保存 =====
def write_csv(path, fields, rows):
    try:
        with path.open("w", encoding="utf-8-sig", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=fields)
            writer.writeheader()
            writer.writerows(rows)
    except PermissionError:
        sys.exit(f"[エラー] 保存できません。Excelで開いていたら閉じてください: {path}")


# ===== 6. 全体の流れ =====
def main():
    parser = argparse.ArgumentParser(description="架空の商品データを作ります")
    parser.add_argument("--seed", type=int, default=0, help="乱数の種")
    parser.add_argument("--overwrite", action="store_true", help="前の結果を作り直す")
    args = parser.parse_args()
    if (DATA_DIR / "products.csv").exists() and not args.overwrite:
        sys.exit(f"[中止] すでにあります: {DATA_DIR}\n  作り直すには --overwrite を付けてください。")

    rng = random.Random(args.seed)
    products = make_products(rng)
    levels = no_model_levels(products)

    # 色違いが別の用途に分かれないよう、型番（family）ごとに振り分ける
    families = sorted({p["family"] for p in products})
    rng.shuffle(families)
    unlisted = set(rng.sample(families, round(len(families) * UNLISTED_RATE)))
    split_of = {}
    for group in ([f for f in families if f not in unlisted],
                  [f for f in families if f in unlisted]):
        train_end = round(len(group) * SPLIT_RATE["train"])
        val_end = train_end + round(len(group) * SPLIT_RATE["val"])
        for i, family in enumerate(group):
            split_of[family] = (
                "train" if i < train_end else "val" if i < val_end else "test"
            )

    master = []
    queries = defaultdict(list)
    answers = {}                    # 同じ文字列に、違う正解が付かないかを確かめる
    for p, level in zip(products, levels):
        code = ""                   # 空文字 = マスターに該当なし
        if p["family"] not in unlisted:
            code = f"P{len(master) + 1:05d}"
            master.append({
                "code": code, "name": product_name(p), "maker": p["maker"],
                "category": p["category"], "model": p["model"],
                "spec": " ".join(p["attrs"]), "color": p["color"],
            })
        identity = (p["family"], p["color"])
        for _ in range(QUERIES_PER_PRODUCT):
            text, kinds = make_query(p, level, rng)
            if answers.setdefault(text, identity) != identity:
                sys.exit(f"[エラー] 正解が2つある文字列ができました: {text}")
            queries[split_of[p["family"]]].append({
                "text": text, "code": code, "kinds": ";".join(sorted(kinds)),
            })

    DATA_DIR.mkdir(exist_ok=True)
    write_csv(DATA_DIR / "products.csv", list(master[0]), master)
    print(f"商品マスター: {len(master)}件")
    for split in SPLIT_RATE:
        rows = queries[split]
        rng.shuffle(rows)
        write_csv(DATA_DIR / f"queries_{split}.csv", ["text", "code", "kinds"], rows)
        none_count = sum(not r["code"] for r in rows)
        print(f"{split}: {len(rows)}件（うち該当なし {none_count}件）")

    all_rows = [r for rows in queries.values() for r in rows]
    print("\n--- 表記ゆれの種類（重複あり） ---")
    for kind, count in Counter(
        k for r in all_rows for k in r["kinds"].split(";") if k
    ).most_common():
        print(f"  {kind}: {count}件")

    names = {m["code"]: m["name"] for m in master}
    print("\n--- 例（表記ゆれ → 正解） ---")
    for r in queries["train"][:8]:
        print(f"  {r['text']}  →  {names.get(r['code'], '該当なし')}")
    print(f"\n保存先: {DATA_DIR}")


if __name__ == "__main__":
    main()
