# The website's samples

Everything the player on the website plays and draws, and how it was made. Nothing here is edited
by hand except `source/smoothing-note.tex`.

| File | What it is |
|---|---|
| `source/smoothing-note.tex` | The sample note, written for the site (MIT, as the repository). Not published. |
| `smoothing-note.pdf` | It, typeset with `pdflatex` (TinyTeX, Latin Modern). |
| `page-1.webp` | The page at 144 dpi (`pdftoppm -r 144`): exactly 2 px per PDF point, so the player's overlay uses the PDF's points as its `viewBox`. |
| `eq1.webp` | A crop of that image around equation (1), for the maths comparison. |
| `<recording>.mp3`, `<recording>.json` | One saved narration each: the audio of every passage end to end (as the app plays them, gaplessly), and per passage its script, provenance, start, highlight rectangles and validated word cues with their rectangles (PDF points, top-left origin). |
| `eq1-*.mp3` | The lead-in and equation (1) from the Maeve recordings (passage 12, counted from zero, of `maeve-claude` and `maeve-formula`, where the lead-in and the equation are one passage); for `nothing`, passages 12 and 13, the lead-in and the announcement. |

Recordings (made with a published Rail Narrator Linux archive, checked against the release's
`SHA256SUMS.txt`, as installed: Phonon, the layout model (PP-DocLayoutV4 INT8, on the CPU) and the
word aligner from the folders it carries; each recording in a fresh profile with `SkipSetup`). The
Claude recordings and `eq1-claude.mp3` were made on 2026-12-09 with 0.1.18, whose maths prompt
(`math-interpret/8`) is the one change to what they say. The others were made on 2026-12-08 with
0.1.17; 0.1.18 reads them the same. All of them speak with `phonon-31m-en`, the model carried up to
0.1.23; since 0.1.24 a release carries `phonon-6.8m-en` (ADR-0023), with the same voices:

| Recording | Voice | Maths |
|---|---|---|
| `maeve-claude`, `phonon-hugh-claude`, `phonon-harper-claude`, `phonon-easton-claude` | Phonon: Maeve, Hugh, Harper, Easton | Claude (`claude-opus-5-5`, the default, prompt `math-interpret/8`, 0.1.18), with the formula model's LaTeX; asked afresh for each voice (7 passages each, none refused), so their wording differs |
| `maeve-formula`, `phonon-hugh`, `phonon-harper`, `phonon-easton` | the same four | formula model (PP-FormulaNet_plus-M), read by rule; `MathLlmProvider` `None` |
| `maeve-nothing` | Phonon, Maeve | none (`UseFormulaModel` off, `MathLlmProvider` `None`) |

Every passage of the formula and Claude recordings is word-timed (22 of 22), and 22 of 25 in
`maeve-nothing`, whose three announced equations are lit whole. An interpreted passage is followed
on the page (ADR-0021): the exporter writes its kept words as word cues and what it says between
them as phrase cues (`"g": "p"`), joined as `NarrationCoordinator.ShownTimings` joins them; each
interpreted passage keeps 7 to 22 words of the page and lights 0 to 2 regions. Levelled as below
with `TP=-1.5`: −16.4 to −16.9 LUFS, peaks −1.2 to −1.8 dBTP as measured from the MP3, except
`maeve-claude` at −0.2 dBTP (`loudnorm` leaves it at −1.5 dBTP; the overshoot is the MP3 encoder's). Kokoro's recordings were removed:
since 0.1.17 Kokoro is a speech server, not part of the application.

## Making them again

1. `pdflatex smoothing-note.tex` (twice) and copy the PDF here.
2. For each recording, `rail-narrator narrate smoothing-note.pdf` in a profile of its own
   (`XDG_CONFIG_HOME` and the other `XDG_*` pointed at a scratch directory, with a
   `settings.json` naming the voice (`PhononVoiceId`), `UseFormulaModel`, `"SkipSetup": true` and
   `MathLlmProvider` and `VlmProvider`: `"Anthropic"` for Claude, with `ANTHROPIC_API_KEY` in the
   environment, else `"None"`, with no key in the environment and `--allow-uninterpreted`; the
   formula model's two files linked into the profile's models directory where it is used). Each writes `smoothing-note.narration` beside its copy of the PDF. Start each
   from an empty cache: Claude's answers are cached in `$XDG_CACHE_HOME/rail-narrator`, and a
   copied cache would give every voice the same wording.
3. Export each `.narration` with `source/export-narration` (`dotnet run -c Release -- <recording>.narration <recording> <Voice>`), a small console program over `RailNarrator.Infrastructure`:
   `SavedNarration.TryOpen` for the plan and clips, `TimedCueValidator.Validate` on each clip's
   timings as the app shows them (its own copy of `NarrationCoordinator.ShownTimings`, checked
   against the passage as spoken, as `AttachTimings` does), and `SourceMap.HighlightRectsByPage` for the
   rectangles of each passage (`AnchorsForSegment`) and of each word cue (its `AnchorIds`).
   Write the passages' PCM end to end as one WAV and the JSON described above.
4. Cut the equation clips from the WAVs at their passages' `start` and `start + duration`
   (`ffmpeg -ss … -to … -c copy`), then level every WAV to one loudness and encode it, measuring
   first and passing the measurement back (two-pass `loudnorm`):
   `ffmpeg -i <recording>.wav -af loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=…:measured_TP=…:measured_LRA=…:measured_thresh=…:offset=…:linear=true -ar 24000 -ac 1 -c:a libmp3lame -b:a 56k <recording>.mp3`.
   The recordings' peaks are too high for a linear gain to reach −16 LUFS, so `loudnorm` falls
   back to its dynamic mode; it changes level, never timing (check that each MP3's length still
   equals the JSON's `seconds`). The page says the audio was levelled; keep it saying so.

If the narration's look changes in the app (`NarrationHighlightStyle`, `CueScheduler.Resolve`,
`ShownTimings`, the paraphrase colour in `MainWindow`), change the exporter and `player.js` to match: the player draws the highlight by the app's rules.
