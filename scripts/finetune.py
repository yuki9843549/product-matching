"""AIモデルに、商品名の見分け方を追加学習させるツール。

教え方 : 注文と正解の商品を近づけ、「色だけ違う」「種類だけ違う」のような
         まぎらわしい商品を遠ざける。
使うもの: 学習用（train）に割り当てた商品だけ。val・testの商品と、
         未知の書き方（make_unseen.py の言葉）は学習に使わない。
出力   : models/ruri-v3-30m-tuned/ … val と unseen_val の成績が一番良かったモデル
         元のモデルは変更しない。

使い方: python scripts/finetune.py --epochs 3
"""

import argparse
import random
import time

import torch

from ai_match import (
    DOCUMENT_PREFIX, MODEL_DIR, QUERY_PREFIX, TUNED_DIR, expand_colors, load_model,
    make_ai_scorer, make_hybrid_matcher, product_document,
)
from common import choose_threshold, load_products, load_queries, normalize, run, summarize
from make_data import make_products, make_query, no_model_levels

# ===== 1. 設定 =====
QUERIES_PER_PRODUCT = 6     # 1周ごとに、1商品から作る注文の数
BATCH_SIZE = 16             # 一度に学習する注文の数
HARD_NEGATIVES = 4          # 1つの注文に付ける、まぎらわしい商品の数
LEARNING_RATE = 2e-5        # 小さめにして、元の日本語の知識を壊さないようにする
TEMPERATURE = 0.05          # 小さいほど、わずかな差もはっきり区別させる


# ===== 2. 学習データ =====
def load_training_products():
    """学習に使う商品を、仕様のリストや型番なしの条件と一緒に返す。"""
    codes = {q["code"] for q in load_queries("train") if q["code"]}
    master = {(m["model"], m["color"]): m for m in load_products()}
    raw = make_products(random.Random(0))       # make_data.py と同じ商品を作り直す
    items = []
    for p, level in zip(raw, no_model_levels(raw)):
        m = master.get((p["model"], p["color"]))
        if m and m["code"] in codes and p["attrs"]:
            items.append({**p, "level": level, "document": product_document(m)})
    return items


def find_neighbors(items):
    """商品ごとに、違いが1か所だけの「まぎらわしい商品」を集める。"""
    def parts(p):
        return [p["category"], p["maker"], p["color"], *p["attrs"]]

    neighbors = []
    for p in items:
        mine = parts(p)
        near = []
        for other in items:
            theirs = parts(other)
            if len(theirs) == len(mine):
                if sum(a != b for a, b in zip(mine, theirs)) == 1:
                    near.append(other["document"])
        neighbors.append(sorted(set(near)))
    return neighbors


def make_examples(items, neighbors, rng):
    """(注文, 正解の商品, まぎらわしい商品のリスト) を作る。毎周、違う書き方になる。"""
    everything = sorted({p["document"] for p in items})
    examples = []
    for p, near in zip(items, neighbors):
        for _ in range(QUERIES_PER_PRODUCT):
            # 型番なしの注文だけを使う（型番ありはルールで処理するため）
            while True:
                text, kinds = make_query(p, max(p["level"], 1), rng)
                if "型番なし" in kinds:
                    break
            text = normalize(text)
            if rng.random() < 0.5:      # 色は、辞書でそろえた形とそのままの形の両方で教える
                text = expand_colors(text)[0]
            negatives = rng.sample(near, min(HARD_NEGATIVES, len(near)))
            while len(negatives) < HARD_NEGATIVES:
                other = rng.choice(everything)
                if other != p["document"]:
                    negatives.append(other)
            examples.append((text, p["document"], negatives))
    rng.shuffle(examples)
    return examples


# ===== 3. 学習 =====
def encode_for_training(model, texts):
    """学習できる形（計算の途中経過を残した形）で、文章をベクトルに変える。"""
    features = model.preprocess(texts)
    vectors = model(features)["sentence_embedding"]
    return torch.nn.functional.normalize(vectors, dim=1)


def train_one_epoch(model, optimizer, examples):
    model.train()
    started, total = time.time(), 0.0
    batches = [examples[i:i + BATCH_SIZE] for i in range(0, len(examples), BATCH_SIZE)]
    for number, batch in enumerate(batches, start=1):
        # 候補 = この回に出てくる商品すべて。その中から正解を選ばせる
        documents = sorted({d for _, right, wrong in batch for d in [right, *wrong]})
        place = {d: i for i, d in enumerate(documents)}
        targets = torch.tensor([place[right] for _, right, _ in batch])

        queries = encode_for_training(model, [QUERY_PREFIX + q for q, _, _ in batch])
        candidates = encode_for_training(model, [DOCUMENT_PREFIX + d for d in documents])
        scores = queries @ candidates.T / TEMPERATURE
        loss = torch.nn.functional.cross_entropy(scores, targets)

        optimizer.zero_grad()
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        optimizer.step()
        total += loss.item()
        if number % 10 == 0 or number == len(batches):
            remaining = (time.time() - started) / number * (len(batches) - number)
            print(f"\r  {number}/{len(batches)}  損失 {total / number:.3f}  "
                  f"この周の残り 約{remaining / 60:.1f}分   ", end="", flush=True)
    print()


# ===== 4. 評価 =====
def evaluate(model, products, val, unseen):
    """AI＋仕様の照合（ai_match.py の方法C）で、2つの評価データの成績を測る。"""
    model.eval()
    match = make_hybrid_matcher(
        products, make_ai_scorer(model, products, val + unseen), ai_weight=1.0
    )
    val_results = run(match, val)
    threshold = choose_threshold(val_results)
    return summarize(val_results, threshold), summarize(run(match, unseen), threshold)


def report(label, val, unseen):
    print(f"{label}: 通常 {val['overall']:.1%} / 未知の書き方 {unseen['overall']:.1%}"
          f"（1位が正解 {unseen['top1']:.1%}、該当なし {unseen['rejected']:.1%}、"
          f"間違い {unseen['wrong']:.1%}）")
    return val["overall"] + unseen["overall"]


# ===== 5. 全体の流れ =====
def main():
    parser = argparse.ArgumentParser(description="AIモデルを追加学習します")
    parser.add_argument("--epochs", type=int, default=3, help="何周学習するか")
    args = parser.parse_args()

    torch.manual_seed(0)
    products = load_products()
    val, unseen = load_queries("val"), load_queries("unseen_val")
    items = load_training_products()
    neighbors = find_neighbors(items)
    print(f"学習に使う商品: {len(items)}件 / 1周の注文: {len(items) * QUERIES_PER_PRODUCT}件")

    model = load_model(MODEL_DIR)
    model.requires_grad_(True)
    optimizer = torch.optim.AdamW(model.parameters(), lr=LEARNING_RATE)
    best = report("学習前", *evaluate(model, products, val, unseen))
    saved = False
    try:
        for epoch in range(1, args.epochs + 1):
            print(f"\n[{epoch}/{args.epochs}周目]")
            examples = make_examples(items, neighbors, random.Random(epoch))
            train_one_epoch(model, optimizer, examples)
            score = report("結果", *evaluate(model, products, val, unseen))
            if score > best:
                best, saved = score, True
                model.save(str(TUNED_DIR))
                print("  ← 最高記録。保存しました")
    except KeyboardInterrupt:
        print("\n中断しました。")

    if saved:
        print(f"\n保存先: {TUNED_DIR}")
    else:
        print("\n学習前より良くならなかったため、保存していません。")


if __name__ == "__main__":
    main()
