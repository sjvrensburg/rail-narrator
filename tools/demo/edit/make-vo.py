#!/usr/bin/env python3
"""The films' voice-over, spoken by ZONOS3-Mini (a voice other than the one the reader hears in the app).

    make-vo.py [OUT_DIR]     # default tools/demo/out/edit/vo; needs the server on RN_DEMO_ZONOS (see README)

Each line of vo.tsv is spoken with a few seeds; the first take that Whisper hears as the words written is
kept, trimmed of silence and brought to -16 LUFS. Nothing is kept that was not heard back correctly.
"""
import json, os, re, subprocess, sys, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, "..", "out", "edit", "vo")
URL = os.environ.get("RN_DEMO_ZONOS", "http://127.0.0.1:19191")
VOICE = os.environ.get("RN_DEMO_VO_VOICE", "default_3765f0d1140c05c0")  # Rupert, British, male
WHISPER = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER", "~/src/whisper.cpp/build-rocm/bin/whisper-cli"))
MODEL = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER_MODEL", "~/src/whisper.cpp/models/ggml-large-v3.bin"))
SEEDS = [int(s) for s in os.environ.get("RN_DEMO_VO_SEEDS", "7,11,23,42,101,202,303,404").split(",")]


def words(s):
    s = s.lower().replace("pdf", "p d f").replace("maths", "math").replace("narrator", "narrator")
    return re.findall(r"[a-z]+", s)


def heard(wav):
    r = subprocess.run([WHISPER, "-m", MODEL, "-f", wav, "-nt", "-np", "-l", "en",
                        "--prompt", "Rail Narrator, PDF, maths."], capture_output=True, text=True)
    return " ".join(r.stdout.split())


os.makedirs(OUT, exist_ok=True)
report = {}
for line in open(os.path.join(HERE, "vo.tsv")):
    name, text = line.rstrip("\n").split("\t")
    final = os.path.join(OUT, name + ".wav")
    for seed in SEEDS:
        raw = os.path.join(OUT, f"{name}.seed{seed}.wav")
        body = json.dumps({"model": "zonos3", "voice": VOICE, "input": text, "response_format": "wav", "seed": seed})
        req = urllib.request.Request(URL + "/v1/audio/speech", body.encode(), {"content-type": "application/json"})
        open(raw, "wb").write(urllib.request.urlopen(req, timeout=300).read())
        subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", raw, "-ar", "16000", "-ac", "1", raw + ".16k.wav"], check=True)
        got = heard(raw + ".16k.wav")
        os.remove(raw + ".16k.wav")
        ok = words(got) == words(text)
        print(f"{name} seed {seed}: {'ok ' if ok else 'NO '} {got}")
        if ok:
            subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", raw, "-af",
                            "silenceremove=start_periods=1:start_threshold=-45dB:start_silence=0.05,areverse,"
                            "silenceremove=start_periods=1:start_threshold=-45dB:start_silence=0.15,areverse,"
                            "loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000", "-ac", "2", final], check=True)
            d = float(subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", final],
                                     capture_output=True, text=True).stdout)
            report[name] = {"text": text, "seed": seed, "seconds": round(d, 2), "heard": got}
            os.remove(raw)
            break
        os.remove(raw)
    else:
        sys.exit(f"{name}: no take was heard back as written")
json.dump({"voice": VOICE, "lines": report}, open(os.path.join(OUT, "vo.json"), "w"), indent=1)
print(json.dumps({k: v["seconds"] for k, v in report.items()}))
