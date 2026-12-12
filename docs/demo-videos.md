# Making the demo videos

How Rail Narrator's demo films are made: three films of about forty seconds and a reel of about a
minute, which the website shows. It was written so that the same could be done for another desktop
application, and it was, for RailReader2 and RailMark; what those two added came back here on
2026-12-11, when the films were recorded again on version 0.1.20 (see "What the sister projects
taught" below). Everything runs unattended on a machine with no
screen: the application is driven by a script, [OpenScreen](https://github.com/getopenscreen/openscreen)
records it, and OpenScreen's own agent tools cut the take into a film. The scripts are in `tools/demo/`;
`tools/demo/README.md` is the reference for their options.

Made with OpenScreen 2.4.0 on Fedora, in an X11 session of the take's own (started from a Wayland
desktop or from a shell with none). Nothing here was tried on another version.

## The shape of it

```
take script ──► run-take.sh ──► a take: video + sound, pointer track, input and passage logs  (tools/demo/out/<take>/)
vo.tsv      ──► make-vo.py   ──► voice-over lines, each checked by Whisper                     (out/edit/vo/)
cards.json  ──► make-cards.py──► title and end cards as short videos                           (out/edit/cards/)
both        ──► build-films.py ► an OpenScreen project per film, and its MP4, the reader's voice only
the films   ──► make-reel.py ──► the reel, cut from the three films                            (out/edit/reel.mp4)
a film + vo ──► mix-vo.py    ──► the film as shown, with the voice-over                        (out/edit/<film>-vo.mp4)
the reel    ──► make-web.py  ──► the website's copy, poster and captions                       (site/video/)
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
| Recording | OpenScreen, `labwc`, `wlr-randr` and `Xwayland` (or `Xvfb`), `openbox`, `xdotool`, `dbus-run-session`, PipeWire with `pactl` |
| Voice-over | a speech server with OpenAI's `/v1/audio/speech` (here VoxCPM2 with its voice isolator), `whisper.cpp` with a real model |
| Cards | `google-chrome` (headless), `ffmpeg`, the website's fonts as files |
| Editing | OpenScreen (its `mcp` command), `xvfb-run`, `ffmpeg`, ImageMagick, Python 3 |

## 1. Recording a take

`tools/demo/run-take.sh SCRIPT.sh DOCUMENT` does this, and each point below cost a failed run to learn.

- **A private session bus makes OpenScreen record X11 directly.** With a desktop portal answering, it
  asks the portal, which shows a dialogue nobody can click. Under `dbus-run-session` no portal answers
  and `openscreen record --duration N --system-audio --project take.openscreen --json` captures the
  X display. Wait for its "Recording started" line before driving anything, and take that moment as
  time zero for the input log. It must also take the session for X11: with `XDG_SESSION_TYPE=wayland`
  or a `WAYLAND_DISPLAY` in its environment it asks the portal anyway and the take never starts, so
  `run-take.sh` sets the one and unsets the other.
- **A display of its own, with a GPU behind it**: a rootful `Xwayland :77` inside a headless `labwc`
  (`WLR_BACKENDS=headless`, its socket in the take's folder), so the application has hardware GL and
  the page glides behind the voice as on a desktop; under `Xvfb` it draws on the CPU. Then `openbox` with a configuration that
  strips decorations and maximises every window (`tools/demo/openbox-rc.xml`), so the application fills
  the frame exactly.
- **Sound through a null sink of its own**: `pactl load-module module-null-sink sink_name=rn_demo`, and
  the application started with `PIPEWIRE_NODE=rn_demo`. OpenScreen's system-audio capture picks it up,
  nothing is heard in the room, and nothing else on the machine gets into the take.
- **An isolated profile**: the application's `XDG_CONFIG_HOME`, `XDG_DATA_HOME` and `XDG_STATE_HOME`
  point into the take's folder, with the settings the take needs written there beforehand. The
  developer's own settings, recent files and notes never appear. Caches worth keeping between takes
  (here the maths model's answers) go in one shared `XDG_CACHE_HOME`.
- **What is recorded is the installed release**, with the voice, layout model and word aligner it
  carries: an older library copied beside it once stood in for the release's own without anyone
  noticing. Only what the reader downloads for themselves (the formula model) is linked in.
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
  take itself never waits. Check that the take then spoke the cached answer: a take given other
  settings than the warm-up read the equation by rule, and only the transcript showed it.
- Time a key from the click that started the reading (`mark`, `wait_until 23.45`), not by adding up
  pauses: the reader's sentences come at fixed times after that click, and a key meant for the silence
  after a sentence has about half a second to land in.
- Park the pointer at the window's edge while the application reads. It is drawn by the editor and
  sits on top of the text wherever the last click left it.
- Use a document the audience will recognise and may be shown. A real, freely available paper was more
  convincing than one written for the demo; it is fetched by a script, never committed, and credited
  on the frame for the whole time it is visible.

Look at the take before editing: a contact sheet of frames (`ffmpeg -ss T -frames:v 1` at a dozen
moments) and the peak level of its sound are enough to catch a wrong page, a dialogue left open or a
silent take.

## 2. Planning the film

About forty seconds each (the first films aimed at thirty and felt hurried), in this order:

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
- **Get the sentences' times from the take, not by ear, and write them as anchors.** The reader logs
  when it plays each passage (`RN_PREP_LOG=1`), and the take's sound says where each stretch of speech
  starts and ends; `edit/timeline.py` turns both into names (`plays:63`, `quiet:64+0.3`, `say:3`), and
  every cut, caption, zoom and voice-over line is written against those and the input log's events
  (`play-0.6`, `key:n+0.3`). A take recorded again is then a rebuild, not a re-timing.
- **Hide flaws by framing, and say so.** A note card clipped by the window's edge is kept out of frame
  by where the zoom looks; the defect is still written down to be fixed.

## 3. The voice-over

`tools/demo/edit/make-vo.py` reads `vo.tsv` (a name and a sentence per line).

- A voice clearly unlike the application's. The application reads in its default voice, Maeve, a
  British woman, so the voice-over is a man: Rupert, from ZONOS3-Mini, as in the first films. The
  sister projects' `analyst` (VoxCPM2) is a British woman too and would be taken for Maeve. Two other
  pairings were made and set aside after a listen: `analyst` over the reader's Hugh, and a man designed
  in VoxCPM2, who sounded dull through the server's post-processing and hummed without it.
- A word the engine reads the wrong way ("read" in "Papers read aloud") is respelt for the engine in
  a third column of `vo.tsv`; Whisper spells both readings alike, so only an ear checks it.
- **Nobody listens during the build, so Whisper does.** Each line is synthesised, transcribed, and kept
  only if the words heard are the words written, twice: with Whisper told the application's name and
  without, since a viewer is told nothing. Otherwise the next seed is tried, and the build stops if
  none passes. Do not prime Whisper with a phrase that ends like a line's opening: it then drops
  those words from what it reports.
- Each kept line is trimmed of silence and brought to −16 LUFS, the level the application's voice was
  measured at in the takes, so the two voices match without mixing by ear.
- A line already made with the same words, voice and post-processing is left alone, so a changed
  sentence is one line's work. The server must answer with its `default` post (the voice isolator,
  which removes a steady tone the model puts under the speech) or the build stops.
- **The voice is laid on afterwards, by `mix-vo.py`**, not in the editor: the film is exported with the
  reader's voice only, and each line is placed at an anchor. The mix measures the film's own sound
  under each line and stops at a line over the reader, at two lines that overlap and at a line that
  runs past the end. The rule about two voices is thereby checked, not hoped for.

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
| Captions and the credit | `addAnnotation` | text in the bands of wallpaper under and above the window |
| Render | `exportVideo` | 1080p, 60 frames a second |
| Zooms | none of OpenScreen's: `inner_zoom` in `build-films.py`, with ffmpeg | inside the window, after the export |
| Check | `getAudioReport`, `getContactSheet` | the contact sheet sometimes fails straight after an export; the film is fine |

What is not obvious:

- **Cut with clips, not trims.** A trim leaves a hole in the editor's ruler, so every later time has to
  be worked out around it. With each kept stretch as a clip of its own, the clips sit end to end and a
  second on the ruler is a second of the film. The script keeps every time as a second of the take and
  converts (`at()`), so the film's plan reads against the take's log and transcript.
- **The window keeps to itself.** Captions stand in the band of wallpaper under the window and the
  paper's credit in the band above, so nothing covers the page being read (the first films' captions
  sat on the bottom lines of text). For the same reason a zoom is not OpenScreen's `addZoom`, which
  enlarges the whole frame, wallpaper, corners and captions with it: the film is exported flat and
  ffmpeg zooms the window's own picture afterwards (`inner_zoom`), so the frame stays put. A zoom is
  given as a scale and the point of the window it centres on; two zooms that meet pan from one to the
  other without coming out between them.
- **Measure before zooming into text.** A page fitted to the window's width leaves its text about 83%
  of the window: 1.18 is all the zoom it takes before lines lose their ends.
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
  order, with none lost under another. Over a whole film Whisper sometimes leaves out a line at the
  start or the end; transcribe that stretch by itself before believing it is missing.
- **Levels**: `getAudioReport` for the whole film, and `ffmpeg`'s `ebur128` over a stretch of each
  voice. Both sat at about −16 LUFS, peaks at −2 dB.

A person still has to listen once: whether the voice-over sounds right is not something these checks
measure.

Send previews, not masters: `ffmpeg -vf scale=1280:-2 -r 30 -crf 24` turns a 40 MB master into 2 MB.

## The reel and the website

`make-reel.py` cuts the reel from the three exported films, so captions, zooms and the reader's voice
come along: a segment is two anchors of its film, both in silences of the reader's (the build stops
otherwise). Cards crossfade into footage; two pieces of footage meet in three frames, because a longer
fade lays one page of text over another. `make-web.py` makes the website's copy of the narrated reel
(`site/video/`: 1280×720, about 3 MB), its poster, and captions of everything both voices say (the
voice-over as written, the reader as Whisper hears it, corrected by a short table): read the `.vtt`
once after making it. The page says which voice is the application's; keep it saying so.

## What the sister projects taught

The pipeline went to RailReader2 and RailMark in December 2026 and came back better. Taken from them
on 2026-12-11: anchors in place of bare seconds (`timeline.py`), captions and credit outside the
window, zooms inside it, the voice laid on by `mix-vo.py` and made a line at a time, the VoxCPM2
voice with its isolator, the GPU-backed X server, and the reel. What Rail Narrator had to add, because
it speaks: anchors on the reader's own passages and sentences, and the measured rule that the
voice-over never stands over the reader.

## Doing it for another application

What carries over unchanged: `run-take.sh` (apart from how the application is launched and which
settings file it is given), `lib.sh`, `openbox-rc.xml`, `export-take.sh`, `osmcp.py`, `make-vo.py`,
`timeline.py`, `mix-vo.py`, and the structure of `make-cards.py`, `build-films.py` and `make-reel.py`.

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
