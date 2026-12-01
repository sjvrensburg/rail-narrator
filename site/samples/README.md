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
| `eq1-*.mp3` | The lead-in and equation (1) from the Maeve recordings (passage 13 of `maeve-claude`, counted from one); for `nothing`, the lead-in and the announcement. |

Recordings (made again on 2026-11-30: Rail Narrator from `main` after 0.1.10 with RailReaderCore 0.95.0, whose text extraction 0.96.0 leaves unchanged; Docling Heron INT8 layout on the CPU, no forced aligner; Phonon through the release's library, which carries the word-timing patch):

| Recording | Voice | Maths |
|---|---|---|
| `maeve-claude`, `phonon-hugh-claude`, `phonon-harper-claude`, `phonon-easton-claude`, `kokoro-bf-isabella-claude`, `kokoro-am-michael-claude` | each voice below | Claude (`claude-opus-5-5`, prompt `math-interpret/7`), with the formula model's LaTeX; asked afresh for each voice, so their wording differs |
| `maeve-formula` | Phonon, Maeve | formula model (PP-FormulaNet_plus-M), read by rule |
| `maeve-nothing` | Phonon, Maeve | none (`UseFormulaModel` off, no language model) |
| `phonon-hugh`, `phonon-harper`, `phonon-easton` | Phonon | formula model |
| `kokoro-bf-isabella`, `kokoro-am-michael` | Kokoro, timestamped export (`kokoro-timed-fp16.onnx`), `WordTiming: Engine` | formula model |

The six Claude recordings were made again on 2026-12-01 with the published Rail Narrator 0.1.13
Linux archive (prompt `math-interpret/7`; Phonon through the library it carries, Kokoro's timed
export from `docs/model-manifest.json`), the same models otherwise, each voice in a fresh profile,
so Claude was asked for each (7 passages a voice) and each recording is one run as a reader would
hear it. In Isabella's, one passage (9, "Suppose we have observations y sub one through y sub
n…") is Claude's first answer, kept because its repair was not accepted (issue #109). Levelled as
below; Kokoro's peaks went over 0 dBTP at `TP=-1.5`, so Isabella was levelled with `TP=-3` and
Michael with `TP=-2` (−16.6 and −16.9 LUFS, peaks −1.5 and −1.2 dBTP; the Phonon voices −16.5 to
−16.7 LUFS, peaks −1.3 to −1.5 dBTP).

## Making them again

1. `pdflatex smoothing-note.tex` (twice) and copy the PDF here.
2. For each recording, `rail-narrator narrate smoothing-note.pdf` in a profile of its own
   (`XDG_CONFIG_HOME` and the other `XDG_*` pointed at a scratch directory, with a
   `settings.json` naming the voice, `UseFormulaModel`, and for Claude
   `"MathLlmProvider": "Anthropic", "VlmProvider": "Anthropic"` with `ANTHROPIC_API_KEY` in the
   environment). Each writes `smoothing-note.narration` beside its copy of the PDF. Start each
   from an empty cache: Claude's answers are cached in `$XDG_CACHE_HOME/rail-narrator`, and a
   copied cache would give every voice the same wording.
3. Export each `.narration` with `source/export-narration` (`dotnet run -c Release -- <recording>.narration <recording> <Voice>`), a small console program over `RailNarrator.Infrastructure`:
   `SavedNarration.TryOpen` for the plan and clips, `TimedCueValidator.Validate` on each clip's
   timings (as `CueScheduler.AttachClip` does), and `SourceMap.HighlightRectsByPage` for the
   rectangles of each passage (`AnchorsForSegment`) and of each word cue (its `AnchorIds`).
   Write the passages' PCM end to end as one WAV and the JSON described above.
4. Cut the equation clips from the WAVs at their passages' `start` and `start + duration`
   (`ffmpeg -ss … -to … -c copy`), then level every WAV to one loudness and encode it, measuring
   first and passing the measurement back (two-pass `loudnorm`):
   `ffmpeg -i <recording>.wav -af loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=…:measured_TP=…:measured_LRA=…:measured_thresh=…:offset=…:linear=true -ar 24000 -ac 1 -c:a libmp3lame -b:a 56k <recording>.mp3`.
   The recordings' peaks are too high for a linear gain to reach −16 LUFS, so `loudnorm` falls
   back to its dynamic mode; it changes level, never timing (check that each MP3's length still
   equals the JSON's `seconds`). The page says the audio was levelled; keep it saying so.

If the narration's look changes in the app (`NarrationHighlightStyle`, `CueScheduler.Resolve`),
change `player.js` to match: the player draws the highlight by the app's rules.
