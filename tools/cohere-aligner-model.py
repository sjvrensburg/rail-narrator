#!/usr/bin/env python3
"""Builds the word aligner's files from the ONNX export of Cohere Transcribe 2 Nano.

    python3 tools/cohere-aligner-model.py OUT_DIR [--source DIR] [--keep-downloads]

Needs Python 3.11+ with `onnx` and `numpy` (pip install onnx numpy). Without --source it downloads the
five files it uses (about 260 MB) from the pinned revision of whisperian/cohere-transcribe-2.0-nano-onnx
into OUT_DIR/.source, and removes them when the files are written unless --keep-downloads is given;
every file is checked against the SHA-256 written below before it is read.

What it does, and why (measurements in docs/decisions, ADR-0018):

  * Forced alignment reads two of the encoder's layers, 8 and 18 of 24, through two small heads. The
    decoder, its cache initialiser and encoder layers 19 to 24 are never read when the transcript is
    given, so they are left out. The outputs that remain are bit for bit those of the whole export.
  * The export stores its linear layers in 4 bits and the rest in 32. The rest is stored here in 16 bits
    and widened when the graph loads: the weights were trained in 16, so nothing is rounded (the largest
    difference is 3e-8), and the files are 231 MB instead of 326.

Writes encoder.onnx (+ encoder.onnx.data), heads.onnx, tokenizer.json, frontend.f32 and aligner.json,
which carries the numbers the application needs and each file's SHA-256. Apache-2.0 throughout: the
model and its alignment heads are Cohere Labs', the export is whisperian's (see OUT_DIR/NOTICE.md).
"""
import argparse
import gzip
import hashlib
import json
import shutil
import sys
import urllib.request
from pathlib import Path

REPOSITORY = "whisperian/cohere-transcribe-2.0-nano-onnx"
REVISION = "0f160e8363f4febc59b4d8524a12239995f25b5f"
MODEL = "CohereLabs/cohere-transcribe-2.0-nano"
MODEL_REVISION = "1ea4724e9732ff393f54a14063c70fe1641fd6a6"

# name in the export: SHA-256 of the file as downloaded
SOURCES = {
    "encoder/model_with_timestamps.onnx": "0978b13c8fc9389338e8df61bd10f8ad18176c97977ab37df6d9a14f233e28fb",
    "encoder/model.onnx.data.bsgz": "c1bbe19608d61f0296c2c3e54b7423e68ead2a347bef7350dd688d5f434d4ea9",
    "alignment/model.onnx": "e8d96f56a20f784674850d326ff3db525b3e8671661a8d279c4c01b3529797a7",
    "alignment_tokenizer/tokenizer.json": "f8cc0473d6eddf38289a2084c3a12bbf211911ff95819fe5f3ee43c113bb1587",
    "frontend.f32": "9146ac7cbdcc9daa9d28e4ef7ee9959b44a6990a30e8af2698ead4ab49176f9f",
    "config.json": "116dbc63cec3d0e1b0400ae0cc97e834b6e8367229179e69c83798c566786a4f",
    "processor_config.json": "c6b8badb39b4621af0348edf9c2fca088ff178d8b6e664933c5023ced493b773",
}
# The encoder's weights once unpacked (the export's own config.json gives the same digest).
ENCODER_DATA_SHA256 = "1d7d711fcf022efc109bc9bc76b683fb4dba174cc4af4b61cfe3155ff1b0b8f1"
ENCODER_DATA_BYTES = 339908608

# Bump when what this script writes changes for the same sources.
RECIPE = 1


def sha256(path):
    with open(path, "rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def fetch(source):
    source.mkdir(parents=True, exist_ok=True)
    for name in SOURCES:
        target = source / name
        if target.is_file():
            continue
        target.parent.mkdir(parents=True, exist_ok=True)
        url = f"https://huggingface.co/{REPOSITORY}/resolve/{REVISION}/{name}"
        print("downloading", name, flush=True)
        partial = target.with_name(target.name + ".part")
        with urllib.request.urlopen(url) as response, open(partial, "wb") as output:
            shutil.copyfileobj(response, output, 1024 * 1024)
        partial.rename(target)


def check(source):
    for name, digest in SOURCES.items():
        path = source / name
        if not path.is_file():
            sys.exit(f"missing: {path}")
        if sha256(path) != digest:
            sys.exit(f"not the pinned file (SHA-256 differs): {path}")


def unpack_encoder_weights(packed, target):
    """The export's byte-shuffle-gzip-v1: each megabyte block holds byte 0 of every float, then byte 1, …"""
    import numpy as np

    digest = hashlib.sha256()
    block_bytes = 1024 * 1024
    with gzip.open(packed, "rb") as stream, open(target, "wb") as output:
        remaining = ENCODER_DATA_BYTES
        while remaining:
            count = min(remaining, block_bytes)
            block = stream.read(count)
            if len(block) != count:
                sys.exit("the packed encoder weights end early")
            aligned = count // 4 * 4
            restored = np.frombuffer(block[:aligned], dtype=np.uint8).reshape(4, -1).T.tobytes() + block[aligned:]
            output.write(restored)
            digest.update(restored)
            remaining -= count
        if stream.read(1):
            sys.exit("the packed encoder weights are longer than expected")
    if digest.hexdigest() != ENCODER_DATA_SHA256:
        sys.exit("the unpacked encoder weights are not the pinned ones")


def halve(model):
    """Large float32 tensors stored as float16 and cast back when the graph loads. Returns the largest rounding."""
    import numpy as np
    from onnx import TensorProto, helper, numpy_helper

    graph, casts, worst = model.graph, [], 0.0
    for tensor in list(graph.initializer):
        if tensor.data_type != TensorProto.FLOAT:
            continue
        values = numpy_helper.to_array(tensor)
        if values.nbytes < 64 * 1024:
            continue
        stored = values.astype(np.float16)
        if not np.isfinite(stored).all():
            continue
        worst = max(worst, float(np.abs(stored.astype(np.float32) - values).max()))
        name = tensor.name
        graph.initializer.remove(tensor)
        graph.initializer.append(numpy_helper.from_array(stored, name + "__fp16"))
        casts.append(helper.make_node("Cast", [name + "__fp16"], [name], to=TensorProto.FLOAT, name="widen_" + name))
    nodes = casts + list(graph.node)
    del graph.node[:]
    graph.node.extend(nodes)
    return worst


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("out", type=Path)
    parser.add_argument("--source", type=Path, help="a directory already holding the export's files")
    parser.add_argument("--keep-downloads", action="store_true", help="leave what was downloaded in OUT_DIR/.source")
    args = parser.parse_args()
    try:
        import onnx
    except ImportError:
        sys.exit("this needs the onnx and numpy packages: pip install onnx numpy")

    out = args.out
    out.mkdir(parents=True, exist_ok=True)
    source = args.source or out / ".source"
    if args.source is None:
        fetch(source)
    check(source)

    work = out / ".work"
    shutil.rmtree(work, ignore_errors=True)
    (work / "encoder").mkdir(parents=True)
    shutil.copyfile(source / "encoder/model_with_timestamps.onnx", work / "encoder/model_with_timestamps.onnx")
    print("unpacking the encoder's weights", flush=True)
    unpack_encoder_weights(source / "encoder/model.onnx.data.bsgz", work / "encoder/model.onnx.data")

    print("cutting the encoder at the last layer the heads read", flush=True)
    encoder = onnx.load(str(work / "encoder/model_with_timestamps.onnx"))
    inputs = [i.name for i in encoder.graph.input]
    encoder = onnx.utils.Extractor(encoder).extract_model(inputs, ["timestamp_hidden", "boundary_hidden"])
    rounding = halve(encoder)
    for name in ("encoder.onnx", "encoder.onnx.data"):
        (out / name).unlink(missing_ok=True)
    onnx.save(encoder, str(out / "encoder.onnx"), save_as_external_data=True, all_tensors_to_one_file=True,
              location="encoder.onnx.data", size_threshold=1024)

    heads = onnx.load(str(source / "alignment/model.onnx"))
    rounding = max(rounding, halve(heads))
    onnx.save(heads, str(out / "heads.onnx"))
    print(f"largest rounding from 16-bit storage: {rounding:.1e}", flush=True)
    if rounding > 1e-6:
        sys.exit("16-bit storage rounded a weight: these are not the weights this recipe was checked on")

    shutil.copyfile(source / "alignment_tokenizer/tokenizer.json", out / "tokenizer.json")
    shutil.copyfile(source / "frontend.f32", out / "frontend.f32")
    shutil.rmtree(work)

    bundle = json.loads((source / "config.json").read_text())["onnx_bundle"]
    processor = json.loads((source / "processor_config.json").read_text())
    files = ["encoder.onnx", "encoder.onnx.data", "heads.onnx", "tokenizer.json", "frontend.f32"]
    manifest = {
        "format": 1,
        "revision": f"nano-{MODEL_REVISION[:8]}-l18-fp16/{RECIPE}",
        "sample_rate": bundle["sample_rate"],
        "fft_size": bundle["fft_size"],
        "window_size": bundle["window_size"],
        "hop_size": bundle["hop_size"],
        "feature_bins": bundle["feature_bins"],
        "preemphasis": bundle["preemphasis"],
        "dither": bundle["dither"],
        "subsampling": processor["subsampling_factor"],
        "max_chunk_samples": bundle["max_chunk_samples"],
        "boundary_search_samples": bundle["boundary_search_samples"],
        "energy_window_samples": bundle["energy_window_samples"],
        "boundary_window_frames": processor["word_boundary_window_frames"],
        "boundary_penalty": processor["word_boundary_penalty"],
        "boundary_min_duration_frames": processor["word_boundary_min_duration_frames"],
        "source": {
            "model": MODEL, "model_revision": MODEL_REVISION,
            "export": REPOSITORY, "export_revision": REVISION, "licence": "Apache-2.0",
        },
        "files": {name: {"bytes": (out / name).stat().st_size, "sha256": sha256(out / name)} for name in files},
    }
    (out / "aligner.json").write_text(json.dumps(manifest, indent=2) + "\n")
    (out / "NOTICE.md").write_text(
        "# Word alignment model\n\n"
        f"Derived from Cohere Transcribe 2 Nano by Cohere Labs (https://huggingface.co/{MODEL}, revision "
        f"{MODEL_REVISION}), Apache License 2.0, through the ONNX export at https://huggingface.co/{REPOSITORY} "
        f"(revision {REVISION}), Apache License 2.0.\n\n"
        "Changed by Rail Narrator's tools/cohere-aligner-model.py: the decoder and the encoder layers after "
        "the eighteenth are removed, and weights the export stores in 32 bits are stored in 16.\n")
    if args.source is None and not args.keep_downloads:
        shutil.rmtree(source, ignore_errors=True)
    total = sum(entry["bytes"] for entry in manifest["files"].values())
    print(f"wrote {out} ({total / 1e6:.0f} MB): {manifest['revision']}")


if __name__ == "__main__":
    main()
