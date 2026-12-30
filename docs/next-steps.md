# Next steps and open decisions

Not released yet, 30 December 2026: a note deleted in another program no longer comes back when that is
certain, and is asked about when it is not (`feat/notes-deleted-elsewhere`, ADR-0024, `status.md` item 167).
Open: trying it with RailReader2 itself, Acrobat and Windows; and whether a page's only or newest
note, which is always asked about, should be told apart too, which would need the other program's help.

Handover note, 29 December 2026, 0.1.27 (`docs/releases/v0.1.27.md`): RailReaderCore is at 0.109.0 (PR #166, `status.md` item 166),
which reads the pictures RailReader2 puts in a PDF. They are shown, listed, moved, resized and written
here. Open: whether Rail Narrator should have a tool to place one itself.

Handover note, 28 December 2026, 0.1.26 (`docs/releases/v0.1.26.md`): RailReaderCore is at 0.108.0
(PR #165, `status.md` items 164 and 165), which keeps accents, superscripts and a low subscript's comma on their own line in tightly set
text, and reads the words beside a formula that the layout model boxed without them.

Handover note, 28 December 2026, 0.1.25 (`docs/releases/v0.1.25.md`): annotations are written into
the reader's PDF once they say so for that document (PR #158, ADR-0024, `status.md` item 161); the
lookahead no longer prepares passages already read, and Avalonia is at 12.2.2 (PR #157, item 160);
RailReaderCore is at 0.107.1 with PDFium 162 (PR #161, item 162, ADR-0001). Open: Windows, and Acrobat
with a PDF written here; most of
the window under Avalonia 12.2; two pages of the papers measured lose a clause to the layout
model's boxes (read again with Core 0.108.0); and the website's samples still speak with
phonon-31m-en.

Handover note, 16 December 2026, released as 0.1.24 (`docs/releases/v0.1.24.md`): a release
carries phonon-6.8m-en in place of phonon-31m-en (`feat/phonon-6.8m-default`, PR #155, ADR-0023,
`status.md` item 159; gated and CC BY-NC 4.0, so package builds need `HF_TOKEN` and a pull
request from a fork cannot build the packages), and the lookahead prepares the nearest passage
first (`fix/lookahead-nearest-first`, PR #154, item 158). Open: the scheduling fix was reproduced
in tests only, so `RN_PREP_LOG=1` on the next wait that seems too long would say what it was; the
model's speed has been measured only on a busy machine; and an upgrade through the Windows
installer, which now deletes `phonon-31m-en/`, has not been run.

Released as 0.1.23 on 15 December 2026 (`docs/releases/v0.1.23.md`;
`fix/year-ranges-and-paused-view`, PR #152, `status.md` item 157): a
year range broken across lines reads both years as years (`ProsePipeline` 23), and the view no
longer returns to the reading by itself while the reading is paused. Open: the second has not
been tried in the window, and whether 6 s is too short a wait while audio plays is the
maintainer's to say (Settings ▸ Reading ▸ Resume following after).

Released as 0.1.22 on 14 December 2026 (`docs/releases/v0.1.22.md`): annotation
tools as RailReader2 has them (`feat/annotation-parity`, PR #149, and `feat/annotation-tools-rr2`,
PR #150; ADR-0014, *Closer to RailReader2's tools* and *The rest of RailReader2's tools*;
`status.md` items 155 and 156), spelling in notes, a dictation tool's paste taken as a paste, and
years in pairs read as years (`ProsePipeline` 22). Open: Handy itself and a reply to a real
co-reviewer's PDF have not been tried in the window; pasting an annotation at the pointer and
remembering the list's filters are not done.

Released as 0.1.21 on 12 December 2026 (`docs/releases/v0.1.21.md`): Phonon's runtime
built from xn-ptts v0.8.5 and the reader's added voices given to it by file with `ptts_add_voice`
(`feat/phonon-0.8.5-add-voice`, PR #146; ADR-0022, *Since xn-ptts v0.8.5*; `status.md` item 154);
and the demo films remade on 0.1.20, with a reel on the website (PR #147, `docs/demo-videos.md`).

Released as 0.1.20 on 11 December 2026 (`docs/releases/v0.1.20.md`): Phonon's runtime
built from xn-ptts v0.8.4 (`chore/phonon-0.8.4`, PR #144; ADR-0009, *Runtime upgrades*; `status.md`
item 153), which removes the click at the start of each passage.

Released as 0.1.19 earlier the same day (`docs/releases/v0.1.19.md`): where the line being
read sits is the reader's setting (Settings ▸ Reading, `feat/reading-line`, PR #139; `status.md`,
"Where the line being read sits"), and the three demo films and the tools that record them
(`chore/demo-recording`, PRs #139 and #140); and voices the reader adds to Phonon from Gradium
Studio (ADR-0022, `feat/added-voices`, `status.md` item 152). The way maths is read now (prompt v8)
is settled: see Decided.

Released as 0.1.18 on 9 December 2026 (`docs/releases/v0.1.18.md`): spoken maths written for a
casual listener with the page at hand (prompt `math-interpret/8`, PR #135, `status.md` item 151).
Before it, released as 0.1.17 (`docs/releases/v0.1.17.md`): one word aligner for every
voice, carried by a release (PRs #126, #127; `status.md` items 143 to 145), then in-process Kokoro
removed and a release that reads aloud as installed (ADR-0019, `status.md` item 146,
`chore/remove-in-process-kokoro`), then PP-DocLayoutV4 as the layout model (ADR-0020, `status.md`
item 148, `feat/pp-doclayout-v4`), then a passage of maths said in other words followed on the
page (ADR-0021, `status.md` item 149, `feat/follow-paraphrase`), and words split at a line end no
longer read with a dash in them (`status.md` item 150, `fix/line-end-hyphens`). It builds with 0
warnings; on 11 December 2026, with added voices (`feat/added-voices`), the test runner reported
1306 passed and 21 skipped. `status.md` gives 1302 passing and 25 opt-in, because it
counts as opt-in the four tests of Phonon that return early
without an install and so report as passed. What is verified, and how it was measured, is in `status.md`. How to run the real models,
the GUI and the audio path on a new machine is in `testing-real-world.md`.

## Where things stand

The pipeline works end to end on a real 27-page statistics paper: layout-aware skipping,
citation removal, maths interpreted during playback by a local multimodal LLM, a rule-based
mathspeak fallback, and pre-roll buffering on Play. The last full maths measurement
(`status.md` item 39): of 224 maths passages, 180 were interpreted, 43 read as notation by
rule and 1 announced. That took about 62 minutes of model time against about 85 minutes of
narration.

Since PR #10:

- **A formula model for display equations** (ADR-0011, `status.md` item 85): PP-FormulaNet_plus-M
  runs in process on the CPU and reads a display equation to LaTeX in about a second. The
  language model can be given that LaTeX with the page image, in place of it, or not at all
  (Settings ▸ Maths ▸ Formula model); a refused equation is read by rule from it; and with no
  language model, display equations are read by rule where they were announced as unreadable.
  Its LaTeX is checked against the page's text layer (Greek letters and decimal numbers). Run on
  the GARCH paper only; 15 of its 80 transcriptions were compared with the page.
- **Claude is an option for maths** (ADR-0010, `status.md` item 84): each maths endpoint in
  Settings ▸ Maths can be an OpenAI-compatible endpoint, as before, or Claude through Anthropic's
  API. Tested against a stubbed transport and, on one drawn equation, against the real API; not
  yet run on a paper.
- **Phonon** (PR #37, ADR-0009; since ADR-0019 the one engine in process, carried by a
  release) was a second speech engine and the automatic choice when
  installed: Gradium's C library in process, real-time factor 0.061 on the laptop's CPU against
  Kokoro's 0.224. A GPU build was measured and set aside (CUDA 0.017 but vendor-specific; Vulkan
  no faster than the CPU, though it frees the CPU).
- **Core 0.90.0** (PR #12), since moved to **0.91.0** (ONNX Runtime 1.32, WebGPU plugin 0.6) and
  then to **0.93.0** (PR #36: maths crops rendered as a region, XY-cut++ ordering fixes;
  `status.md` item 80) and **0.94.0** (item 83; nothing this application used changed). The
  layout model runs on the GPU when one is usable, falling back to the
  CPU (PR #14, ADR-0006).
- **Word highlighting for words the dictionary lacks** (PR #15; superseded by the word aligner
  of ADR-0018, which needs no dictionary): acronyms are spelled from the
  dictionary's letter names, other words get a G2P pronunciation, and both are still
  forced-aligned. 38 of 40 sampled sentences now align (`status.md` item 42). This settles the
  old open decision about missing words.
- **Following** (PR #16): one gliding mode modelled on RailReader's auto-scroll replaces the two
  safe-zone modes. The camera pans between aligned words at their measured pace (camera only),
  uses a quick carriage return, and may go past a wide page's margins. Highlight boxes have one
  height per line. Tried in the running app by the maintainer.
- **Feedback while waiting** (PR #16): a wait names its stage and elapsed time, a card over the
  page says which passage is being prepared, and the passage pulses.
- **Simpler window** (PR #16): one Play/Pause button (Cancel while preparing), the script panel
  hidden by default, and RailReader's colour filters on the toolbar, in View and on the C key.

- **Review annotations landed, all seven phases** (ADR-0014, `status.md` items 100–106):
  annotations are kept by content hash in the data directory in Core's format and drawn on the
  page; N pauses and notes the sentence just read, H highlights it, the sidebar's Review notes
  lists them, annotate mode (Ctrl+E) marks text by hand in five named colours, and sticky notes
  and text boxes go anywhere on the page and move; pen, box and eraser draw and remove; the notes
  leave as Markdown, an annotated copy of the PDF and RailReader2 JSON, and a PDF's own
  annotations are shown read-only; notes on an earlier version of the file are brought to a
  revised one by the words they are on, and the rest wait to be placed as before or discarded.
  The PDF itself is written only since ADR-0024. Open question: a note in the right margin shows its text cut off
  at fit-width (Core draws it to the icon's right); a Core option to draw it leftwards would
  settle it.

## Recently landed

- **Phonon's runtime at v0.8.4** (`chore/phonon-0.8.4`, `status.md` item 153, ADR-0009): no click
  at the start of each passage, and Gradium's fix for a text ending in `)`, `;` or `:`; the model,
  voices and calls are unchanged, and cached audio is made again once. Still to do: listen over
  a whole paper.

- **Voices the reader adds to Phonon** (ADR-0022, `feat/added-voices`, `status.md` item 152): a
  voice made in Gradium Studio added from Settings ▸ Speech, a drop on the window or
  `rail-narrator voice add`, checked, tried in the library, kept in the reader's data and listed
  after a restart. Since xn-ptts v0.8.5 the library is given each voice by file
  (`ptts_add_voice`, Gradium's answer to xn-ptts#441; `status.md` item 154), and the folder of
  links that stood in is gone. Still to do: drive the window again after that change, add one on Windows, drop one
  on the window, and listen to a Studio voice over a paper.

- **Stop and Play keep the synthesis ahead; model digests and the speech cache** (`status.md`
  item 141): no passage begun again after Stop and Play, model files not hashed at every launch,
  the inert `MaxConcurrentSynthesis` removed, and the speech cache spread over 256 folders (a
  passage cached earlier moves when first read).

- **Maths no longer holds back the reading** (`status.md` item 140): the lookahead synthesises
  past a passage awaiting its interpretation, a hosted OpenAI-compatible endpoint is asked three
  passages at once, and `RN_PREP_LOG=1` records each passage's preparation. To check in use: read a
  maths paper with the log on and look for "playback waited".

- **Performance and responsiveness** (PR #114, `status.md` item 137): synthesis in flight kept
  and joined rather than begun again, maths interpreted three passages at once on hosted
  endpoints and cached answers spoken offline, the page repainted only when it changes, the audio
  stream kept open, a reopen that uses the cached plan, cache files half the size.

- **A GPU that finds no layout** (PR #113, item 138) hands over to the CPU and is not cached.

- **Small fixes a reader meets** (item 139): set-up offered when no voice is installed, the
  filters applied on reload, the window's size kept, [ and ] for speed, the splash in dark mode.

- **A set-up window at the first start** (`feat/setup-window`, `status.md` item 124): shown while nothing can speak, it takes the reader through a voice, the layout model and maths, lists the downloads with size, licence and source, and fetches them before the engines are built, so no restart follows. Help ▸ Set up Rail Narrator… opens it later. `docs/maths.md` is the page it links to. The six messages that sent a release's reader to scripts and documents it does not carry now name the route in the application (`fix/setup-pointers`). Seen in the headless GUI with real downloads; Run from the 0.1.9 AppImage as well. Still to do: run it on Windows, and have the maintainer read the words.

- **Back to the pages from a saved narration** (`fix/renarrate-saved-narration`, `status.md` item 123): File ▸ Reload without the saved narration reads the pages afresh (and back again), Save narration with document… then replaces the file, and File ▸ Delete the saved narration… removes it. Before, a document with a narration beside it could never be reloaded from its pages. Seen in the headless GUI on a one-passage fixture; not yet tried by the maintainer.

- **Second review's fixes** (`fix/review-findings-carry-over-ux`): carry-over no longer places a short quote found more than once, marks a caption inside a quoted sentence, leaves replies unlisted, or lets a chosen PDF close the earlier version's offer; the Bring notes menu items are refreshed after a load. In the coordinator, a regeneration no longer overwrites an edit made while the model was asked (a test holds it), and a script edit overtaken by another document no longer clears that document's cached audio. A settings file read once in error no longer blocks saving for the rest of the session.

- **Fixes from a review of the whole code base** (`fix/review-findings-narration-settings-script-edit`): the save-narration notice now narrates the document it was shown for, even after another is opened (it took the open one's path, writing one document's narration over another's), and a failure before the job started no longer leaves Stop narration on a disposed token; a settings file that cannot be parsed is set aside, and one that cannot be read is not saved over, instead of the defaults replacing endpoints and keys at the first zoom; a script correction is applied to the plan under the coordinator's lock, so an interpretation resolved meanwhile is not dropped. The first is checked by reading the code (the App has no tests), the third by the existing coordinator suite only.

- **Four reports narrated to audiobooks** (`fix/gui-test-findings`, `status.md` item 99): 248
  pages, seven hours of audio at about ten times real time, every maths passage interpreted, the
  audio sampled against the script by speech recognition. Fixed on the way: a stray half
  character that stopped planning, contents pages and lists of figures read aloud, section numbers.
- **The window driven with the reader's key** (`fix/gui-test-findings`, `status.md` item 97):
  saving and playing a narration, the audiobook, both engines' own word timing, the endpoint
  notice and the Kokoro download all seen working on a virtual display with Claude interpreting
  the maths; the interpret-ahead change measured (180 s for speaking and model together, the
  model's 70 s beside it). Two defects fixed: the description under a Settings list, and the
  count of uninterpreted maths in a saved narration.
- **One word aligner for every voice** (ADR-0018; `feat/cohere-aligner`, then
  `chore/one-word-timing-source`, `status.md` item 144): the alignment heads of Cohere Transcribe
  2 Nano, encoder only, in process (`CohereForcedAligner`), reading its files from
  `<models>/cohere-aligner` (made by `tools/cohere-aligner-model.py`, 231 MB). On 495 cached
  passages every one aligned (MFA, run again on 195 of them, aligned 138), word starts a median
  10 ms from MFA's. MFA, the engines' own word timing, the patch to Gradium's library and the
  setting that chose between them are removed. A release now carries the aligner's files
  (`status.md` item 145): hosted at `stefanj0/rail-narrator-word-aligner` on Hugging Face,
  fetched by the package builds with `tools/fetch-word-aligner.sh` (one commit, a SHA-256 per
  file) into `cohere-aligner/` beside the application. The pull request's workflow passed with it on
  both runners, the real-model tests on the packaged copies included.
- **A release that reads aloud as installed, and one engine in process** (ADR-0019,
  `chore/remove-in-process-kokoro`, `status.md` item 146). In-process Kokoro is removed (a reader
  who wants it serves it through the speech route), and a release carries Phonon's model and 25
  voices, the INT8 layout model and the word aligner in folders beside the application, each
  looked for after the reader's own. The packaged application narrated a PDF in an empty
  profile with nothing downloaded: Phonon, the layout model, 6 of 6 passages word-timed. Kokoro's
  removal took 104.6 MB out of the package, so the archive grew by 24 MB, not by the models'
  139 MB. The pull request's workflow narrated a real page from the packaged copy on both runners:
  Phonon spoke on Windows for the first time. It also found that **the carried INT8 layout
  model reads differently on a processor without VNNI**: on the Linux runner it missed all three
  display equations of the sample note, which it finds here, as the FP32 export does
  (`status.md` item 146), which the next item settles. Not yet seen: most of the window.
  Released in 0.1.17, whose notes and metainfo entry say so. The website was changed with it,
  and its samples were made again with the published 0.1.17 (Phonon voices only, every word
  timed by the aligner, paraphrases followed; `site/samples/README.md`).
- **PP-DocLayoutV4 is the layout model** (ADR-0020, `feat/pp-doclayout-v4`, `status.md` item
  148). A release carries its INT8 file (63 MB) in place of Heron's; the automatic setting takes
  it first, wherever it is, then Heron, then PP-DocLayoutV3. On 44 papers it reads as Heron does
  (no heading out of order in either, scripts within one per cent in length) and finds titles,
  references, footnotes and equation numbers itself. Its INT8 file reads the same on a processor
  without VNNI, where Heron's finds no equation or caption; the Linux package check now asserts
  that. It calls arXiv's stamp an aside, so an aside turned on its side is no longer read
  (`MarginStamps`). Not done: nobody has listened to a paper under it, and Heron's INT8 file,
  Core's default, is still what a reader with only RailReader2's files gets (reported as
  RailReaderCore issue #243).
- **What Claude is given for an equation** (`status.md` item 147): the page image, the formula
  model's LaTeX, or both, on 47 equation passages of two papers. All were interpreted under each;
  with the LaTeX none needed a repair (6 from the image alone); LaTeX alone lost a symbol where
  the transcription had. The default (both) stands, and the formula model stays optional: it
  saves repairs, not interpretations. Found, not fixed: the formula model's crop cutting into an
  equation at its sides.
- **Words split at a line end read without a dash** (`status.md` item 150): "im- prove" reached the
  engine with its line break, which it read as a dash, for any word split after one of 33
  listed prefixes (399 words in the first 20 pages of 44 papers). A split word is now joined, a hyphen
  that belongs to the word kept without the break, a suspended hyphen left as printed.
- **A paraphrase followed on the page** (ADR-0021, `status.md` item 149): an interpreted passage's
  words that are the page's, in order, linked to those words and timed by the aligner; what it
  says between them shown as the region between (the symbols or the equation it explains); an
  equation alone still highlighted whole. On the sample note all 7 interpreted passages were
  linked so, and 22 of 22 passages were word-timed (15 of 22 before). To check in use: listen to
  a lead-in and its equation with the page in front of you; nobody has yet.
- **Word timing from the speech engine itself** (removed by ADR-0018, which supersedes ADR-0013:
  the word aligner times every voice; kept here for the measurement) (ADR-0013, `feat/engine-word-timing`, `status.md`
  item 95): Phonon from the attention head that follows its text (a patch to Gradium's library),
  Kokoro from the durations of its timestamped export, each as an alternative to the aligner
  (Settings ▸ Reading ▸ Word timing from). Against MFA: 30 ms and 16 ms mean. A two-page narration
  with Phonon took 4 min instead of 9 min 35 s. Not yet watched in the window.
- **A narration saved with the document** (ADR-0012, `feat/saved-narration`, `status.md` item 94):
  the whole document narrated once to `paper.narration` beside the PDF, from the File menu or
  with `rail-narrator narrate`, then played with no language model and no speech engine; and an
  M4B audiobook with chapters from it. Run on two pages; not yet on a whole paper, and not
  listened to.
- **Brackets and signs from older maths fonts** (`fix/legacy-font-encoding`, `status.md` item 93):
  "ð", "Þ", "¼" and "þ" are read as "(", ")", "=" and "+" in documents that use that encoding.
  The reader heard the letter names ("a lot better") and the Claude Test button passes.
- **A notice when the maths endpoint cannot be asked** (`feat/maths-endpoint-notice`, `status.md`
  item 91): a refused key or an exhausted quota is said once in the status bar, with a button to
  Settings ▸ Maths, where before equations were quietly read by rule. The mark's track is unbroken.
  A Claude address pasted as "…/v1/messages" now works (item 92).
- **The formula model under Heron, and how letters are spoken** (`feat/formula-model-heron`,
  `status.md` items 89 and 90). An equation's number is no longer part of the equation (Heron
  left it in the block, and the formula model read it out); the formula model was run on six
  papers and 25 transcriptions compared with the page; image, LaTeX and both were compared on 47
  passages with a remote model, and `Both` stays the default. The speech engine is given letter
  names for lone symbols, and "Yt+h" in prose is treated as maths and spelled out when read as
  printed. Sideways pages were decided: left as they are.
- **Settings page, Ctrl+Q and Pause** (`fix/settings-page-pause-quit`, `status.md` item 88).
  Endpoints and API keys… opens Settings on Maths; Ctrl+Q quits; and Pause works while a report
  about a later passage (its speech failed) stands as the state. The last is a cause found by
  reading and shown by a test, not confirmed as what the reader met: if Pause is ignored again,
  note what the status line says at that moment.

- **A nearly empty page is not OCR'd** (`fix/sparse-page-ocr-ink-outside-text`, `status.md` item
  87; was open decision 0). A page with little text is recognised only when it has ink outside
  that text, so a scan with a stray text layer still is and a page holding one line no longer
  costs about 20 s. Tested with a stand-in for recognition; not run with the real OCR engine or
  on a real scan, and a figure page with a short caption is still recognised.

- **Recent documents and model downloads** (`fix/ux-recent-and-downloads`, `status.md` item 86).
  Recent documents can be removed (one at a time, the missing ones, or all), the Models menu
  says which models are installed and asks before a download, File ▸ Reload applies maths
  region corrections, and Escape and the page keys work wherever focus is. Seen in the headless
  GUI; not yet tried by the maintainer.

- **Page turns, page following and the loading card** (`fix/paging-stalls-follow-loading`,
  `status.md` items 63-65). Pages are rendered on a worker and the paint only draws what has
  arrived, so turning pages no longer stalls the window. A passage with no word timing that
  crosses a page break is shown on the page holding most of it, and asking to read from
  somewhere ends a pause in following. Opening a document shows a card over the reading area
  and no longer freezes the window as it finishes. Measured in the headless GUI on the reference
  machine; not yet tried by the maintainer, on a HiDPI display or on the laptop.

- **Fit-width, a race in the coordinator and the "References" heading**
  (`fix/fit-width-and-followups`, `status.md` items 66-69). Fit-width follows the page shown and
  the reading area's width, and a zoom the reader chose survives page turns, resizes and a
  relaunch. A voice change overtaken by a load or a seek no longer cancels its preparation or
  lets the old voice play. The heading of a reference list that is not read is not read either.
  The status line keeps saying that following is paused. The fit-width behaviour was seen in the
  headless GUI on the reference machine; the race only in tests.

- **Reading order on pages with a duplicate block** (`fix/heading-order`, `status.md` item 70).
  With PP-DocLayoutV3, a page on which Core removed a duplicate block was read in order of
  detection confidence: 11 of 455 pages over 18 papers, among them the page of the GARCH article
  whose headings came after their paragraphs. The adapter now sorts a model's blocks into its
  reading order before Core's post-processing. Measured on extractions; not listened to.

- **Gapless playback** (was open decision 4, PR #17). The next passage is queued in the audio
  engine and written straight after the current one, so the ~0.4 s of output latency between
  passages is gone; smoke-tested by ear in the running app. Not yet measured with a loopback
  recording. The engine's own silence at a join is now the clip shape's (ADR-0017: joins smoothed
  and a pause of the reader's choosing), and in-process Kokoro is gone (ADR-0019).

## Work that needs no decision

In rough priority order:

- **What the performance review left** (item 137; item 141 did the rest): Avalonia's GPU
  texture budget at a high zoom is unmeasured. Larger UX items from the same review: a progress area for long jobs in place of a
  notice that hides the status line, Cancel on opening and Stop on a model download, open and
  download failures as notices with an action.
- **Listen** (`status.md` items 97, 98, 144). What has been built since has been seen in the
  window and measured at a silent audio sink; little of it has been heard. The one question that
  needs ears: is the highlighted word the one sounding, now that the aligner times every voice?
- **Measure on a machine that is not power-limited** (`status.md` item 96). The laptop was
  capped at about a third of its clock when narration was profiled, so the day's absolute times
  are suspect and one question could not be asked at all: whether speaking several passages at
  once (several model instances) shortens a whole-document narration. With the Phonon patch gone
  (ADR-0018) nothing ties an instance to the process any longer, but `PhononTtsProvider` still
  speaks one passage at a time behind its gate.
- **A whole narration with a working maths model, timed** (`status.md` item 96). Maths is now
  interpreted ahead of a narration all the way through, one passage at a time. Check with
  `rail-narrator narrate` and its time report that model time and speaking time overlap; if the
  model is then what a narration waits for, several interpretations at once is the next step
  for an endpoint that allows it.
- **A whole paper narrated and listened to** (`status.md` item 94). Narrate `nbag025.pdf` with the
  maths model working, play it from the file, and listen to the M4B on another device. Things
  to watch: the time (alignment, by MFA then, was most of it on two pages), a seek to a long passage (decoding
  takes about a sixteenth of its length), and whether Stop and a second start pick up from the
  cache as intended.
- **An equation block too tall for the formula model** (`status.md` item 89). Heron groups
  stacked equations into one block; one of 21 on `nbag025.pdf` ran past the 1,536-token limit and
  is announced when no language model is configured. Cutting such a block into its rows before
  transcribing needs a rule for where a row ends (a fraction and a summation's limits have blank
  bands too).
- **The formula model on more fields.** Six papers so far, all statistics, econometrics, machine
  learning or applied physics. Still to do: a pure-mathematics and a physics paper, a text-only
  language model with `--evidence latex`, and the false disagreement when a text layer lacks a
  capital Greek letter that is on the page (2 of 27 equations in one paper).
- **What is left of the older fonts' encoding** (`status.md` item 93). Brackets, "=" and "+" are
  restored. "6¼" for "≠", "2" for "∈", "j" for "|" and "ffiffiffi" under a root are not: they
  are ambiguous or change the text's length, so they need the mapping machinery, not a
  character swap.
- **Sentences with maths in the line** get nothing from the formula model: it reads a formula's
  crop, not a line of text. They are 135 of the GARCH paper's 224 maths passages, the cheap ones
  (about 3 s each on the local model). Reading them locally needs either the inline formulae's
  boxes (the layout models have an inline-maths class; whether its boxes are tight enough to crop was
  not looked at)
  or a line-level model.
- **Claude after its first whole paper** (`status.md` item 122). On the GARCH paper Claude Opus 5.5
  interpreted 206 of 208 maths passages (the local model 186) in 556 s, for about US$2.84. Still to
  do: listen to it; the Settings dialogue's Test button with a key; whether caching the shared
  instructions lowers the cost; and whether low effort for equations does as well as medium.
- **PP-DocLayoutV4 with maths interpretation, end to end.** The paper listened to for `status.md`
  item 151 was read under Heron. ADR-0008 and ADR-0020 compared the layout models without an
  LLM endpoint. Run a maths-heavy paper with the interpreter and compare what is sent and read.
- **Start-up on the laptop** (`status.md` item 61 gives about 14 s before the window appears
  there). Not reproducible on the reference machine: its window opens 1.0 s after the process
  starts, with the object graph built in 0.4 s and the layout model's GPU session in 0.27 s
  (Radeon 8060S, measured 2026-11-19). Measure on the laptop first, which part is the layout
  probe and which the driver's shader cache. If it is the probe: build the backend on the thread
  pool and let the first extraction and the cache lookup await it (the device is part of the
  cache key). One thing to keep: the start-up notes list is not
  thread-safe.
- **What is left of reading order after Core 0.93.0** (`status.md` item 80). Core answered both
  requests (#222 region rendering, now used for maths crops; #223 XY-cut++ ordering). Through the
  adapter, Heron INT8: 1 of 1,129 headings and 6 of 7,141 other blocks are still read after the
  block below them over 767 pages, mostly figures and empty text boxes; the one heading is a chart
  legend ("SPMLGARCH") detected as a heading. PP-DocLayoutV3 keeps its own order and still places
  "References" after its list in 2 of 18 papers (heard only with references on).

- **The rest of issue #97** (`status.md` items 128, 129). Item 3, maths set in mathabx: the
  fonts' glyphs come out under the T1 encoding's names ("“" for "=", "p…q" for brackets), and
  the letters among them cannot be told from real letters without each glyph's font.
  RailReaderCore 0.95.0 now maps the mathabx glyphs itself (RailReaderCore#230; `status.md` item
  131); the spaces lost around "=" on a line holding a fraction remain. Items 6 and 7 (formula model past its token limit, unbalanced braces) already
  fail safely with a passage warning and the image; 6 is the tall-block work above. 2104.03696
  page 5 drops letters and holds one phrase twice in its own text layer.
- **Make rule-read passages cheaper** (`status.md` item 117). Measured again with today's
  defaults: model time is about 40 % of narration time on the GARCH paper (2,069 s), so it no
  longer holds narration back; a lead-in read by rule costs about 35 s, most of it the first
  thinking attempt that every lead-in makes. A repair with thinking off saves 14 % but likely
  rescues fewer passages, and was not adopted. What is left: knowing before the first attempt
  that a passage will be refused (they are mostly long lead-ins whose answer reads notation), or
  a second server slot for the transcription.
- **Proof-read a sample of rule readings against the printed equations**, symbol by symbol. So
  far they have been checked only for leftover notation.
- **Identify the flaky Audio test.** It failed once in a full-solution run while the LLM was
  busy on the same machine, then passed four times. On 2026-11-19 the Audio suite passed 40 times
  out of 40 on the reference machine with one and a half busy loops per core, so plain CPU
  starvation does not bring it out. Next time it fails, keep the test's name and message; if it
  must be hunted, try memory pressure or the LLM server running, which is what was different.
  Settled on 2026-11-27 (`status.md` item 120): `EngineLockingTests.StateEvents_AreRaisedOutsideTheEngineLock`
  failed once on the Windows runner for 0.1.7 ("Buffering was raised while the engine lock was
  held"). That Buffering is raised outside the lock; the test's probe waited on the thread pool from
  a handler that already blocked a pool thread. The probe now has a thread of its own.
  Also on 2026-11-23, `NarrationCoordinatorTests.APassageLongerThanTheProviderAccepts_IsSpokenInPieces_AsOneClip`
  failed once in a full-solution run and passed in ten runs of its suite alone; its message was
  not kept either. A guess to check: the load and the Play each prepare the passage under their
  own generation, so the fake engine may record the pieces twice.
  A candidate since 2026-11-23: `EngineLockingTests.SeeksRacingClipTransitions_DoNotDeadlock` ran
  into its 60 s deadline once in a full-solution run with a load average of 11, then passed three
  isolated runs. The message was lost again, but reaching the deadline means the UI thread kept
  ticking and the transitions fell short: the reading stopped advancing, or was slowed more than
  eightfold. Run it in a loop under that load and keep the count of transitions it reports.
  On Windows CI, a Pdf test twice read a fixture's text as NUL characters (2026-11-24 and
  2026-11-26). The cause is DirectWrite losing the fixture PDF's glyph-to-Unicode table in Skia's
  writer, and the fixture now writes such a PDF again (`status.md` item 119). If it comes back,
  the failure says "did not read back after 5 attempts".
- **More documents.** Everything about maths was measured on one paper. Try a physics paper,
  a pure-maths paper and an ML paper.

Considered and not built: a banner saying whether the passages on a page being browsed are
ready. The preparing card covers the case that mattered (a start that has to wait).

## Decisions needed from you

None open.

## Decided

- **Maths is read as it is now** (decided by the maintainer, 11 December 2026; was open
  decision 1). Prompt `math-interpret/8` and its validator (`status.md` items 135 and 151):
  plain language first for a listener with the page at hand, notation spoken as words only where
  it helps, the share of notation allowed following the passage's own, an answer at most half as
  long again as a reading of the notation. The operator listened to a real paper under it and
  judged it good. `PassageMargin`, `MaxNotationShareAnyPassage` and the length cap stay as they
  are; change them only for something heard, and bump `MathInterpretationPrompt.Version` with them.

- **The default maths endpoint is a hosted one: Claude or OpenAI** (decided by the maintainer,
  30 November 2026; was open decision 2). The application's defaults and its set-up window
  should lead a reader to Claude (Anthropic's API) or to OpenAI, with pointers for getting a key
  and where to enter it (Settings ▸ Maths, Help ▸ Set up Rail Narrator…), rather than assuming a
  local OpenAI-compatible server. A reader running a local model is expected to find the
  OpenAI-compatible settings themselves; a guide for local models can come later. Either hosted
  choice sends page images and the surrounding text off the machine and costs money per passage,
  so the dialogue text that says so stays. Implemented (ADR-0015, `status.md` item 130): Claude
  by default, OpenAI a service of its own (`gpt-6.2-sol`), None a choice, key links in the
  endpoint editor; seen in the window (set-up, Settings, the missing-key notice). Still to do:
  OpenAI on a whole paper.
