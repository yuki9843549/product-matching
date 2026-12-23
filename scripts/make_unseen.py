"""辞書にも学習データにもない書き方だけを集めた、評価データを作るツール。

出力 : data/queries_unseen_val.csv  … 調整しながら見てよいもの
       data/queries_unseen_test.csv … 最後に実力を測るもの（別の言葉を使う）
注意 : 対象は型番なしの注文だけ。make_data.py を既定の設定で実行した後に使う。
       出力がすでにあれば止まる。作り直すときは --overwrite を付ける。

使い方: python scripts/make_unseen.py
"""

import argparse
import random
import sys
from collections import Counter

from common import DATA_DIR, load_products, load_queries
from make_data import (
    attr_words, make_products, no_model_levels, to_full_width, to_half_kana, write_csv,
)

QUERIES_PER_PRODUCT = 3
NEW_WORD_RATE = 0.7         # 色と仕様の言葉を、新しい書き方に変える割合

# 元の言葉: (valで使う書き方, testで使う書き方)
NEW_CATEGORY = {
    "ボールペン": ("ノック式ペン", "事務用のペン"),
    "蛍光ペン": ("ハイライター", "アンダーライン用ペン"),
    "付箋": ("のり付きメモ", "貼ってはがせるメモ"),
    "クリアホルダー": ("書類はさみ", "プラスチック書類入れ"),
    "リングファイル": ("穴あき書類とじ", "2穴とじ具"),
    "コピー用紙": ("印刷用紙", "プリンタの紙"),
    "ラベルシート": ("宛名シール", "粘着ラベル紙"),
    "封筒": ("郵送用の袋", "手紙入れ"),
    "ホチキス": ("紙とじ器", "針でとじる文具"),
}
NEW_COLOR = {
    "ブラック": ("黒色", "くろ"), "レッド": ("赤色", "あか"), "ブルー": ("青色", "あお"),
    "イエロー": ("黄色", "きいろ"), "ピンク": ("桃色", "ももいろ"),
    "グリーン": ("緑色", "みどり"), "グレー": ("ねずみ色", "はいいろ"),
    "ホワイト": ("白色", "しろ"), "クラフト": ("ベージュ", "うす茶"),
    "クリア": ("無色", "とうめい"),
}
NEW_SPEC = {
    "油性": ("オイルインク", "油タイプ"), "水性": ("水タイプ", "ウォーターインク"),
    "ゲル": ("ジェルインキ", "gel"), "太字": ("太め", "ふとい"),
    "細字": ("細め", "ほそい"), "標準": ("通常品", "ノーマル"),
    "高白色": ("真っ白タイプ", "明るい白さ"),
}


def make_query(p, level, version, rng):
    """新しい書き方を使った注文を1つ作る。version: 0=val用、1=test用"""
    kinds = {"型番なし", "未知の商品名"}
    parts = [NEW_CATEGORY[p["category"]][version]]
    if level < 2 or rng.random() < 0.4:
        parts.append(p["maker"])
    for value in p["attrs"]:
        if value in NEW_SPEC:
            if rng.random() < NEW_WORD_RATE:
                value = NEW_SPEC[value][version]
                kinds.add("未知の仕様")
        elif rng.random() < 0.5:
            value = rng.choice(attr_words(value))
        parts.append(value)
    if p["color"]:
        color = p["color"]
        if rng.random() < NEW_WORD_RATE:
            color = NEW_COLOR[color][version]
            kinds.add("未知の色")
        parts.append(color)
    if rng.random() < 0.4:
        rng.shuffle(parts)
    text = " ".join(parts)
    if rng.random() < 0.3:
        text = to_half_kana(text)
    if rng.random() < 0.2:
        text = to_full_width(text)
    return text, kinds


def main():
    parser = argparse.ArgumentParser(description="未知の書き方の評価データを作ります")
    parser.add_argument("--overwrite", action="store_true", help="前の結果を作り直す")
    args = parser.parse_args()
    paths = {s: DATA_DIR / f"queries_unseen_{s}.csv" for s in ("val", "test")}
    if any(p.exists() for p in paths.values()) and not args.overwrite:
        sys.exit("[中止] すでにあります。作り直すには --overwrite を付けてください。")

    # make_data.py と同じ乱数で全商品を作り直し、マスターにない商品も手に入れる
    products = make_products(random.Random(0))
    levels = no_model_levels(products)
    code_of = {(m["model"], m["color"]): m["code"] for m in load_products()}
    if len(set(code_of) - {(p["model"], p["color"]) for p in products}):
        sys.exit("[エラー] 商品マスターが既定の設定で作られていません。")

    for version, (split, path) in enumerate(paths.items()):
        # 学習用の商品は使わず、元のval・testに割り当てた商品だけを使う
        codes = {q["code"] for q in load_queries(split) if q["code"]}
        rng = random.Random(f"unseen-{split}")
        rows = []
        for p, level in zip(products, levels):
            code = code_of.get((p["model"], p["color"]), "")
            is_target = code in codes if code else p["family"] % 2 == version
            if level == 0 or not is_target:
                continue
            for _ in range(QUERIES_PER_PRODUCT):
                text, kinds = make_query(p, level, version, rng)
                rows.append({"text": text, "code": code, "kinds": ";".join(sorted(kinds))})
        rng.shuffle(rows)
        write_csv(path, ["text", "code", "kinds"], rows)
        none_count = sum(not r["code"] for r in rows)
        print(f"unseen_{split}: {len(rows)}件（うち該当なし {none_count}件）")
        print("  種類:", dict(Counter(k for r in rows for k in r["kinds"].split(";"))))
        for r in rows[:3]:
            print("  例:", r["text"])
    print(f"保存先: {DATA_DIR}")


if __name__ == "__main__":
    main()
