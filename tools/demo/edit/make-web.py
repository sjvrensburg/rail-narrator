#!/usr/bin/env python3
"""The film the website shows: a narrated film made small enough to publish, its poster and its captions.

    make-web.py [FILM]      # default reel; writes site/video/<film>.mp4, <film>.webp and <film>.vtt

Run after mix-vo.py. The picture is the film at 1280x720 and 30 frames a second; the poster is a frame
of it (POSTER, an anchor of the film). The captions are everything said, by both voices: the
voice-over's lines as written (vo.json, placed as mix-vo.py placed them) and the reader's sentences as
Whisper hears them in the film without the voice-over, each stretch of speech a cue. Whisper's spelling
of the paper's symbols is put right by FIXES; read the .vtt once after making it.
"""
import json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from timeline import EDIT, Film, duration, heard, stretches

SITE = os.path.abspath(os.path.join(HERE, "..", "..", "..", "site", "video"))
POSTER = {"reel": "reading:plays:4+1.0", "reading": "plays:4+1.0", "maths": "plays:63+6.0", "annotate": "key:n+3.0"}
FIXES = {"A rail narrator sample": "A Rail Narrator sample", "matrix queue": "matrix Q", "matrices k and v": "matrices K and V", "d sub K": "d sub k",
         "dot product, multiplicative": "dot-product (multiplicative)", "dot product multiplicative": "dot-product (multiplicative)",
         "One introduction.": "1. Introduction.", "Exponential Smoothing Forecasts, a series": "Exponential smoothing forecasts a series",
         "to get weights.": "to get weights,"}


def stamp(t):
    return f"{int(t // 3600):02d}:{int(t % 3600 // 60):02d}:{t % 60:06.3f}"


def main(film):
    os.makedirs(SITE, exist_ok=True)
    src, quiet = os.path.join(EDIT, f"{film}-vo.mp4"), os.path.join(EDIT, f"{film}.mp4")
    timeline, seconds = Film(film), json.load(open(os.path.join(EDIT, "vo", "vo.json")))["lines"]
    out = os.path.join(SITE, f"{film}.mp4")
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", src, "-vf", "scale=1280:-2:flags=lanczos,fps=30",
                    "-c:v", "libx264", "-profile:v", "high", "-crf", "25", "-preset", "slow", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "96k", "-ac", "2", "-movflags", "+faststart", out], check=True)
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-ss", f"{timeline.at(POSTER[film])}", "-i", src, "-frames:v", "1",
                    "-vf", "scale=1280:-2:flags=lanczos", "-c:v", "libwebp", "-quality", "82",
                    os.path.join(SITE, f"{film}.webp")], check=True)
    cues = []
    for line in json.load(open(os.path.join(EDIT, f"{film}-vo.json"))):
        start = timeline.at(line["anchor"])
        cues.append((start, start + seconds[line["line"]]["seconds"], line["text"]))
    for a, b in stretches(quiet):   # the reader, where the film has no voice-over
        text = heard(quiet, max(0, a - 0.15), b + 0.15)
        for wrong, right in FIXES.items():
            text = text.replace(wrong, right)
        if text:
            cues.append((a, b + 0.2, f"<v Reader>{text}"))
    with open(os.path.join(SITE, f"{film}.vtt"), "w") as f:
        f.write("WEBVTT\n")
        for a, b, text in sorted(cues):
            f.write(f"\n{stamp(a)} --> {stamp(b)}\n{text}\n")
    print(out, f"{os.path.getsize(out) / 1e6:.1f} MB, {duration(out):.1f} s, {len(cues)} cues")


main(sys.argv[1] if len(sys.argv) > 1 else "reel")
