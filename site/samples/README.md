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
| `eq1-*.mp3` | Passage 12 of the Maeve recordings (the lead-in and equation (1)); for `nothing`, passages 12 and 13, the lead-in and the announcement. |

Recordings (Rail Narrator from `main` after 0.1.9, with `fix/inline-maths-scripts` (scripts found on the page mark a sentence as maths, and are read "sub" and as powers when it is read as printed); Docling Heron INT8 layout on the CPU, no forced aligner):

| Recording | Voice | Maths |
|---|---|---|
| `maeve-claude` | Phonon, Maeve | Claude (`claude-opus-5-5`), with the formula model's LaTeX |
| `maeve-formula` | Phonon, Maeve | formula model (PP-FormulaNet_plus-M), read by rule |
| `maeve-nothing` | Phonon, Maeve | none (`UseFormulaModel` off, no language model) |
| `phonon-hugh`, `phonon-harper`, `phonon-easton` | Phonon | formula model |
| `kokoro-bf-isabella`, `kokoro-am-michael` | Kokoro, timestamped export (`kokoro-timed-fp16.onnx`), `WordTiming: Engine` | formula model |

## Making them again

1. `pdflatex smoothing-note.tex` (twice) and copy the PDF here.
2. For each recording, `rail-narrator narrate smoothing-note.pdf` in a profile of its own
   (`XDG_CONFIG_HOME` and the other `XDG_*` pointed at a scratch directory, with a
   `settings.json` naming the voice, `UseFormulaModel`, and for Claude
   `"MathLlmProvider": "Anthropic", "VlmProvider": "Anthropic"` with `ANTHROPIC_API_KEY` in the
   environment). Each writes `smoothing-note.narration` beside its copy of the PDF.
3. Export each `.narration` with a small console program over `RailNarrator.Infrastructure`:
   `SavedNarration.TryOpen` for the plan and clips, `TimedCueValidator.Validate` on each clip's
   timings (as `CueScheduler.AttachClip` does), and `SourceMap.HighlightRectsByPage` for the
   rectangles of each passage (`AnchorsForSegment`) and of each word cue (its `AnchorIds`).
   Write the passages' PCM end to end as one WAV and the JSON described above.
4. `ffmpeg -i <recording>.wav -c:a libmp3lame -b:a 56k -ac 1 <recording>.mp3`; join WAVs for
   `eq1-nothing.mp3` with the `concat` filter, not the `concat:` protocol (which keeps the first
   file's length).

If the narration's look changes in the app (`NarrationHighlightStyle`, `CueScheduler.Resolve`),
change `player.js` to match: the player draws the highlight by the app's rules.
