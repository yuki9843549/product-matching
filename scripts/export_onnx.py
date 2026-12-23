"""AIモデルを、C#などから使えるONNX形式に変換するツール。

入力 : models/ruri-v3-30m-tuned/ （追加学習したモデル。注文の照合に使う）
       models/ruri-v3-30m/       （元のモデル。商品の検索に使う）
出力 : models/product-matcher.onnx
       models/product-search.onnx
変換後に、元のモデルと同じ答えになるか、調整用（val）のデータで確かめる。

ONNXモデルの入出力
  input_ids       … 文章を区切って番号にしたもの（件数 x 長さ）
  attention_mask  … 実際の文字がある所は1、長さをそろえるための余白は0
  sentence_vector … 意味を表す256個の数値（件数 x 256、長さ1にそろえ済み）

使い方: python scripts/export_onnx.py
"""

import sys
import time

import numpy as np
import onnxruntime as ort
import torch

from ai_match import (
    DOCUMENT_PREFIX, MODEL_DIR, QUERY_PREFIX, TUNED_DIR, load_model, product_document,
)
from common import PROJECT_DIR, load_products, load_queries, normalize, read_csv
from search_eval import category_documents

ONNX_PATH = PROJECT_DIR / "models" / "product-matcher.onnx"
SEARCH_ONNX_PATH = PROJECT_DIR / "models" / "product-search.onnx"
BATCH_SIZE = 64


class ExportModel(torch.nn.Module):
    """区切った後の番号を受け取り、長さ1のベクトルを返すところまでを1つにまとめる。"""

    def __init__(self, model):
        super().__init__()
        self.model = model

    def forward(self, input_ids, attention_mask):
        output = self.model({"input_ids": input_ids, "attention_mask": attention_mask})
        return torch.nn.functional.normalize(output["sentence_embedding"], dim=1)


def tokenize(model, texts):
    features = model.preprocess(texts)
    return features["input_ids"], features["attention_mask"]


def export(model, path):
    # 長さの違う2つの文章を例として渡し、件数と長さは自由に変えられると指定する
    ids, mask = tokenize(model, ["付箋 イエロー", "ルリビタ文具 ボールペン 油性 0.7MM 10本入 レッド"])
    count, length = torch.export.Dim("count"), torch.export.Dim("length")
    torch.onnx.export(
        ExportModel(model).eval(), (ids, mask), str(path),
        input_names=["input_ids", "attention_mask"], output_names=["sentence_vector"],
        dynamic_shapes={
            "input_ids": {0: count, 1: length}, "attention_mask": {0: count, 1: length},
        },
        dynamo=True, external_data=False,
    )


def embed_with(run_batch, model, texts):
    vectors = []
    for i in range(0, len(texts), BATCH_SIZE):
        ids, mask = tokenize(model, texts[i:i + BATCH_SIZE])
        vectors.append(run_batch(ids, mask))
    return np.concatenate(vectors)


def convert(model_dir, path, documents, queries):
    """変換し、元のモデルとONNXで、同じ文章から同じベクトルが出るかを比べる。"""
    model = load_model(model_dir).eval()
    print(f"\n=== {path.name} に変換しています... ===")
    export(model, path)
    print(f"変換しました（{path.stat().st_size / 1e6:.0f}MB）")

    session = ort.InferenceSession(str(path), providers=["CPUExecutionProvider"])
    original = ExportModel(model).eval()

    def run_torch(ids, mask):
        with torch.no_grad():
            return original(ids, mask).numpy()

    def run_onnx(ids, mask):
        return session.run(None, {
            "input_ids": ids.numpy(), "attention_mask": mask.numpy(),
        })[0]

    documents = [DOCUMENT_PREFIX + d for d in documents]
    queries = [QUERY_PREFIX + normalize(q["text"]) for q in queries]
    results = {}
    for name, run_batch in [("PyTorch", run_torch), ("ONNX", run_onnx)]:
        started = time.time()
        documents_v = embed_with(run_batch, model, documents)
        queries_v = embed_with(run_batch, model, queries)
        results[name] = (documents_v, queries_v)
        print(f"{name}: {len(documents) + len(queries)}件を {time.time() - started:.1f}秒で変換")

    difference = max(
        np.abs(a - b).max() for a, b in zip(results["PyTorch"], results["ONNX"])
    )
    # 仕様が同じで型番だけ違う商品は同点になるので、「選んだものの点数」で比べる
    scores = {n: q @ d.T for n, (d, q) in results.items()}
    rows = np.arange(len(queries))
    chosen = scores["PyTorch"][rows, scores["ONNX"].argmax(axis=1)]
    same = (scores["PyTorch"].max(axis=1) - chosen < 0.001).mean()
    print(f"数値の差の最大: {difference:.6f}")
    print(f"1位が一致: {same:.1%}")
    return difference < 0.001 and same > 0.999


def main():
    if not (TUNED_DIR / "modules.json").exists():
        sys.exit("[エラー] 追加学習したモデルがありません。先に finetune.py を実行してください。")
    is_ok = [
        convert(TUNED_DIR, ONNX_PATH,
                [product_document(p) for p in load_products()], load_queries("val")),
        convert(MODEL_DIR, SEARCH_ONNX_PATH,
                [d for _, d in category_documents()], read_csv("search_val.csv")),
    ]
    if all(is_ok):
        print("\nONNXへの変換に成功しました！")
    else:
        print("\n[注意] 元のモデルとの差が大きいため、この結果を貼り付けてください。")


if __name__ == "__main__":
    main()
