#!/usr/bin/env python3
"""Writes the test fixtures for the Cohere word aligner from the reference implementation in Python.

    python3 tools/cohere-aligner-fixtures.py --model BUNDLE --export DIR --out tests/RailNarrator.Speech.Tests/Fixtures/cohere-aligner \
        [--clip audio.pcm --clip-rate 24000 --text "The words spoken in it."]

BUNDLE is what tools/cohere-aligner-model.py wrote; DIR holds the export's own files (its
word_timestamps.py is the reference for the label path and the boundary placement, and its
alignment_tokenizer/tokenizer.json, with the library's normaliser, for the labels).
Needs numpy, scipy, onnxruntime (1.28 or later) and tokenizers.

Fixtures that need no model:   ctc-cases.json, tokenizer-mini.json, tokenizer-mini-words.json
Fixtures for the opt-in tests: reference.json (labels of real words, features of a made signal, and,
with --clip, the word times of a real passage) and passage.wav.
"""
import argparse
import base64
import importlib.util
import json
import math
import sys
import unicodedata
import wave
from pathlib import Path

import numpy as np


def load_reference(export):
    spec = importlib.util.spec_from_file_location("cohere_word_timestamps", export / "word_timestamps.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def rounded(values, digits=3):
    return [round(float(v), digits) for v in np.asarray(values).reshape(-1)]


def ctc_cases(reference):
    rng = np.random.default_rng(20261208)
    paths, placements = [], []
    for frames, vocabulary, count, repeat in ((40, 12, 9, False), (30, 8, 12, True), (12, 6, 16, False), (10, 6, 16, True),
                                             (6, 5, 14, False), (25, 9, 1, False), (50, 20, 30, True)):
        labels = [int(v) for v in rng.integers(0, vocabulary - 1, count)]
        if repeat:
            labels[3:5] = [labels[3], labels[3]]
        scores = np.array(rounded(rng.normal(0, 3, (frames, vocabulary))), dtype=np.float32).reshape(frames, vocabulary)
        spans = reference.label_spans(scores, labels, vocabulary - 1, 8)
        paths.append({"frames": frames, "vocabulary": vocabulary, "scores": rounded(scores), "labels": labels,
                      "blank": vocabulary - 1, "subsampling": 8,
                      "spans": None if spans is None else [[int(a), int(b)] for a, b in spans]})
    for positions, words, window, penalty, minimum in ((200, 6, 48, 0.05, 6), (120, 9, 10, 0.2, 6), (300, 12, 48, 0.05, 6),
                                                      (60, 8, 4, 0.05, 6), (90, 5, 48, 0.0, 3), (40, 1, 48, 0.05, 6)):
        start = np.array(rounded(-np.abs(rng.normal(0, 4, positions))), dtype=np.float64)
        end = np.array(rounded(-np.abs(rng.normal(0, 4, positions))), dtype=np.float64)
        edges = np.sort(rng.integers(0, positions - 1, 2 * words))
        anchors = [(int(edges[2 * w]), int(edges[2 * w + 1])) for w in range(words)]
        placed = reference._place_word_boundaries(start, end, anchors, window, penalty, minimum)
        placements.append({"start_scores": rounded(start), "end_scores": rounded(end), "anchors": [list(a) for a in anchors],
                           "window": window, "penalty": penalty, "min_duration": minimum,
                           "placed": None if placed is None else [[int(a), int(b)] for a, b in placed]})
    return {"paths": paths, "placements": placements}


ODD_WORDS = ["ggplot2", "25th", "1c", "demšar", "ɛ", "www", "RMSE", "d'innocenzo", "naïve", "Straße", "ΣΟΦΟΣ", "ǰ",
             "x̃", "ﬁnance", "１２", "über", "L’Hôpital", "ERA5", "σ", "中文", "a", "I", "1980s", "co-op", "Øresund", "ŉ"]


def normalised(word):
    return unicodedata.normalize("NFKC", word).casefold()


def mini_tokenizer(export, out):
    """A small vocabulary cut from the real one, with what the library makes of some words in it."""
    from tokenizers import Tokenizer

    real = json.loads((export / "alignment_tokenizer/tokenizer.json").read_text())
    vocab = ["<unk>"] + [f"<0x{b:02X}>" for b in range(256)] + ["▁"]
    for token in real["model"]["vocab"]:
        if len(token) == 1 and (ord(token) < 0x250 or 0x370 <= ord(token) < 0x400) and token not in vocab:
            vocab.append(token)
    have, merges = set(vocab), []
    for left, right in real["model"]["merges"]:
        if left in have and right in have and left + right not in have:
            merges.append([left, right])
            have.add(left + right)
            vocab.append(left + right)
        if len(merges) == 500:
            break
    model = dict(real["model"], vocab={token: i for i, token in enumerate(vocab)}, merges=merges)
    (out / "tokenizer-mini.json").write_text(json.dumps({"model": model}, ensure_ascii=False))
    library = Tokenizer.from_str(json.dumps(dict(real, model=model), ensure_ascii=False))
    blank = model["vocab"]["▁"]
    words = ODD_WORDS + ["the", "there", "statistics", "heteroskedasticity", "seasonal", "forecasting", "aaaa", "banana",
                         "Mississippi", "equicorrelation", "photovoltaic", "quantiles", "t", "th", "that's"]
    expected = {w: [i for i in library.encode(normalised(w), add_special_tokens=False).ids if i != blank] for w in words}
    (out / "tokenizer-mini-words.json").write_text(json.dumps(expected, ensure_ascii=False, indent=0))


class Reference:
    """The reference pipeline: numpy features, the two graphs, the export's path and placement."""

    def __init__(self, model, export, threads=4):
        import onnxruntime as ort
        from tokenizers import Tokenizer

        self.m = json.loads((model / "aligner.json").read_text())
        self.tables = np.fromfile(model / "frontend.f32", dtype="<f4")
        self.their = load_reference(export)
        self.tokenizer = Tokenizer.from_file(str(export / "alignment_tokenizer/tokenizer.json"))
        self.blank = self.tokenizer.token_to_id("▁")
        options = ort.SessionOptions()
        options.intra_op_num_threads = threads
        self.encoder = ort.InferenceSession(str(model / "encoder.onnx"), options, providers=["CPUExecutionProvider"])
        self.heads = ort.InferenceSession(str(model / "heads.onnx"), options, providers=["CPUExecutionProvider"])

    def labels(self, word):
        return [i for i in self.tokenizer.encode(normalised(word), add_special_tokens=False).ids if i != self.blank]

    def features(self, audio, dither=True):
        m = self.m
        count = len(audio)
        valid = count // m["hop_size"]
        x = audio.astype(np.float64)
        if dither:
            x = x + m["dither"] * np.random.default_rng(count).standard_normal(count)
        x = np.concatenate((x[:1], x[1:] - m["preemphasis"] * x[:-1]))
        window = np.zeros(m["fft_size"])
        left = (m["fft_size"] - m["window_size"]) // 2
        window[left:left + m["window_size"]] = self.tables[:m["window_size"]]
        mel = self.tables[m["window_size"]:].reshape(m["feature_bins"], -1)
        padded = np.pad(x, m["fft_size"] // 2)
        frames = 1 + count // m["hop_size"]
        index = np.arange(m["fft_size"])[None, :] + m["hop_size"] * np.arange(frames)[:, None]
        spectrum = np.fft.rfft(padded[index] * window, axis=1)
        power = (spectrum.real ** 2 + spectrum.imag ** 2).astype(np.float32)
        values = np.log(power @ mel.T + np.float32(2 ** -24)).astype(np.float64)
        mask = np.arange(frames) < valid
        mean = values[:valid].mean(axis=0, keepdims=True)
        deviation = np.sqrt(((values[:valid] - mean) ** 2).sum(axis=0, keepdims=True) / (valid - 1)) + 1e-5
        values = (values - mean) / deviation * mask[:, None]
        return values.astype(np.float32), valid

    def align(self, audio, words):
        features, valid = self.features(audio)
        mask = (np.arange(len(features)) < valid)[None]
        feeds = {"input_features": features[None], "attention_mask": mask}

        def run(session, values):
            names = [i.name for i in session.get_inputs()]
            got = session.run(None, {n: values[n.removeprefix("input.")] for n in names})
            return {o.name.removeprefix("output."): v for o, v in zip(session.get_outputs(), got)}

        encoded = run(self.encoder, feeds)
        scored = run(self.heads, {**feeds, "timestamp_hidden": encoded["timestamp_hidden"], "boundary_hidden": encoded["boundary_hidden"]})
        sub = self.m["subsampling"]
        ctc = scored["word_timestamp_logits"][0, :(valid + sub - 1) // sub]
        boundary = scored["word_boundary_logits"][0, :valid]
        labels, counts = [], []
        for word in words:
            ids = self.labels(word)
            labels += ids
            counts.append(len(ids))
        spans = self.their.label_spans(ctc, labels, self.blank, sub)
        ends = np.cumsum(counts)
        anchors = list(zip(spans[np.r_[0, ends[:-1]], 0], spans[ends - 1, 1]))
        scores = -np.logaddexp(0, -boundary).astype(np.float64)
        scores = np.concatenate((scores, scores[-1:]))
        placed = self.their._place_word_boundaries(scores[:, 0], scores[:, 1], anchors, self.m["boundary_window_frames"],
                                                   self.m["boundary_penalty"], self.m["boundary_min_duration_frames"])
        hop = self.m["hop_size"] / self.m["sample_rate"]
        return [[round(int(a) * hop, 3), round(min(int(b), valid) * hop, 3)] for a, b in placed]


def script_words(text):
    """Rail Narrator's SpokenWord.Tokenize."""
    def part(c):
        return unicodedata.category(c)[0] in "LMN"
    words, i = [], 0
    while i < len(text):
        if not part(text[i]):
            i += 1
            continue
        j = i
        while True:
            while j < len(text) and part(text[j]):
                j += 1
            if j + 1 < len(text) and text[j] in "'’" and part(text[j + 1]):
                j += 1
                continue
            break
        if any(unicodedata.category(c) in ("Lu", "Ll", "Lt", "Lo") or unicodedata.category(c)[0] == "N" for c in text[i:j]):
            words.append(text[i:j])
        i = j
    return words


def b64(array):
    return base64.b64encode(np.asarray(array, dtype="<f4").tobytes()).decode()


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--export", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--clip", type=Path, help="mono float32 PCM of a passage")
    parser.add_argument("--clip-rate", type=int, default=24000)
    parser.add_argument("--text", help="the passage's script")
    args = parser.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)

    (args.out / "ctc-cases.json").write_text(json.dumps(ctc_cases(load_reference(args.export))))
    mini_tokenizer(args.export, args.out)

    reference = Reference(args.model, args.export)
    words = ODD_WORDS + ["the", "seasonal", "heteroskedasticity", "equicorrelation", "photovoltaic", "Mississippi", "that's"]
    t = np.arange(int(0.6 * 16000)) / 16000
    signal = (0.3 * np.sin(2 * math.pi * 220 * t) + 0.2 * np.sin(2 * math.pi * 1750 * t * (1 + t))
              + 0.05 * np.random.default_rng(3).standard_normal(len(t))).astype(np.float32)
    signal[4000:5200] = 0                                   # a stretch of digital silence
    features, valid = reference.features(signal, dither=False)
    result = {"model_revision": reference.m["revision"],
              "labels": {w: reference.labels(w) for w in words},
              "signal": b64(signal), "features": b64(features), "feature_frames": int(len(features)), "valid_frames": int(valid)}
    if args.clip and args.text:
        from scipy.signal import resample_poly
        pcm = np.fromfile(args.clip, dtype="<f4")
        g = math.gcd(args.clip_rate, 16000)
        audio = resample_poly(pcm, 16000 // g, args.clip_rate // g).astype(np.float32)
        spoken = script_words(args.text)
        result["passage"] = {"file": "passage.wav", "text": args.text, "words": spoken, "times": reference.align(audio, spoken)}
        with wave.open(str(args.out / "passage.wav"), "wb") as w:
            w.setnchannels(1)
            w.setsampwidth(2)
            w.setframerate(args.clip_rate)
            w.writeframes((np.clip(pcm, -1, 1) * 32767).astype("<i2").tobytes())
    (args.out / "reference.json").write_text(json.dumps(result, ensure_ascii=False))
    print("wrote", args.out)


if __name__ == "__main__":
    main()
