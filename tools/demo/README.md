# Demo takes

Records Rail Narrator with [OpenScreen](https://github.com/getopenscreen/openscreen) in a private X11 session, so a take can be made unattended and repeated.

```bash
tools/demo/run-take.sh tools/demo/scripts/reading.sh site/samples/smoothing-note.pdf
tools/demo/run-take.sh tools/demo/scripts/reading.sh paper.pdf --shot-only   # a picture of the screen, to find coordinates
```

`tools/demo/export-take.sh <take dir> [out.mp4]` renders a take with OpenScreen's cursor, background and zooms. `RN_DEMO_QUALITY=medium` (720p) gives a smaller file for a preview.

A take records the installed AppImage as a reader runs it, with the voice, layout model and word aligner it carries; only the formula model, which a release leaves to the reader to download, is linked in from the reader's own profile. A build from source (`RAIL_NARRATOR` naming something other than an AppImage) carries none of that: run `tools/demo/setup-models.sh` once, which copies Phonon's library, the layout model and the word aligner's files out of the installed AppImage into `tools/demo/models/` (not tracked).

OpenScreen draws its cursor five times the system size by default; takes set it to 1.1 (`RN_DEMO_CURSOR_SIZE`) in `take.openscreen`.

Needs `labwc`, `wlr-randr` and `Xwayland` (or `Xvfb`), `openbox`, `xdotool`, ImageMagick (`import`), `bc`, PipeWire (`pactl`), OpenScreen 2.4 and the Rail Narrator AppImage (`RAIL_NARRATOR`, `OPENSCREEN` override the paths). Knobs: `RN_DEMO_X` (auto, xwayland, xvfb), `RN_DEMO_VOICE` (the reader's voice, Maeve), `RN_DEMO_UI_SCALE` (1.25), `RN_DEMO_SETTINGS` (more `settings.json` fields), `RN_DEMO_KEY`, `RN_DEMO_FORMULA`, `LOAD_WAIT`.

## What a take is

`tools/demo/out/<script>-<time>/` (not tracked):

| File | What it holds |
|---|---|
| `recording-*.mp4` | 1920×1080, 60 fps, the application's own audio (a private null sink) |
| `recording-*.mp4.cursor.json` | OpenScreen's pointer and click samples; the editor's cursor styling and auto-zoom read it |
| `take.openscreen` | OpenScreen project that references the recording |
| `input.jsonl` | every move, click, wheel, key and named `step`, in seconds after the recorder said "Recording started" |
| `follow.log` | the reader's own camera/frame log (`RN_FOLLOW_LOG=1`): the page and camera rectangle over time, and each late frame |
| `preparation.log` | the reader's own passage log (`RN_PREP_LOG=1`): when each passage was played, which the edit's `plays:63` anchors read |
| `speech.json` | made by the edit: the reader's stretches of speech in the take's sound, with what Whisper hears in each |
| `manifest.json` | script, document, duration, X server, application, voice, start time (UTC and Unix) |

`input.jsonl` and the video can be about 0.1 s apart. Line them up on a click if frame accuracy matters.

## How it is kept apart from the real desktop

- The session runs under its own `dbus-run-session`, so no portal can open a picker on your screen.
- The X server is a rootful Xwayland inside a headless labwc (its socket in the take's folder), so the application has hardware GL and the page glides as it does on a desktop; under Xvfb (`RN_DEMO_X=xvfb`, or no render node) it draws on the CPU. Nothing appears on a screen.
- The take is an X11 session whatever it is started from: `XDG_SESSION_TYPE=x11` and no `WAYLAND_DISPLAY`. With a Wayland desktop's values OpenScreen asks the ScreenCast portal and the take never starts.
- The reader and OpenScreen use throwaway profiles inside the take folder; neither your settings nor your recordings are read or written.
- Audio goes to a null sink created for the take and removed afterwards.
- Cleanup finds the application by the take's own folder, never by name: the reader may be running their own copy.

## Writing a script

A script sets `DURATION` (seconds, fixed up front: OpenScreen's CLI records for a set time) and defines `take()`, using `pause`, `step NAME`, `ptr_to X Y [ms]`, `click_at X Y`, `click`, `wheel down|up N`, `key KEYSYM`, `typing TEXT`, `shot NAME`, and `mark` with `wait_until SECONDS` (`lib.sh`). The reader's sentences come at fixed times after the click that starts them, so a key meant for a silence is timed from that click (`mark`, then `wait_until 23.45`), not by adding up pauses; `python3 tools/demo/edit/timeline.py tools/demo/out/<take>` lists a take's events, passages and sentences with their times. Key names are X keysyms (`Control_L+p`, not `ctrl+p`). Every document is narrated first with `rail-narrator narrate --allow-uninterpreted` (so the audio is the same on every take); for a maths take, set `USE_NARRATION=path/to/paper.narration` made with the interpreter, or `NARRATE_ARGS=`.

## The maths take

`scripts/maths.sh` reads "Attention Is All You Need" (`tools/demo/fetch-paper.sh` fetches it into an untracked file; it is credited on screen, never committed). It chooses section 3.2.1 in the outline, scrolls, and clicks the sentence before equation (1), so the maths comes about ten seconds in. Every take names Claude as the maths model, as a new installation does, and speaks its answers from `tools/demo/cache/` with no call and no key. When the cache has no answer (a new prompt version, another passage) the equation is read by rule: run the take once with `RN_DEMO_KEY=ANTHROPIC_API_KEY` to ask the model (the key is handed to the reader alone through `obsidian-keys`; a few passages, a few cents), and check `timeline.py`'s listing for what passage 63 says.

## The annotation take

`scripts/annotate.sh`, on the same paper and start: it turns to page 4 with the page buttons (not the outline, see `docs/status.md`), scrolls, clicks the sentence before equation (1), highlights with H while it reads, takes a note with N in the silence after the equation, saves it with Enter, resumes with Space and opens the sidebar's Review notes while the next, plain passage is read (at the next interpreted passage the sidebar turns to Maths review by itself).

## The films (`edit/`)

Three films of about forty seconds (reading, maths, annotate) and a reel of about a minute cut from
them. A film is a take cut in OpenScreen: a title card, the cuts, an end card, captions in the band
under the window, zooms inside the window, the reader's own voice, and a voice-over where the reader
is silent. How and why, and what to change for another application: `docs/demo-videos.md`.

```bash
python3 tools/demo/edit/make-cards.py     # cards.json -> out/edit/cards/*.mp4, in the website's look
python3 tools/demo/edit/make-vo.py        # the lines of vo.tsv that changed -> out/edit/vo/*.wav, each checked by Whisper
python3 tools/demo/edit/build-films.py    # out/edit/{reading,maths,annotate}.mp4 and .json (1080p, 60 fps; the reader's voice only)
python3 tools/demo/edit/make-reel.py      # out/edit/reel.mp4 and reel.json, from the three films
python3 tools/demo/edit/mix-vo.py         # out/edit/<film>-vo.mp4, all four: the films as they are shown
python3 tools/demo/edit/make-web.py       # site/video/reel.{mp4,webp,vtt}: the website's copy, poster and captions
```

Order matters: a rebuilt film needs the reel rebuilt, then both mixed again, then the website's copy
made again. Move films someone has already seen aside before overwriting them (`out/edit/first-films/`
holds the films of 2026-12-09).

- **Times are anchors, not seconds** (`edit/timeline.py`): `play-0.6` (the take script's `step play`),
  `key:n+0.3`, `click:3`, and from the reader itself `plays:63` (passage 63 starts to speak),
  `quiet:64+0.3` (just after the passage before 64 fell silent), `say:3`/`said:3` (the third stretch
  of speech in the take's sound); `title+0.4` and `end+0.4` count from a film's first frame and from
  its end card, and in the reel `annotate:key:n+0.3` names a moment of the film annotate. A new take
  means a new take name in `FILMS[...]["take"]` and nothing else; if more needs re-timing, an anchor
  is missing.
- **Two voices, never at once, and it is measured**: `mix-vo.py` stops at a line laid over the
  reader's voice in the film's own sound, `build-films.py` and `make-reel.py` at a cut that falls
  while the reader is speaking.
- **The voices**: the application reads in its default voice, Maeve (`RN_DEMO_VOICE`), a British
  woman, so the voice-over is a man: Rupert, of a ZONOS3-Mini server on 127.0.0.1:19191 (not kept
  running: start `zonos3-server` with `--port 19191`, on the CPU). `RN_DEMO_VO_ENGINE=voxcpm2`
  is the sister films' server instead, whose `analyst` is a British woman and would be taken for
  Maeve; a man designed there (`storyteller`) sounded dull with the server's post-processing and had
  the model's hum without it. A third column in `vo.tsv` is what the engine is given for a word it
  misreads ("Papers red aloud"); Whisper cannot tell the two readings apart, so listen to such a line.
  `RN_DEMO_VO_DIR` keeps a
  second voice's lines beside the first.
- **Nothing is drawn over the page**: captions in the band under the window (38 pt), the paper's
  credit in the band above, zooms by ffmpeg inside the window (`inner_zoom`; two zooms that meet pan
  from one to the other). Never OpenScreen's `addZoom`, which enlarges the frame and the wallpaper.
- A card must last as long as the line spoken on it; the mix stops if a line runs past the end.
- The look is the website's: `site/system.css` colours, Instrument Serif and Inter from `site/fonts`.
- Checked for each film on 2026-12-11: frames at each caption, zoom and cut; Whisper hears every line
  of the voice-over and of the reader, in order; each film is at about -16 LUFS. Nobody has listened
  to them yet.
