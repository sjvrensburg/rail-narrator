#!/usr/bin/env python3
"""Builds the three demo films in OpenScreen from the recorded takes, through its agent tools.

    build-films.py [reading|maths|annotate ...]      # default: all three; output in tools/demo/out/edit/

A film is a title card, cuts of one take, and an end card, with captions on the frame, zooms on what is
being shown, and a voice-over (make-vo.py) only where the application is not reading. Every time below is
a second of the take's own recording (input.jsonl and the take's transcript give them); the script works
out where each lands on the film. The cuts fall in the pauses between the reader's sentences.
Each film is an OpenScreen project in the profile out/edit/os, which its editor can open.
"""
import glob, json, os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, ".."))
from osmcp import OpenScreen

OUT = os.path.abspath(os.path.join(HERE, "..", "out"))
EDIT = os.path.join(OUT, "edit")
PAPER = "Page shown: Vaswani et al., “Attention Is All You Need” (2017), arXiv:1706.03762"
LOOK = dict(wallpaper="#e3dac8", aspectRatio="16:9", padding=36, borderRadius=22, shadowIntensity=0.45,
            cursor=dict(size=1.5))  # the smallest the tool takes
CAPTION = dict(fontSize=46, fontFamily="Inter", bold=True, color="#fbf7ee", background="#211c15", x=50, y=87)
CREDIT = dict(fontSize=20, fontFamily="Inter", bold=False, color="#211c15", background="#f4eee2", x=50, y=96.4, animation="none")

# A zoom is measured from the padded picture, which fills 85% of the frame: 1.5 shows 78% of the window.
# cuts: (from, to) seconds of the take.  captions: (from, to, words).  zooms: (from, to, scale, cx, cy).
# voice: (line of vo.tsv, second of the take it starts at); the first line starts on the title card and
# may run on over the take where the application is silent, the last is on the end card.
FILMS = {
    "reading": dict(
        take="reading-20261209-111535", title="Rail Narrator: read aloud", credit=None,
        cuts=[(1.6, 8.2), (12.75, 20.2), (27.2, 34.1)],
        voice=[("reading-2", 2.5)],
        captions=[(1.9, 5.8, "Open a PDF. Press Play."),
                  (6.0, 8.2, "Every word lights up as it is spoken"),
                  (12.75, 16.4, "Every word lights up as it is spoken"),
                  (16.6, 20.2, "…right where it is printed"),
                  (27.4, 34.1, "And the page keeps up with the voice")],
        zooms=[(6.5, 8.2, 1.5, 0.5, 0.6, "hide"), (12.75, 20.2, 1.5, 0.5, 0.46, "hide"), (27.2, 33.1, 1.5, 0.5, 0.46, "hide")]),
    "maths": dict(
        take="maths-20261209-114133", title="Rail Narrator: maths in plain words", credit=PAPER,
        cuts=[(5.6, 9.6), (15.9, 17.75), (24.6, 40.95)],
        voice=[("maths-2", 8.0)],
        captions=[(5.8, 9.6, "Jump to any section"),
                  (15.9, 17.75, "Click a sentence to start"),
                  (24.7, 29.2, "Prose: read word for word"),
                  (29.4, 34.9, "Equations: explained in plain words"),
                  (35.1, 40.95, "No symbol soup")],
        zooms=[(6.5, 8.7, 1.5, 0.33, 0.4), (24.6, 40.1, 1.5, 0.545, 0.47, "hide")]),
    "annotate": dict(
        take="annotate-20261209-115609", title="Rail Narrator: highlight and note", credit=PAPER,
        cuts=[(17.2, 39.6), (46.9, 50.0)],
        voice=[("annotate-2", 30.4)],
        captions=[(17.3, 19.9, "Hear something worth keeping?"),
                  (20.1, 25.6, "Press H: highlighted, and it keeps reading"),
                  (25.9, 29.7, "H again for the next one"),
                  (30.0, 35.6, "Press N: pause and add a note"),
                  (35.9, 39.6, "Space, and it reads on"),
                  (46.9, 50.0, "Every highlight and note, one click away")],
        zooms=[(17.2, 29.4, 1.5, 0.5, 0.44, "hide"), (30.3, 35.3, 1.8, 0.37, 0.5, "hide"),
               (36.2, 39.6, 1.6, 0.47, 0.44, "hide"), (46.9, 49.1, 1.5, 0.33, 0.45)]),
}


def build(o, name, f):
    vo = json.load(open(os.path.join(EDIT, "vo", "vo.json")))["lines"]
    cards = json.load(open(os.path.join(HERE, "cards.json")))
    take = glob.glob(os.path.join(OUT, f["take"], "recording-*.mp4"))[0]
    p = o.call("createProject", title=f["title"], videoPath=take)
    pid = p["projectId"]
    call = lambda tool, **a: o.call(tool, projectId=pid, **a)
    doc = call("getCurrentDocument")
    for z in doc["zoomRanges"]:  # the zooms planned from the clicks; the film's own are placed below
        call("removeModifier", id=z["id"])
    call("setEditorSettings", **LOOK)
    first, asset = doc["clips"][0]["id"], doc["primaryAssetId"]

    # The timeline: title card, the cuts, end card. `starts` is where each cut begins on the film.
    title = call("importMedia", path=os.path.join(EDIT, "cards", name + "-title.mp4"), kind="video")["assetId"]
    end = call("importMedia", path=os.path.join(EDIT, "cards", name + "-end.mp4"), kind="video")["assetId"]
    call("setClipRange", clipId=first, sourceStartSec=f["cuts"][0][0], sourceEndSec=f["cuts"][0][1])
    call("insertClip", assetId=title, beforeClipId=first)
    for a, b in f["cuts"][1:]:
        call("insertClip", assetId=asset, sourceStartSec=a, sourceEndSec=b)
    call("insertClip", assetId=end)
    t, starts = cards[name + "-title"]["seconds"], []
    for a, b in f["cuts"]:
        starts.append(t); t += b - a
    end_at, total = t, t + cards[name + "-end"]["seconds"]

    def at(sec):  # a second of the take -> a second of the film
        for (a, b), s in zip(f["cuts"], starts):
            if a - 1e-6 <= sec <= b + 1e-6:
                return round(s + sec - a, 3)
        raise ValueError(f"{name}: {sec} s of the take is cut out of the film")

    for a, b, scale, cx, cy, *hide in f["zooms"]:  # "hide": the pointer is idle there, and in the way
        call("addZoom", startSec=at(a), endSec=at(b), customScale=scale, focus=dict(cx=cx, cy=cy), focusMode="manual",
             hideCursor=bool(hide))
    shown = None
    for a, b, words in f["captions"]:  # a caption carried over a cut does not animate in again
        call("addAnnotation", startSec=at(a), endSec=at(b), text=words,
             animation="none" if words == shown else "rise", **CAPTION)
        shown = words
    if f["credit"]:
        call("addAnnotation", startSec=starts[0], endSec=end_at, text=f["credit"], **CREDIT)

    lines = [(name + "-1", 0.35)] + [(n, at(s)) for n, s in f["voice"]] + [(name + "-3", end_at + 0.45)]
    for line, start in lines:
        a = call("importMedia", path=os.path.join(EDIT, "vo", line + ".wav"), kind="audio")["assetId"]
        call("addAudio", assetId=a, startSec=start, kind="voiceover", gainDb=float(os.environ.get("RN_DEMO_VO_GAIN", 0)))
        if start + vo[line]["seconds"] > total:
            raise ValueError(f"{line} runs past the end of {name}")

    path = os.path.join(EDIT, name + ".mp4")
    if not os.environ.get("RN_DEMO_NO_EXPORT"):
        call("exportVideo", path=path, quality="good", fps=60)
    report = call("getAudioReport")
    sheet = call("getContactSheet", count=24)
    json.dump(dict(projectId=pid, film=path, seconds=round(total, 2), cuts=f["cuts"], starts=starts,
                   voice=lines, audio=report, sheet=sheet.get("_images")),
              open(os.path.join(EDIT, name + ".json"), "w"), indent=1)
    print(name, round(total, 2), "s", json.dumps({k: report.get(k) for k in ("integratedLufs", "truePeakDbtp", "durationSec")}),
          sheet.get("_images"))


if __name__ == "__main__":
    with OpenScreen(os.path.join(EDIT, "os"), image_dir=os.path.join(EDIT, "frames")) as o:
        for name in sys.argv[1:] or FILMS:
            build(o, name, FILMS[name])
