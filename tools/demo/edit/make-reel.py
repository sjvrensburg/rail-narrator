#!/usr/bin/env python3
"""The feature reel: the best moments of the three films, between the reel's own title and end cards.

    make-reel.py [OUT]      # default tools/demo/out/edit/reel.mp4; needs ffmpeg and ImageMagick

Run after build-films.py and make-cards.py. The segments are cut from the exported films, so their
captions, pointer, zooms and the reader's voice come along; each is given as two anchors of its film's
take (timeline.py), so it stays on its action when a film is rebuilt. A segment's edges are placed in
the reader's silences (`said:3+0.25`), never inside a sentence: the build stops at an edge that falls in
speech. Cards crossfade into the footage; between two pieces of footage the fade is three frames,
because a longer one lays one page of text over another. The reel cards are full-frame like every
card; they are set into the films' frame (wallpaper, padding, rounded corners, shadow) by laying them
over a frame of a film's own title card, so the reel opens and closes in the same frame as the footage.
Writes reel.json (where each segment lands) for mix-vo.py.
"""
import json, os, subprocess, sys, tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from timeline import EDIT, INNER_X, INNER_Y, INNER_W, INNER_H, RADIUS, Film, duration, silent

OUT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(EDIT, "reel.mp4"))
FADE, CUT = 0.4, 0.05   # card <-> footage, footage <-> footage

# (film, from, to); each starts with its caption on screen and ends in a silence of the reader's.
SEGMENTS = [
    ("reading", "press-play-1.0", "quiet:5+0.25"),     # Play; the title, the abstract's first sentence, each word lit
    ("maths", "plays:63-0.4", "quiet:64+0.3"),         # the lead-in and equation (1), in plain words
    ("annotate", "say:2-0.45", "plays:63-0.3"),        # H: highlighted while it reads on
    ("annotate", "key:n-0.15", "quiet:65+0.3"),         # N: a note; Space; the sidebar's Review notes
]


def run(*cmd):
    subprocess.run(cmd, check=True)


def framed_card(name, tmp):
    """A reel card set into the films' frame."""
    plate, mask = os.path.join(tmp, "plate.png"), os.path.join(tmp, "mask.png")
    if not os.path.exists(plate):
        run("ffmpeg", "-v", "error", "-y", "-ss", "2", "-i", os.path.join(EDIT, "reading.mp4"),
            "-frames:v", "1", plate)
        run("magick", "-size", f"{INNER_W}x{INNER_H}", "xc:black", "-fill", "white", "-draw",
            f"roundrectangle 0,0 {INNER_W - 1},{INNER_H - 1} {RADIUS},{RADIUS}", mask)
    out = os.path.join(tmp, f"{name}.mp4")
    run("ffmpeg", "-v", "error", "-y", "-loop", "1", "-i", plate,
        "-i", os.path.join(EDIT, "cards", f"{name}.mp4"), "-loop", "1", "-i", mask,
        "-filter_complex",
        f"[1:v]scale={INNER_W}:{INNER_H}:flags=lanczos,format=rgba[c];[2:v]format=gray[m];"
        f"[c][m]alphamerge[cm];[0:v][cm]overlay={INNER_X}:{INNER_Y}:shortest=1,fps=60,format=yuv420p[v]",
        "-map", "[v]", "-map", "1:a", "-c:v", "libx264", "-crf", "16", "-preset", "slow",
        "-c:a", "aac", "-shortest", out)
    return out


def main():
    films = {name: Film(name) for name in {s[0] for s in SEGMENTS}}
    segments = []
    for film, a, b in SEGMENTS:
        f = films[film]
        a, b = f.of_take(f.take.at(a), a), f.of_take(f.take.at(b), b)
        src = os.path.join(EDIT, f"{film}.mp4")
        for edge in (a, b):   # an edge inside a sentence would cut a word in two
            if not silent(src, edge - 0.06, edge + 0.06):
                sys.exit(f"reel: {film} is cut at {edge:.2f} s of the film, while the reader is speaking")
        segments.append((film, a, b))
    with tempfile.TemporaryDirectory() as tmp:
        clips = [(framed_card("reel-title", tmp), None, None)]
        clips += [(os.path.join(EDIT, f"{film}.mp4"), a, b) for film, a, b in segments]
        clips.append((framed_card("reel-end", tmp), None, None))
        args, parts, lengths = [], [], []
        for i, (path, a, b) in enumerate(clips):
            if a is None:
                args += ["-i", path]
                lengths.append(duration(path))
            else:
                args += ["-ss", f"{a}", "-t", f"{b - a}", "-i", path]
                lengths.append(b - a)
            parts.append(f"[{i}:v]fps=60,format=yuv420p,setpts=PTS-STARTPTS,settb=1/60000[v{i}]")
        chain, prev, t, starts = [], "v0", 0.0, [0.0]
        for i in range(1, len(clips)):
            fade = FADE if clips[i - 1][1] is None or clips[i][1] is None else CUT
            t += lengths[i - 1] - fade
            starts.append(round(t, 3))
            chain.append(f"[{prev}][v{i}]xfade=transition=fade:duration={fade}:offset={t:.3f}[x{i}]")
            prev = f"x{i}"
        total = t + lengths[-1]
        # Each segment's own sound (the reader's voice), from where its picture starts.
        sound = []
        for i, (path, a, b) in enumerate(clips):
            if a is None:
                continue
            ms = int(round(starts[i] * 1000))
            sound.append(f"[{i}:a]asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo,"
                         f"afade=in:d=0.04,afade=out:st={lengths[i] - 0.04:.3f}:d=0.04,adelay={ms}|{ms}[a{i}]")
        names = "".join(f"[a{i}]" for i, c in enumerate(clips) if c[1] is not None)
        # A silent bed of the reel's whole length: without it the sound track starts at the first segment.
        sound.append(f"anullsrc=r=48000:cl=stereo,atrim=0:{total:.3f}[bed]")
        sound.append(f"[bed]{names}amix=inputs={len(segments) + 1}:normalize=0:duration=first[a]")
        graph = ";".join(parts + chain + sound)
        run("ffmpeg", "-v", "error", "-y", *args, "-filter_complex", graph, "-map", f"[{prev}]",
            "-map", "[a]", "-t", f"{total:.3f}", "-c:v", "libx264", "-crf", "16", "-preset", "slow", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", OUT)
        json.dump(dict(film=OUT, seconds=round(total, 3), end_at=starts[-1],
                       segments=[dict(film=film, **{"from": a, "to": b, "at": s})
                                 for (film, a, b), s in zip(segments, starts[1:-1])]),
                  open(os.path.join(EDIT, "reel.json"), "w"), indent=1)
        print(f"{OUT}: {total:.1f} s")


if __name__ == "__main__":
    main()
