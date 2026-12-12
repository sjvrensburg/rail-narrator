#!/usr/bin/env python3
"""The films' voice-over: by default Rupert, of a ZONOS3-Mini server on 127.0.0.1:19191, as the first
films had; or a locked voice of a VoxCPM2 speech server (RN_DEMO_VO_ENGINE=voxcpm2,
github.com/sjvrensburg/voxcpm2-speech-server, on 127.0.0.1:8115), as RailReader2's and RailMark's have.

    make-vo.py [NAME_PREFIX ...]   # e.g. maths; default every line of vo.tsv; needs whisper.cpp

It must be a voice nobody takes for the reader's own: the takes read in Maeve, a British woman, as a
new installation does (run-take.sh, RN_DEMO_VOICE), so not the sister films' "analyst", who is one too.
Never Phonon here: it is the voice of the product.

Each line of vo.tsv is spoken with a few seeds; the first take that Whisper hears as the words written
is kept, trimmed of silence and brought to -16 LUFS, the level the reader's voice has in the takes.
Nothing is kept that was not heard back correctly, and it must be heard right twice: with Whisper told
the application's name, and without (a viewer is told nothing). A line already made with the same
words, voice and post-processing is left as it is (RN_DEMO_VO_FORCE=1 makes all again,
RN_DEMO_VO_REMAKE=maths-2,reel-3 those lines). VoxCPM2 lines must come back with the server's "default"
post (the voice isolator, which removes a steady ~197 Hz tone the model puts under the speech): a
server that fell back to another preset stops the run (RN_DEMO_VO_POST names another). Writes
out/edit/vo/<name>.wav and vo.json (each line's length); RN_DEMO_VO_DIR names another folder than
"vo", so a second voice can be made beside the first.

A third column in vo.tsv is what the engine is given in place of the words, for a word it reads the
wrong way ("Papers red aloud": Whisper spells both readings "read", so only an ear can check it).
"""
import json, os, re, subprocess, sys, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.abspath(os.path.join(HERE, "..", "out", "edit", os.environ.get("RN_DEMO_VO_DIR", "vo")))
ENGINE = os.environ.get("RN_DEMO_VO_ENGINE", "zonos")
VOXCPM2 = os.environ.get("RN_DEMO_VOXCPM2", "http://127.0.0.1:8115")
ZONOS = os.environ.get("RN_DEMO_ZONOS", "http://127.0.0.1:19191")
VOICE = os.environ.get("RN_DEMO_VO_VOICE", "storyteller" if ENGINE == "voxcpm2" else "default_3765f0d1140c05c0")  # Rupert
WHISPER = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER", "~/src/whisper.cpp/build-rocm/bin/whisper-cli"))
MODEL = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER_MODEL", "~/src/whisper.cpp/models/ggml-large-v3.bin"))
# "default" (isolator, treble shelf, warmth) was tuned by ear on "analyst"; on the baritone it sounded
# underwater and measured 2 to 6 dB duller above 2 kHz than the take the voice was chosen from, so the
# storyteller is sent as the model made it. Its lines are too short for the ~197 Hz tone to grow.
POST = os.environ.get("RN_DEMO_VO_POST", "none" if VOICE == "storyteller" else "default") if ENGINE == "voxcpm2" else None
SEEDS = [int(s) for s in os.environ.get("RN_DEMO_VO_SEEDS", "7,11,23,42,101,202,303,404").split(",")]


def words(s):
    """What must be heard: lower-case words, however Whisper spells the ones it spells several ways."""
    s = s.lower().replace("pdf", "p d f").replace("maths", "math").replace("read-aloud", "read aloud")
    s = s.replace("open-source", "open source").replace("colour", "color").replace("'", "").replace("’", "")
    return re.findall(r"[a-z0-9]+", s)


def heard(wav, prompt=True):
    # Not a prompt that ends like a line's opening: Whisper then drops those words from what it reports.
    r = subprocess.run([WHISPER, "-m", MODEL, "-f", wav, "-nt", "-np", "-l", "en"]
                       + (["--prompt", "Rail Narrator, PDF, maths."] if prompt else []),
                       capture_output=True, text=True)
    return " ".join(r.stdout.split())


def duration(path):
    return float(subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0",
                                 path], capture_output=True, text=True).stdout)


os.makedirs(OUT, exist_ok=True)
index = os.path.join(OUT, "vo.json")
report = json.load(open(index))["lines"] if os.path.exists(index) else {}
prefixes = sys.argv[1:]
ONLY = [n for n in os.environ.get("RN_DEMO_VO_REMAKE", "").split(",") if n]   # lines to make again
for line in open(os.path.join(HERE, "vo.tsv")):
    name, text, *say = line.rstrip("\n").split("\t")
    say = say[0] if say and say[0] else text   # what the engine is given, where it would misread the words
    if prefixes and not any(name.startswith(p + "-") for p in prefixes):
        continue
    final = os.path.join(OUT, name + ".wav")
    made = report.get(name, {})
    if (made.get("text"), made.get("say", made.get("text")), made.get("voice"), made.get("post")) \
            == (text, say, f"{ENGINE}/{VOICE}", POST) \
            and os.path.exists(final) and not os.environ.get("RN_DEMO_VO_FORCE") and name not in ONLY:
        continue
    for seed in SEEDS:
        raw = os.path.join(OUT, f"{name}.seed{seed}.wav")
        url, model = (VOXCPM2, "voxcpm2") if ENGINE == "voxcpm2" else (ZONOS, "zonos3")
        body = {"model": model, "voice": VOICE, "input": say, "response_format": "wav", "seed": seed}
        if POST:
            body["post"] = POST
        req = urllib.request.Request(url + "/v1/audio/speech", json.dumps(body).encode(),
                                     {"content-type": "application/json"})
        with urllib.request.urlopen(req, timeout=900) as r:
            if POST and r.headers.get("X-Post") != POST:
                sys.exit(f"{name}: the server used post={r.headers.get('X-Post')}, not {POST} "
                         "(is the voice isolator installed? see its /health)")
            open(raw, "wb").write(r.read())
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", raw, "-ar", "16000", "-ac", "1", raw + ".16k.wav"], check=True)
        got = heard(raw + ".16k.wav")
        ok = words(got) in (words(text), words(say))
        if ok:
            cold = heard(raw + ".16k.wav", prompt=False)
            ok = words(cold) in (words(text), words(say))
            got = got if ok else f"{got} | unprompted: {cold}"
        os.remove(raw + ".16k.wav")
        print(f"{name} seed {seed}: {'ok ' if ok else 'NO '} {got}", flush=True)
        if ok:
            subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", raw, "-af",
                            "silenceremove=start_periods=1:start_threshold=-45dB:start_silence=0.05,areverse,"
                            "silenceremove=start_periods=1:start_threshold=-45dB:start_silence=0.15,areverse,"
                            "loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000", "-ac", "2", final], check=True)
            report[name] = {"text": text, "say": say, "voice": f"{ENGINE}/{VOICE}", "post": POST, "seed": seed,
                            "seconds": round(duration(final), 2), "heard": got}
            os.remove(raw)
            break
        os.remove(raw)
    else:
        sys.exit(f"{name}: no take was heard back as written")
    json.dump({"engine": ENGINE, "voice": VOICE, "lines": report}, open(index, "w"), indent=1)
wanted = [l.split("\t")[0] for l in open(os.path.join(HERE, "vo.tsv"))]
for name in [n for n in report if n not in wanted]:   # a line taken out of vo.tsv
    del report[name]
    if os.path.exists(os.path.join(OUT, name + ".wav")):
        os.remove(os.path.join(OUT, name + ".wav"))
json.dump({"engine": ENGINE, "voice": VOICE, "lines": report}, open(index, "w"), indent=1)
print(json.dumps({k: v["seconds"] for k, v in report.items()}))
