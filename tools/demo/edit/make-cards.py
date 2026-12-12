#!/usr/bin/env python3
"""Title and end cards for the films, in the website's look (site/system.css, site/style.css: bone paper,
ink, the amber accent, Instrument Serif and Inter from site/fonts), as short silent videos.

    make-cards.py [OUT_DIR [NAME ...]]   # default tools/demo/out/edit/cards, every card; needs google-chrome and ffmpeg

A card is drawn by Chrome one layer at a time (the brand row, the headline, the footer) on a transparent
page, and ffmpeg lets the layers rise in one after another. cards.json gives each card's words and length.
"""
import json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
SITE = os.path.abspath(os.path.join(HERE, "..", "..", "..", "site"))
OUT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "..", "out", "edit", "cards"))
BONE, INK, STONE, ACCENT = "#f4eee2", "#211c15", "#655c4d", "#9a5317"
LAYERS = ["brand", "headline", "footer"]

PAGE = """<!doctype html><meta charset="utf-8"><style>
@font-face {{ font-family: 'Inter'; font-weight: 400 600; src: url(file://{site}/fonts/inter-var.woff2); }}
@font-face {{ font-family: 'Instrument Serif'; src: url(file://{site}/fonts/instrument-serif.woff2); }}
@font-face {{ font-family: 'Instrument Serif'; font-style: italic; src: url(file://{site}/fonts/instrument-serif-italic.woff2); }}
@font-face {{ font-family: 'IBM Plex Mono'; src: url(file://{site}/fonts/ibm-plex-mono-400.woff2); }}
html, body {{ margin: 0; width: 1920px; height: 1080px; background: transparent; overflow: hidden; }}
body {{ box-sizing: border-box; padding: 130px 150px; display: flex; flex-direction: column; color: {ink};
       font-family: Inter, sans-serif; }}
.layer {{ visibility: hidden; }} .layer.{show} {{ visibility: visible; }}
.brand {{ display: flex; align-items: center; gap: 26px; font: italic 58px 'Instrument Serif', serif; }}
.brand img {{ height: 84px; }}
.headline {{ font: {size}px/1.04 'Instrument Serif', serif; letter-spacing: -0.02em; margin: auto 0; max-width: 1560px; }}
.headline em {{ color: {accent}; }}
.footer {{ font-size: 34px; color: {stone}; }} .footer b {{ color: {accent}; font-weight: 400; }}
.footer .url {{ font-family: 'IBM Plex Mono', monospace; color: {ink}; }}
</style>
<div class="layer brand"><img src="file://{site}/img/logo.svg">Rail Narrator</div>
<div class="layer headline">{headline}</div>
<div class="layer footer">{footer}</div>"""


def run(*a):
    subprocess.run(a, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


os.makedirs(OUT, exist_ok=True)
only = set(sys.argv[2:])
for name, card in json.load(open(os.path.join(HERE, "cards.json"))).items():
    if only and name not in only:
        continue
    pngs = []
    for layer in LAYERS:
        page, png = os.path.join(OUT, f"{name}.{layer}.html"), os.path.join(OUT, f"{name}.{layer}.png")
        open(page, "w").write(PAGE.format(site=SITE, show=layer, ink=INK, stone=STONE, accent=ACCENT,
                                          size=card.get("size", 150), headline=card["headline"], footer=card["footer"]))
        run("google-chrome", "--headless=new", "--disable-gpu", "--hide-scrollbars", "--window-size=1920,1080",
            "--default-background-color=00000000", "--allow-file-access-from-files", f"--screenshot={png}", "file://" + page)
        os.remove(page)
        pngs.append(png)
    d, inputs, chain, last = card["seconds"], [], [], "[0:v]"
    for i, png in enumerate(pngs):
        start = 0.15 + 0.3 * i  # the layers rise in one after another, each over half a second
        inputs += ["-loop", "1", "-t", str(d), "-i", png]
        chain.append(f"[{i + 1}:v]format=rgba,fade=in:st={start}:d=0.5:alpha=1[l{i}]")
        chain.append(f"{last}[l{i}]overlay=x=0:y='30*pow(1-min(1\\,max(0\\,(t-{start})/0.6))\\,3)'[o{i}]")
        last = f"[o{i}]"
    run("ffmpeg", "-y", "-f", "lavfi", "-t", str(d), "-i", f"color=c={BONE}:s=1920x1080:r=60", *inputs,
        "-f", "lavfi", "-t", str(d), "-i", "anullsrc=r=48000:cl=stereo",
        "-filter_complex", ";".join(chain), "-map", last, "-map", f"{len(pngs) + 1}:a",
        "-c:v", "libx264", "-crf", "12", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", os.path.join(OUT, name + ".mp4"))
    for png in pngs:
        os.remove(png)
    print(name, d)
