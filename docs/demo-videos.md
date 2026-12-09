# Making the demo videos

How Rail Narrator's three demo films were made, written so that the same can be done for another
desktop application (RailReader2 is the one in mind). Everything runs unattended on a machine with no
screen: the application is driven by a script, [OpenScreen](https://github.com/getopenscreen/openscreen)
records it, and OpenScreen's own agent tools cut the take into a film. The scripts are in `tools/demo/`;
`tools/demo/README.md` is the reference for their options.

Made with OpenScreen 2.4.0 on Fedora, X11. Nothing here was tried on Wayland or on another version.

## The shape of it

```
take script ──► run-take.sh ──► a take: video + sound, pointer track, input log     (tools/demo/out/<take>/)
vo.tsv      ──► make-vo.py   ──► voice-over lines, each checked by Whisper           (out/edit/vo/)
cards.json  ──► make-cards.py──► title and end cards as short videos                 (out/edit/cards/)
all three   ──► build-films.py ► an OpenScreen project per film, and its MP4         (out/edit/)
```

Two decisions carry most of the result:

- **A take is long and plain; the film is made in the edit.** A take shows one thing from start to end
  at the application's own pace, with no captions and no hurry. Cuts, zooms, captions and the second
  voice are all added afterwards, from a script that can be run again.
- **Everything is a script with times in it.** Nothing was placed by hand in an editor, so a changed
  caption or a new take is a rebuild, and the films stay consistent with one another.

## What must be installed

| For | Needed |
|---|---|
| Recording | OpenScreen, `Xvfb`, `openbox`, `xdotool`, `dbus-run-session`, PipeWire with `pactl` |
| Voice-over | a speech server with OpenAI's `/v1/audio/speech` (here ZONOS3-Mini), `whisper.cpp` with a real model |
| Cards | `google-chrome` (headless), `ffmpeg`, the website's fonts as files |
| Editing | OpenScreen (its `mcp` command), `xvfb-run`, Python 3 |

## 1. Recording a take

`tools/demo/run-take.sh SCRIPT.sh DOCUMENT` does this, and each point below cost a failed run to learn.

- **A private session bus makes OpenScreen record X11 directly.** With a desktop portal answering, it
  asks the portal, which shows a dialogue nobody can click. Under `dbus-run-session` no portal answers
  and `openscreen record --duration N --system-audio --project take.openscreen --json` captures the
  X display. Wait for its "Recording started" line before driving anything, and take that moment as
  time zero for the input log.
- **A display of its own**: `Xvfb :77 -screen 0 1920x1080x24`, and `openbox` with a configuration that
  strips decorations and maximises every window (`tools/demo/openbox-rc.xml`), so the application fills
  the frame exactly.
- **Sound through a null sink of its own**: `pactl load-module module-null-sink sink_name=rn_demo`, and
  the application started with `PIPEWIRE_NODE=rn_demo`. OpenScreen's system-audio capture picks it up,
  nothing is heard in the room, and nothing else on the machine gets into the take.
- **An isolated profile**: the application's `XDG_CONFIG_HOME`, `XDG_DATA_HOME` and `XDG_STATE_HOME`
  point into the take's folder, with the settings the take needs written there beforehand. The
  developer's own settings, recent files and notes never appear. Caches worth keeping between takes
  (here the maths model's answers) go in one shared `XDG_CACHE_HOME`.
- **The interface is enlarged for the camera**: text 25% larger than a reader would have it. A
  1920×1080 recording is watched at phone size.
- **Input is `xdotool`, logged**: `tools/demo/lib.sh` gives `ptr_to` (an eased pointer move), `click`,
  `wheel`, `key`, `typing`, `pause`, `step` and `shot`, and writes each as a line of `input.jsonl` with
  its second of the recording. Those times are what the edit is written against. Keys are X keysyms:
  `Control_L+Return`, not `Control_Return`.
- **The pointer is recorded as data, not as pixels** (`--cursor editable-overlay`, the default).
  OpenScreen draws a clean pointer at export, at a size the project sets, and can hide it. A pointer
  baked into the pixels can be neither resized nor hidden.
- **Clean up by the take's folder, never by name**: the application may start a session of its own and
  ignore SIGTERM; `pkill -TERM -f "$TAKE_DIR/docs/"`, then `-KILL`. Killing by name takes the
  developer's own copy with it.
- **`openscreen --version` opens the editor when a display exists** and never returns. Ask the package
  manager for the version instead.

Writing the take script:

- Work out click positions once with `--shot-only` runs and screenshots, then keep them as numbers with
  a comment saying what is there. They hold as long as the window size and the text size do.
- Leave a second of stillness before the first action and after the last, and two or three seconds
  after anything the viewer must read. Stillness is cheap to cut and impossible to add.
- Do one thing per take. Navigation that is needed but dull is fine: the edit cuts it.
- Anything slow or paid (a model's answers) is warmed into the cache by a run before the take, so the
  take itself never waits.
- Use a document the audience will recognise and may be shown. A real, freely available paper was more
  convincing than one written for the demo; it is fetched by a script, never committed, and credited
  on the frame for the whole time it is visible.

Look at the take before editing: a contact sheet of frames (`ffmpeg -ss T -frames:v 1` at a dozen
moments) and the peak level of its sound are enough to catch a wrong page, a dialogue left open or a
silent take.

## 2. Planning the film

Thirty to thirty-five seconds each, in this order:

1. **Title card**, three to five seconds: the claim, with the first voice-over line.
2. **Cuts of the take**, with a caption for each thing shown.
3. **End card**: the tagline, what it costs and runs on, the address, with the last voice-over line.

Rules that held up:

- **Two voices, never at once.** The application's own voice is the product, so the voice-over speaks
  only where the application is silent: on the cards, over navigation, while something is typed. A
  line may start on the title card and run on over silent footage, which keeps the card short.
- **Do not cut inside a passage the viewer is following.** A cut that falls in a pause between
  sentences still skips a sentence the viewer can see on the page, and it is noticed at once: the
  first reading film dropped the abstract's second sentence that way and was rebuilt as one stretch.
  Cut between things (navigation, then reading), and do not cut out part of what a visible action
  starts. An early version cut from a click on a sentence to a later sentence; it read
  as the application starting somewhere other than where it was clicked, and was put back whole.
- **Captions are the film with the sound off.** Each says what is on screen in a handful of words; a
  viewer who never unmutes should still get the point. They are not a transcript of either voice.
- **Get the words' times from a transcript, not by ear.** OpenScreen's `transcribe` gives each spoken
  word its second of the take; cuts and captions are then placed on sentence boundaries to a tenth of
  a second.
- **Hide flaws by framing, and say so.** A note card clipped by the window's edge is kept out of frame
  by where the zoom looks; the defect is still written down to be fixed.

## 3. The voice-over

`tools/demo/edit/make-vo.py` reads `vo.tsv` (a name and a sentence per line).

- A voice clearly unlike the application's: here a British male from ZONOS3-Mini against the reader's
  British female.
- **Nobody listens during the build, so Whisper does.** Each line is synthesised, transcribed, and kept
  only if the words heard are the words written; otherwise the next seed is tried, and the build stops
  if none passes. Do not prime Whisper with a phrase that ends like a line's opening: it then drops
  those words from what it reports.
- Each kept line is trimmed of silence and brought to −16 LUFS, the level the application's voice was
  measured at in the takes, so the two voices match without mixing by ear.
- The line's length is written to `vo.json`; cards are made as long as the line spoken on them, and
  the build refuses a line that runs past the end.

## 4. The cards

`tools/demo/edit/make-cards.py` reads `cards.json`. The cards are the website's look and nothing else:
its colours, its fonts from its own font files, its logo, its headline. A page is laid out in HTML and
drawn by headless Chrome one layer at a time on a transparent background
(`--default-background-color=00000000 --screenshot`), and `ffmpeg` raises the layers in one after
another over the paper colour. The result is a short video with a silent sound track, imported into
the film like any footage.

A card as a still image would also work (`importMedia` makes a silent clip of one); the layers rising
in are what keep three seconds of text from looking frozen.

## 5. Editing in OpenScreen, by script

`openscreen mcp` serves OpenScreen's editing tools over MCP on standard input and output.
`tools/demo/osmcp.py` is a small client for it: it starts the server in a private session
(`dbus-run-session -- xvfb-run … openscreen mcp`; it needs a display even to answer) with a profile of
its own, and returns each tool's result as parsed JSON, saving any images a tool returns. Ask it for
`tools/list` to read every tool's description; they are thorough, and they are the documentation.

`tools/demo/edit/build-films.py` then makes a film with these calls, in this order:

| Step | Tool | Note |
|---|---|---|
| A project from the take | `createProject` (`videoPath`) | finds the pointer track beside the video |
| Remove the planned zooms | `removeModifier` | the automatic ones follow clicks, which is wrong for a page of text |
| The look | `setEditorSettings` | background colour, 16:9, padding, corners, shadow, pointer size (1.5 is the least it takes) |
| Cards into the project | `importMedia` (`kind: video`) | |
| First cut | `setClipRange` on the take's clip | |
| Title card, more cuts, end card | `insertClip` | another range of the same take is simply another clip |
| Zooms | `addZoom` (`customScale`, `focus`, `hideCursor`) | |
| Captions and the credit | `addAnnotation` | text on the frame; zooms do not move it |
| Voice-over | `importMedia` (`kind: audio`), `addAudio` (`kind: voiceover`) | |
| Render | `exportVideo` | 1080p, 60 frames a second |
| Check | `getAudioReport`, `getContactSheet`, `getFrames` | |

What is not obvious:

- **Cut with clips, not trims.** A trim leaves a hole in the editor's ruler, so every later time has to
  be worked out around it. With each kept stretch as a clip of its own, the clips sit end to end and a
  second on the ruler is a second of the film. The script keeps every time as a second of the take and
  converts (`at()`), so the film's plan reads against the take's log and transcript.
- **A zoom is measured from the padded picture**, which is smaller than the frame. With the padding
  used here the picture fills 85% of the frame, so a zoom of 1.25 barely reaches the frame's edges and
  1.5 shows 78% of the window. Measure where the text's edges are as fractions of the window and choose
  the scale and centre so they stay inside.
- **Zooms animate in before their span and out after it**, and a clip's edge cuts that move. That is
  useful at a cut between two zoomed stretches (the film stays zoomed), and wrong at the start of a
  zoom the viewer should see arrive: begin such a zoom about a second into its clip. Two zooms close
  together on one clip pan from one to the next.
- **Hide the pointer while the application reads** (`hideCursor` on the zoom). It sits where the last
  click left it, on top of the text.
- **A caption carried across a cut is two annotations**; give the second no animation or it enters
  again.
- **Avoid speed changes under speech.** Dull stretches were cut, not sped up, so no voice is ever
  altered and voice-over times stay simple.
- **Start from an empty profile when rebuilding everything** (`rm -rf tools/demo/out/edit/os`), or the
  project list fills with earlier builds. Checkpoints do not outlive the server, so the script is the
  undo.

## 6. Checking a film nobody has watched

The build cannot see or hear, so each film is checked three ways before anyone is sent it:

- **Frames**: a contact sheet for the rhythm, and full frames at each caption, zoom and card. This
  caught a pointer four times too large, zooms that did not zoom, a strip of background beside a zoomed
  picture, and the clipped note card.
- **Words**: the exported film's sound through Whisper. Every line of both voices must be there, in
  order, with none lost under another.
- **Levels**: `getAudioReport` for the whole film, and `ffmpeg`'s `ebur128` over a stretch of each
  voice. Both sat at about −16 LUFS, peaks at −2 dB.

A person still has to listen once: whether the voice-over sounds right is not something these checks
measure.

Send previews, not masters: `ffmpeg -vf scale=1280:-2 -r 30 -crf 24` turns a 40 MB master into 2 MB.

## Doing it for another application

What carries over unchanged: `run-take.sh` (apart from how the application is launched and which
settings file it is given), `lib.sh`, `openbox-rc.xml`, `export-take.sh`, `osmcp.py`, `make-vo.py`, and
the structure of `make-cards.py` and `build-films.py`.

What is the application's own:

1. **The launch and the profile** in `run-take.sh`: the binary, its XDG directories, the settings that
   make it presentable (text size, models, no first-run dialogue).
2. **The take scripts**: one per thing to show, with that application's click positions and keys.
3. **Sound.** RailReader2 does not speak, so its takes are silent and the rule about two voices goes:
   the voice-over can run throughout, and the cuts fall where the picture allows.
4. **The brand** in `make-cards.py` and in `build-films.py`'s `LOOK`, `CAPTION` and `CREDIT`: colours,
   fonts, logo and headline from that project's website.
5. **The words**: `vo.tsv`, `cards.json`, and each film's captions.
6. **The times** in `build-films.py`: cuts, captions and zooms for each take, from its `input.jsonl`.

A sensible order: one take and its raw preview first, to settle the text size and the document; then
the remaining takes; then the voice-over and cards; then one film end to end, checked and shown, before
the others are built to the same pattern.
