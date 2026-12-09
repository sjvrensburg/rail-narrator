# Demo takes

Records Rail Narrator with [OpenScreen](https://github.com/getopenscreen/openscreen) in a private X11 session, so a take can be made unattended and repeated.

```bash
tools/demo/run-take.sh tools/demo/scripts/reading.sh site/samples/smoothing-note.pdf
tools/demo/run-take.sh tools/demo/scripts/reading.sh paper.pdf --shot-only   # a picture of the screen, to find coordinates
```

`tools/demo/export-take.sh <take dir> [out.mp4]` renders a take with OpenScreen's cursor, background and zooms. `RN_DEMO_QUALITY=medium` (720p) gives a smaller file for a preview.

A build from source carries none of what a release does: run `tools/demo/setup-models.sh` once. It copies Phonon's library, the layout model and the word aligner's files out of the installed AppImage into `tools/demo/models/` (not tracked); Phonon's model and voices and the formula model are read in place from the AppImage's own profile. Takes then show the real voice name, and read maths and highlight words as a release does.

OpenScreen draws its cursor five times the system size by default; takes set it to 1.1 (`RN_DEMO_CURSOR_SIZE`) in `take.openscreen`.

Needs `Xvfb`, `openbox`, `xdotool`, ImageMagick (`import`), `bc`, PipeWire (`pactl`), OpenScreen 2.4 and the Rail Narrator AppImage (`RAIL_NARRATOR`, `OPENSCREEN` override the paths).

## What a take is

`tools/demo/out/<script>-<time>/` (not tracked):

| File | What it holds |
|---|---|
| `recording-*.mp4` | 1920×1080, 60 fps, the application's own audio (a private null sink) |
| `recording-*.mp4.cursor.json` | OpenScreen's pointer and click samples; the editor's cursor styling and auto-zoom read it |
| `take.openscreen` | OpenScreen project that references the recording |
| `input.jsonl` | every move, click, wheel, key and named `step`, in seconds after the recorder said "Recording started" |
| `follow.log` | the reader's own camera/frame log (`RN_FOLLOW_LOG=1`): the passage, page and camera rectangle over time |
| `manifest.json` | script, document, duration, start time (UTC and Unix) |

`input.jsonl` and the video can be about 0.1 s apart. Line them up on a click if frame accuracy matters.

## How it is kept apart from the real desktop

- The session runs under its own `dbus-run-session`, so no portal can open a picker on your screen.
- The reader and OpenScreen use throwaway profiles inside the take folder; neither your settings nor your recordings are read or written.
- Audio goes to a null sink created for the take and removed afterwards.
- Cleanup finds the application by the take's own folder, never by name: the reader may be running their own copy.

## Writing a script

A script sets `DURATION` (seconds, fixed up front: OpenScreen's CLI records for a set time) and defines `take()`, using `pause`, `step NAME`, `ptr_to X Y [ms]`, `click_at X Y`, `click`, `wheel down|up N`, `key KEYSYM`, `typing TEXT` and `shot NAME` (`lib.sh`). Key names are X keysyms (`Control_L+p`, not `ctrl+p`). Every document is narrated first with `rail-narrator narrate --allow-uninterpreted` (so the audio is the same on every take); for a maths take, set `USE_NARRATION=path/to/paper.narration` made with the interpreter, or `NARRATE_ARGS=`.

## The maths take

`scripts/maths.sh` reads "Attention Is All You Need" (`tools/demo/fetch-paper.sh` fetches it into an untracked file; it is credited on screen, never committed). It chooses section 3.2.1 in the outline, scrolls, and clicks the sentence before equation (1), so the maths comes about ten seconds in. Run it once with `RN_DEMO_KEY=ANTHROPIC_API_KEY` to ask the maths model (the key is handed to the reader alone through `obsidian-keys`); the answers go to `tools/demo/cache/`, and later takes read them from there with no call. `tools/demo/setup-models.sh` must have been run once.

## The annotation take

`scripts/annotate.sh`, on the same paper and start: it turns to page 4 with the page buttons (not the outline, see `docs/status.md`), scrolls, clicks the sentence before equation (1), highlights with H while it reads, takes a note with N, saves it with Enter, resumes with Space and ends on the sidebar's Review notes. Run `maths.sh` once with the key first so the answers are cached.

## The films (`edit/`)

A film is a take cut down to about thirty seconds in OpenScreen: a title card, the cuts, an end card,
captions on the frame, zooms on what is shown, and a voice-over where the application is not reading.
How and why, and what to change for another application: `docs/demo-videos.md`.
They are made through OpenScreen's agent tools (`openscreen mcp`), which `osmcp.py` starts in a private
session, so each film is also an OpenScreen project (profile `out/edit/os`) that its editor can open.

```bash
# ZONOS3-Mini speaks the voice-over (a voice other than the reader's); start its server first
python3 tools/demo/edit/make-vo.py        # vo.tsv -> out/edit/vo/*.wav, each take checked with Whisper
python3 tools/demo/edit/make-cards.py     # cards.json -> out/edit/cards/*.mp4, in the website's look
python3 tools/demo/edit/build-films.py    # out/edit/{reading,maths,annotate}.mp4 (1080p, 60 fps)
```

- `build-films.py` holds each film's cuts, captions, zooms and voice-over as seconds of the take's own
  recording, and names the take's folder: a new take means new times (its `input.jsonl`, and the words'
  times from OpenScreen's `transcribe`). Cuts fall in the pauses between the reader's sentences.
- A card must last as long as the line spoken on it; the build stops if the last line runs past the end.
- The look is the website's: `site/system.css` colours, Instrument Serif and Inter from `site/fonts`.
- The films of the paper carry its credit on the frame throughout.
- Checked for each film: Whisper hears every line of the voice-over and of the reader with no overlap,
  and the reader and the voice-over both sit at about -16 LUFS. Nobody has listened to them yet.
