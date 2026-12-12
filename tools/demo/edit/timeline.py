"""Times for the edit scripts, written as anchors in a take instead of bare seconds.

An anchor is a number (seconds) or EVENT[+-OFFSET], where EVENT names something in the take:

    play            the take script's `step play`           (run-take.sh's input.jsonl)
    key:h:2         the second press of H                   (key:n is the first press of N)
    click:3         the third click;  also dblclick, down, up, type
    plays:63        the reader starts speaking passage 63   (its own preparation.log, RN_PREP_LOG)
    quiet:63        ...and the moment it fell silent before that: `quiet:64+0.3` is just after 63
    plays:63:2      the second time passage 63 is played (after a note, say)
    say:4, said:4   the reader's 4th stretch of speech starts, ends   (the take's own sound)
    plays:63+1.5    1.5 s after that

A passage is the plan's own unit and keeps its number from take to take, so a film is written against
passages wherever it can be. A stretch of speech is what the application says between two silences of
at least GAP seconds (a sentence, or a clause before a long comma): found in the take's sound (ffmpeg's
silencedetect) and kept in the take's folder as speech.json, with what Whisper hears in each when
whisper.cpp is there. Stretches place the passages exactly (the log's time is a few hundredths before
the sound) and say where a cut is safe. `timeline.py TAKE` lists all of it, to write a film against.

So a caption, a cut or a voice-over line stays on its action or its sentence when a take is recorded
again, or when another voice needs the lines moved. build-films.py writes <film>.json (its cuts, and
where each lands on the film); make-reel.py writes reel.json. Film (and reel) times add two anchors of
their own: `title+0.4` (from the film's first frame) and `end+0.4` (from the end card's first frame).
"""
import glob, json, os, re, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.abspath(os.path.join(HERE, "..", "out"))
EDIT = os.path.join(OUT, "edit")
# The window inside a film's frame (OpenScreen's padding 36 at 1920x1080), measured on an exported frame.
INNER_X, INNER_Y, INNER_W, INNER_H, RADIUS = 138, 78, 1643, 924, 22
GAP, FLOOR = 0.4, "-45dB"   # the least silence between two stretches of speech, and what counts as silence
WHISPER = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER", "~/src/whisper.cpp/build-rocm/bin/whisper-cli"))
MODEL = os.path.expanduser(os.environ.get("RN_DEMO_WHISPER_MODEL", "~/src/whisper.cpp/models/ggml-large-v3.bin"))


def split(anchor):
    """'read+4.4' -> ('read', 4.4)."""
    m = re.fullmatch(r"(.+?)([+-]\d+(?:\.\d+)?)?", anchor)
    return m.group(1), float(m.group(2) or 0)


def duration(path):
    return float(subprocess.check_output(["ffprobe", "-v", "error", "-show_entries", "format=duration",
                                          "-of", "csv=p=0", path]).decode())


def stretches(path, start=0.0, end=None):
    """The stretches of sound in a file's audio between two times: [(from, to)]."""
    end = duration(path) if end is None else end
    log = subprocess.run(["ffmpeg", "-v", "info", "-ss", f"{start}", "-t", f"{end - start}", "-i", path, "-vn",
                          "-af", f"silencedetect=noise={FLOOR}:d={GAP}", "-f", "null", "-"],
                         capture_output=True, text=True).stderr
    quiet = [(float(a), float(b)) for a, b in
             re.findall(r"silence_start: ([\d.e-]+)[\s\S]*?silence_end: ([\d.e-]+)", log)]
    tail = re.findall(r"silence_start: ([\d.e-]+)", log)
    if tail and (not quiet or float(tail[-1]) > quiet[-1][0]):   # silent to the end
        quiet.append((float(tail[-1]), end - start))
    out, t = [], 0.0
    for a, b in quiet:
        if a - t > 0.08:
            out.append((round(start + t, 3), round(start + a, 3)))
        t = b
    if end - start - t > 0.08:
        out.append((round(start + t, 3), round(end, 3)))
    return out


def silent(path, start, end):
    """Whether a file's audio stays under the floor between two times (for a moment too short for stretches)."""
    log = subprocess.run(["ffmpeg", "-v", "info", "-ss", f"{max(0, start)}", "-t", f"{end - max(0, start)}", "-i", path,
                          "-vn", "-af", "volumedetect", "-f", "null", "-"], capture_output=True, text=True).stderr
    peak = re.search(r"max_volume: (-?[\d.]+|-inf) dB", log)
    return not peak or peak.group(1) == "-inf" or float(peak.group(1)) < float(FLOOR[:-2])


def heard(path, start, end):
    """What Whisper hears in a file's audio between two times ('' without whisper.cpp)."""
    if not os.path.exists(WHISPER):
        return ""
    wav = f"{path}.{os.getpid()}.16k.wav"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-ss", f"{start}", "-t", f"{end - start}", "-i", path, "-vn",
                    "-ar", "16000", "-ac", "1", wav], check=True)
    r = subprocess.run([WHISPER, "-m", MODEL, "-f", wav, "-nt", "-np", "-l", "en"], capture_output=True, text=True)
    os.remove(wav)
    return " ".join(r.stdout.split())


class Take:
    def __init__(self, name):
        self.name, self.dir = name, os.path.join(OUT, name)
        self.events = [json.loads(l) for l in open(os.path.join(self.dir, "input.jsonl")) if l.strip()]
        self.video = glob.glob(os.path.join(self.dir, "recording-*.mp4"))[0]
        self._speech = self._passages = None

    @property
    def speech(self):
        """The reader's stretches of speech in the take: [{"from", "to", "text"}], kept in speech.json."""
        if self._speech is None:
            path = os.path.join(self.dir, "speech.json")
            if not os.path.exists(path):
                found = [{"from": a, "to": b, "text": heard(self.video, max(0, a - 0.15), b + 0.15)}
                         for a, b in stretches(self.video)]
                json.dump(found, open(path, "w"), indent=1)
            self._speech = json.load(open(path))
        return self._speech

    @property
    def passages(self):
        """Each passage as the reader started to play it: [(number, second of the take)]."""
        if self._passages is None:
            t0 = float(open(os.path.join(self.dir, "t0.txt")).read())
            lt = time.localtime(t0)
            day = time.mktime((lt.tm_year, lt.tm_mon, lt.tm_mday, 0, 0, 0, 0, 0, -1))
            self._passages, log = [], os.path.join(self.dir, "preparation.log")
            for line in open(log) if os.path.exists(log) else []:
                m = re.match(r"(\d+):(\d+):([\d.]+) passage (\d+): plays", line)
                if m:
                    t = day + int(m.group(1)) * 3600 + int(m.group(2)) * 60 + float(m.group(3)) - t0
                    if t >= 0:
                        self._passages.append((int(m.group(4)), round(t, 3)))
        return self._passages

    def passage(self, kind, rest):
        number, _, nth = rest.partition(":")
        hits = [t for n, t in self.passages if n == int(number)]
        if len(hits) < int(nth or 1):
            raise ValueError(f"{self.name}: passage {number} is not played {nth or 'at all'} in the take")
        t = hits[int(nth or 1) - 1]
        if kind == "plays":   # where its sound starts
            return next((s["from"] for s in self.speech if s["from"] >= t - 0.15), t)
        return max([s["to"] for s in self.speech if s["to"] <= t + 0.15], default=t)   # quiet: the sound before it ends

    def at(self, anchor):
        """An anchor -> a second of the take's recording."""
        if isinstance(anchor, (int, float)):
            return float(anchor)
        event, offset = split(anchor)
        kind, _, rest = event.partition(":")
        if kind in ("plays", "quiet"):
            return round(self.passage(kind, rest) + offset, 3)
        if kind in ("say", "said"):
            n = int(rest or 1)
            if len(self.speech) < n:
                raise ValueError(f"{self.name}: the reader speaks {len(self.speech)} times, not {n} ('{event}')")
            return round(self.speech[n - 1]["from" if kind == "say" else "to"] + offset, 3)
        arg, nth = rest, 1
        if rest.rpartition(":")[2].isdigit():
            arg, nth = rest.rpartition(":")[0], int(rest.rpartition(":")[2])
        if rest.isdigit() and kind != "key":
            arg, nth = "", int(rest)
        hits = [e["t"] for e in self.events
                if (e["ev"] == "step" and not rest and e["name"] == kind)
                or (e["ev"] == kind and (not arg or e.get("key") == arg))]
        if len(hits) < nth:
            raise ValueError(f"{self.name}: nothing in input.jsonl for '{event}'")
        return round(hits[nth - 1] + offset, 3)


class Film:
    """A built film: <film>.json, as build-films.py (or make-reel.py, for the reel) wrote it."""
    def __init__(self, name):
        self.name = name
        self.info = json.load(open(os.path.join(EDIT, name + ".json")))
        self.take = Take(self.info["take"]) if self.info.get("take") else None

    def at(self, anchor):
        """An anchor -> a second of the film. A bare number is already a second of the film."""
        if isinstance(anchor, (int, float)):
            return float(anchor)
        event, offset = split(anchor)
        if event == "title":
            return offset
        if event == "end":
            return round(self.info["end_at"] + offset, 3)
        if "segments" in self.info:   # the reel: 'maths:say:2+0.5' is a moment of the film maths
            film, _, rest = anchor.partition(":")
            sec = Film(film).at(rest)
            for s in self.info["segments"]:
                if s["film"] == film and s["from"] - 1e-6 <= sec <= s["to"] + 1e-6:
                    return round(s["at"] + sec - s["from"], 3)
            raise ValueError(f"{self.name}: {anchor} ({sec} s of {film}) is not in the reel")
        return self.of_take(self.take.at(anchor), anchor)

    def of_take(self, sec, what=None):
        """A second of the take -> a second of the film."""
        for (a, b), s in zip(self.info["cuts"], self.info["starts"]):
            if a - 1e-6 <= sec <= b + 1e-6:
                return round(s + sec - a, 3)
        raise ValueError(f"{self.name}: {what or sec} ({sec} s of the take) is cut out of the film")


if __name__ == "__main__":   # timeline.py TAKE: what a film of this take can be written against
    take = Take(os.path.basename(os.path.normpath(sys.argv[1])))
    rows = [(e["t"], e["ev"] + ":" + str(e.get("name") or e.get("key") or "")) for e in take.events if e["ev"] != "move"]
    rows += [(s["from"], f"say:{i + 1}  (to {s['to']:.2f})  {s['text']}") for i, s in enumerate(take.speech)]
    rows += [(t - 0.001, f"plays:{n}") for n, t in take.passages]
    for t, what in sorted(rows):
        print(f"{t:7.2f}  {what}")
