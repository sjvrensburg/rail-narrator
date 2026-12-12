#!/usr/bin/env python3
"""Lay the voice-over (make-vo.py) onto an exported film, beside the reader's own voice.

    mix-vo.py [FILM ...]     # e.g. maths; writes out/edit/<film>-vo.mp4 beside the film
                             # RN_DEMO_VO_DIR=vo-rupert reads that folder and writes <film>-vo-rupert.mp4

Each line starts at an anchor of the film (timeline.py): `title+0.4` and `end+0.4` count from the film's
first frame and from its end card, anything else is a moment of the take (`play-1.8`, `key:n+0.3`,
`said:3+0.3`), so a line stays with its action when the take is recorded again or the film is cut
differently. In the reel an anchor names its film first (`maths:play-1.2`).

Two voices, never at once: the application's voice is the product, so a line may stand only where the
film itself is silent. That is measured here, in the film's own sound, and the build stops at a line
laid over the reader (or within CLEAR seconds of it), at two lines that overlap, and at a line that
runs past the end. RN_DEMO_VO_SLIP (seconds, default 0) lets a line start that much later than written
behind the line before it, to see how far the anchors are off for a slower voice. The picture is
copied as it is.
"""
import json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from timeline import EDIT, Film, duration, stretches

VO_DIR = os.environ.get("RN_DEMO_VO_DIR", "vo")
VO = os.path.join(EDIT, VO_DIR)
GAP = 0.25     # the least silence between two lines
CLEAR = 0.15   # ...and between a line and the reader's voice
SLIP = float(os.environ.get("RN_DEMO_VO_SLIP", "0"))

LINES = {
    "reading": [("reading-1", "title+0.4"),         # over the title card
                ("reading-2", "press-play-1.0"),    # the pointer sets off for Play
                ("reading-3", "end+0.4")],
    "maths": [("maths-1", "title+0.4"),             # over the title card, into the outline
              ("maths-2", "click:3-0.15"),           # the outline's sections open; the heading is chosen
              ("maths-3", "play-0.5"),              # the pointer goes to the sentence; it reads from the click
              ("maths-4", "end+0.4")],
    "annotate": [("annotate-1", "title+0.4"),
                 ("annotate-2", "key:n+0.3"),       # N: the reader waits, the note is typed
                 ("annotate-3", "end+0.4")],
    "reel": [("reel-1", "title+0.3"),
             ("reel-2", "reading:press-play-0.8"),
             ("reel-3", "annotate:key:n+0.3"),
             ("reel-4", "end+0.4")],
}


def mix(film):
    src, out = os.path.join(EDIT, f"{film}.mp4"), os.path.join(EDIT, f"{film}-{VO_DIR}.mp4")
    seconds = json.load(open(os.path.join(VO, "vo.json")))["lines"]
    total, end, timeline = duration(src), 0.0, Film(film)
    args, parts, problems = [], [], []
    for i, (name, anchor) in enumerate(LINES[film]):
        start, length = timeline.at(anchor), seconds[name]["seconds"]
        if start < end + GAP <= start + SLIP:
            print(f"  {name}: starts {end + GAP - start:.2f} s late")
            start = round(end + GAP, 3)
        if start < end + GAP - 1e-6:
            problems.append(f"{name} ({anchor}) at {start} s starts before the line before it ends ({end:.2f} s)")
        end = start + length
        if end > total - 0.3:
            problems.append(f"{name} ends at {end:.2f} s, past the film's end ({total:.2f} s)")
        over = stretches(src, max(0, start - CLEAR), min(total, end + CLEAR))
        if over:
            problems.append(f"{name} ({start:.2f}-{end:.2f} s) is over the reader's voice at "
                            + ", ".join(f"{a:.2f}-{b:.2f}" for a, b in over))
        print(f"  {name}: {start:5.2f}-{end:5.2f}  {seconds[name]['text']}")
        args += ["-i", os.path.join(VO, f"{name}.wav")]
        ms = int(round(start * 1000))
        parts.append(f"[{i + 1}:a]adelay={ms}|{ms}[a{i}]")
    if problems:
        sys.exit(f"{film}: " + f"\n{film}: ".join(problems))
    n = len(parts)
    graph = ";".join(parts) + ";[0:a]aresample=48000,aformat=channel_layouts=stereo[app];[app]" + \
        "".join(f"[a{i}]" for i in range(n)) + f"amix=inputs={n + 1}:normalize=0:duration=longest,apad,atrim=0:{total:.3f}[a]"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", src, *args, "-filter_complex", graph,
                    "-map", "0:v", "-map", "[a]", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                    "-movflags", "+faststart", out], check=True)
    json.dump([dict(line=name, text=seconds[name]["text"], anchor=anchor) for name, anchor in LINES[film]],
              open(os.path.join(EDIT, f"{film}-{VO_DIR}.json"), "w"), indent=1)
    print(f"{out}: {total:.1f} s")


for film in sys.argv[1:] or LINES:
    mix(film)
