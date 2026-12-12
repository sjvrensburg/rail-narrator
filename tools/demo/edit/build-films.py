#!/usr/bin/env python3
"""Builds the three demo films in OpenScreen from the recorded takes, through its agent tools.

    build-films.py [reading|maths|annotate ...]      # default: all three; output in tools/demo/out/edit/

A film is a title card, cuts of one take and an end card (make-cards.py), with captions and a few zooms
on what is being shown; it carries the reader's own voice, and mix-vo.py adds the voice-over where the
reader is silent. Every time below is an anchor in the take (timeline.py: `play+0.3`, `key:h:2`, and
for the reader's sentences `say:3`, `said:3`), so a take can be recorded again without re-timing its
film. Each film is an OpenScreen project in the profile out/edit/os, which its editor can open, and
<film>.json says where each cut lands on the film. The reel is cut from these films (make-reel.py).

The window keeps to itself: captions stand in the band of wallpaper under it and the paper's credit in
the band above, so neither covers the page being read. For the same reason a zoom is not OpenScreen's
(which enlarges the whole frame, wallpaper and captions' places included) but is made afterwards by
ffmpeg inside the window, which stays where it is with its corners and shadow.

Do not cut inside a passage the viewer is following: a cut's edges go in the reader's silences
(`said:3+0.25`), and the build stops at an edge that falls in speech.
"""
import json, os, subprocess, sys, tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, ".."))
from osmcp import OpenScreen
from timeline import EDIT, INNER_X, INNER_Y, INNER_W, INNER_H, RADIUS, Take, silent

PAPER = "Page shown: Vaswani et al., “Attention Is All You Need” (2017), arXiv:1706.03762"
# The website's look (site/system.css): the darker paper as wallpaper, ink captions with bone text.
LOOK = dict(wallpaper="#e3dac8", aspectRatio="16:9", padding=36, borderRadius=22, shadowIntensity=0.45,
            cursor=dict(size=1.5))  # the smallest the tool takes
# The bands of wallpaper above and below the window are 78 px of 1080: y 3.6 and 96.4 are their middles.
CAPTION = dict(fontSize=38, fontFamily="Inter", bold=True, color="#fbf7ee", background="#211c15", x=50, y=96.4)
CREDIT = dict(fontSize=20, fontFamily="Inter", bold=False, color="#211c15", background="#f4eee2", x=50, y=3.6,
              animation="none")
RAMP = 0.5   # seconds a zoom takes to go in, and to come back out

# cuts: (from, to) of the take.  captions: (from, to, words).  zooms: (from, to, scale, cx, cy), where
# cx, cy is the point of the window (0-1) the zoom centres on, as far as the window's edges allow.
# Two zooms that meet (one ends where the next begins) pan from one to the other without coming out.
FILMS = {
    "reading": dict(
        take="reading-20261211-170339", title="Rail Narrator: read aloud", credit=None,
        cuts=[("open-0.2", "quiet:8+0.3")],  # one stretch: a cut inside it would skip words the viewer is following
        captions=[("open-0.1", "plays:1-0.1", "Open a PDF. Press Play."),
                  ("plays:1", "quiet:4", "Every word lights up as it is spoken"),
                  ("plays:4-0.3", "quiet:5+0.2", "…right where it is printed"),
                  ("plays:5-0.3", "quiet:8+0.3", "And the page keeps up with the voice")],
        zooms=[("plays:1+0.8", "quiet:8-0.2", 1.22, 0.5, 0.47)]),
    "maths": dict(
        take="maths-20261211-170135", title="Rail Narrator: maths in plain words", credit=PAPER,
        # The first cut is the heading chosen in the outline; the film skips the sidebar closing and the
        # scroll, and comes back as the pointer goes to the sentence. It reads on from the click uncut.
        cuts=[("click:2-0.5", "click:4+1.1"), ("play-0.6", "quiet:64+0.35")],
        captions=[("click:2-0.4", "click:4+1.1", "Jump to any section"),
                  ("play-0.6", "plays:62-0.1", "Click a sentence to start there"),
                  ("plays:62", "quiet:63+0.2", "Prose: read word for word"),
                  ("plays:63-0.3", "plays:63+4.4", "Equations: explained in plain words"),
                  ("plays:63+4.5", "quiet:64+0.35", "…not read out symbol by symbol")],
        zooms=[("click:2-0.2", "click:4+0.8", 1.6, 0.0, 0.2),          # the outline
               ("plays:62+0.6", "quiet:64+0.1", 1.18, 0.5, 0.47)]),    # the paragraph and equation (1)
    "annotate": dict(
        take="annotate-20261211-170438", title="Rail Narrator: highlight and note", credit=PAPER,
        # From the silence before the sentence that gets highlighted to the silence after passage 64.
        cuts=[("say:2-0.45", "quiet:65+0.3")],
        captions=[("say:2-0.4", "key:h-0.1", "Hear something worth keeping?"),
                  ("key:h", "plays:63+1.0", "Press H: highlighted, and it reads on"),
                  ("plays:63+1.1", "key:n-0.1", "…without missing a word"),
                  ("key:n", "resume-0.1", "Press N: it waits while you write a note"),
                  ("resume", "click:5+0.3", "Space, and it reads on"),
                  ("click:5+0.4", "quiet:65+0.3", "Every highlight and note, one click away")],
        # The note's card, shown once it is saved, is cut off by the window's right edge (written down in
        # docs/status.md): both zooms look left of it.
        zooms=[("key:n+0.3", "resume+0.3", 1.5, 0.27, 0.5),            # the note being written
               ("resume+0.3", "quiet:65+0.3", 1.6, 0.0, 0.36)]),       # the sidebar's Review notes
}


def inner_zoom(src, dst, zooms, total):
    """Zoom the window's own picture (not the frame around it) over each (from, to, scale, cx, cy)
    of the film, easing in and out; where one zoom ends as the next begins, pan between them."""
    keys = [(0.0, 1.0, zooms[0][3], zooms[0][4])]   # (second, scale, cx, cy), eased from one to the next
    for i, (a, b, scale, x, y) in enumerate(zooms):
        joined_before = i > 0 and abs(zooms[i - 1][1] - a) < 1e-3
        joined_after = i + 1 < len(zooms) and abs(zooms[i + 1][0] - b) < 1e-3
        if not joined_before:
            keys += [(a, 1.0, x, y), (a + RAMP, scale, x, y)]
        keys.append((b - RAMP, scale, x, y))
        if joined_after:
            keys.append((b + RAMP, zooms[i + 1][2], zooms[i + 1][3], zooms[i + 1][4]))
        else:
            keys.append((b, 1.0, x, y))

    def curve(k):   # the keys' k-th value as an expression in t
        e = f"{keys[0][k]}"
        for p, q in zip(keys, keys[1:]):
            if abs(q[k] - p[k]) > 1e-9 and q[0] > p[0]:
                u = f"clip((t-{p[0]:.3f})/{q[0] - p[0]:.3f},0,1)"
                e += f"+{q[k] - p[k]:.4f}*({u}*{u}*(3-2*{u}))"
        return e
    z, cx, cy = curve(1), curve(2), curve(3)
    W, H = INNER_W, INNER_H
    with tempfile.TemporaryDirectory() as tmp:
        mask = os.path.join(tmp, "mask.png")
        subprocess.run(["magick", "-size", f"{W}x{H}", "xc:black", "-fill", "white", "-draw",
                        f"roundrectangle 0,0 {W - 1},{H - 1} {RADIUS},{RADIUS}", mask], check=True)
        graph = (f"[0:v]format=yuv444p,split=3[bg][w0][w1];[w0]crop={W}:{H}:{INNER_X}:{INNER_Y}[base];"
                 f"[w1]crop={W}:{H}:{INNER_X}:{INNER_Y},"
                 f"scale=w='2*ceil({W}*({z})/2)':h='2*ceil({H}*({z})/2)':eval=frame:flags=lanczos[big];"
                 f"[base][big]overlay=x='-clip(({cx})*w-{W}/2,0,w-{W})':y='-clip(({cy})*h-{H}/2,0,h-{H})':"
                 f"eval=frame,format=rgba[zoomed];[1:v]format=gray[m];[zoomed][m]alphamerge[win];"
                 f"[bg][win]overlay={INNER_X}:{INNER_Y},format=yuv420p[v]")
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", src, "-loop", "1", "-framerate", "60", "-i", mask,
                        "-filter_complex", graph, "-map", "[v]", "-map", "0:a?", "-t", f"{total:.3f}",
                        "-c:v", "libx264", "-crf", "15", "-preset", "slow", "-c:a", "copy",
                        "-movflags", "+faststart", dst], check=True)


def build(o, name, f):
    cards = json.load(open(os.path.join(HERE, "cards.json")))
    take = Take(f["take"])
    cuts = [(take.at(a), take.at(b)) for a, b in f["cuts"]]
    for a, b in cuts:   # an edge inside a sentence skips words the viewer is following
        for edge in (a, b):
            if not silent(take.video, edge - 0.06, edge + 0.06):
                raise ValueError(f"{name}: a cut at {edge:.2f} s of the take falls while the reader is speaking")
    p = o.call("createProject", title=f["title"], videoPath=take.video)
    pid = p["projectId"]
    call = lambda tool, **a: o.call(tool, projectId=pid, **a)
    doc = call("getCurrentDocument")
    for z in doc["zoomRanges"]:  # the zooms planned from the clicks; the film's own are made by inner_zoom
        call("removeModifier", id=z["id"])
    call("setEditorSettings", **LOOK)
    first, asset = doc["clips"][0]["id"], doc["primaryAssetId"]

    # The timeline: title card, the cuts, end card. `starts` is where each cut begins on the film.
    title = call("importMedia", path=os.path.join(EDIT, "cards", name + "-title.mp4"), kind="video")["assetId"]
    end = call("importMedia", path=os.path.join(EDIT, "cards", name + "-end.mp4"), kind="video")["assetId"]
    call("setClipRange", clipId=first, sourceStartSec=cuts[0][0], sourceEndSec=cuts[0][1])
    call("insertClip", assetId=title, beforeClipId=first)
    for a, b in cuts[1:]:
        call("insertClip", assetId=asset, sourceStartSec=a, sourceEndSec=b)
    call("insertClip", assetId=end)
    t, starts = cards[name + "-title"]["seconds"], []
    for a, b in cuts:
        starts.append(round(t, 3)); t += b - a
    end_at, total = round(t, 3), round(t + cards[name + "-end"]["seconds"], 3)

    def at(anchor):  # an anchor of the take -> a second of the film
        sec = take.at(anchor)
        for (a, b), s in zip(cuts, starts):
            if a - 1e-6 <= sec <= b + 1e-6:
                return round(s + sec - a, 3)
        raise ValueError(f"{name}: {anchor} ({sec} s of the take) is cut out of the film")

    shown, captions = None, []
    for a, b, words in f["captions"]:  # a caption carried over a cut does not animate in again
        call("addAnnotation", startSec=at(a), endSec=at(b), text=words,
             animation="none" if words == shown else "rise", **CAPTION)
        captions.append((at(a), at(b), words))
        shown = words
    if f.get("credit"):
        call("addAnnotation", startSec=starts[0], endSec=end_at, text=f["credit"], **CREDIT)
    zooms = [(at(a), at(b), scale, cx, cy) for a, b, scale, cx, cy in f["zooms"]]

    path = os.path.join(EDIT, name + ".mp4")
    if not os.environ.get("RN_DEMO_NO_EXPORT"):
        flat = os.path.join(EDIT, name + ".flat.mp4") if zooms else path
        call("exportVideo", path=flat, quality="good", fps=60)
        if zooms:
            inner_zoom(flat, path, zooms, total)
            os.remove(flat)
    report = call("getAudioReport")
    try:
        sheet = call("getContactSheet", count=24)
    except RuntimeError as e:   # seen once straight after an export; the film itself is not affected
        print(f"{name}: no contact sheet ({e})"); sheet = {}
    json.dump(dict(projectId=pid, film=path, take=f["take"], seconds=total, end_at=end_at, cuts=cuts, starts=starts,
                   zooms=zooms, captions=captions, audio=report, sheet=sheet.get("_images")),
              open(os.path.join(EDIT, name + ".json"), "w"), indent=1)
    print(name, total, "s", json.dumps({k: report.get(k) for k in ("integratedLufs", "truePeakDbtp")}), sheet.get("_images"))



if __name__ == "__main__":
    with OpenScreen(os.path.join(EDIT, "os"), image_dir=os.path.join(EDIT, "frames")) as o:
        for name in sys.argv[1:] or FILMS:
            build(o, name, FILMS[name])
