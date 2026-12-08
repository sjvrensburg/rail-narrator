# ADR-0020: PP-DocLayoutV4 as the layout model

**Status:** accepted · **Date:** 2026-12-08 · **Supersedes:** ADR-0008's choice of Docling Heron as the default (Heron stays usable; its reference-section rule and XY-cut++ pairing stand) · **Settles:** the open risk in ADR-0019 (the carried INT8 layout model on a processor without VNNI)

## Decision

The layout model is **PP-DocLayoutV4**: the one a release carries (`layout/PP-DocLayoutV4-int8.onnx`,
63 MB, Apache-2.0), the one set-up and Models and endpoints offer, and the first choice of the
automatic setting. It is built as the others are, through RailReaderCore's `LayoutAnalyzerFactory`
and its registry's routing: the **INT8** export on the CPU, the **FP32** export (136 MB,
downloaded only when the reader asks) on a GPU, and FP32 on the CPU where INT8 is missing. It
supplies its own reading order, so its blocks go through `ModelOrderResolver`, as
PP-DocLayoutV3's do.

`LayoutAnalyzer` takes `pp-doclayout-v4`, `heron`, `pp-doclayout-v3`, `none`, or anything else for
automatic: PP-DocLayoutV4, then Heron, then PP-DocLayoutV3, then no model. **A model is chosen
before a directory**: a release's PP-DocLayoutV4 is used although the reader has a Heron file of
their own, because otherwise the switch would reach nobody who had already installed a model.
Within a model the reader's own file still comes first. Naming `heron` in Settings keeps Heron.
Heron and PP-DocLayoutV3 are no longer offered for download; they are used when their files are
there.

One id becomes one analyzer in one place (`LayoutModelFiles.For`). The application and three
tools each mapped "not Heron" to PP-DocLayoutV3, which would have run a PP-DocLayoutV4 file
through the wrong analyzer.

**An aside set sideways in a margin is not read** (`MarginStamps`, option `SkipMarginStamps`).
PP-DocLayoutV4 has a class for margin text and gives arXiv's stamp to it; see below.

## Why

Two things were asked of it: read papers at least as well as Heron, and read the same on every
processor. It does the first on 44 papers and the second where Heron's INT8 file does not.

### Against Heron, on 44 papers

The RailDLA corpus (44 PDFs: journal articles, arXiv preprints, lecture slides), the first 20
pages of each, 675 pages, through the adapter with the application's default options and maths
left as its fallback (`rail-narrator-order-survey`, both INT8 files, on the CPU):

| | Docling Heron | PP-DocLayoutV4 |
|---|---|---|
| Headings read after the block below them | 0 of 1,035 | 0 of 1,003 |
| Other blocks read after the block below them | 6 of 6,375 | 5 of 5,949 |
| Passages planned | 15,835 | 15,893 |
| Characters to speak | 2,181,533 | 2,167,095 |
| Display equations (blocks) | 434 | 468 |
| Titles | 5 | 54 |
| Reference blocks | none (found by their heading) | 121 |
| Decoration blocks (an equation's number is one) | 2 | 284 |
| Footnotes | 66 | 142 |
| Captions | 544 | 757 |
| Tables, algorithms | 211, 34 | 225, 53 |
| Documents that failed | 0 | 0 |

Neither script read a bibliography entry, and neither ended a passage in an equation's number.
The scripts differ by under one per cent in length. Read side by side on the papers where they
differ most, the differences are of the kind ADR-0008 found between Heron and PP-DocLayoutV3:
PP-DocLayoutV4 calls a paper's title a title (Heron: a heading, or text), labels more footnotes
(an ACM permission block that Heron read as prose is skipped), announces three blocks on a set
of slides as algorithms where Heron read their lines, and joins a "CCS Concepts" heading to its line. Where
a PDF's pages hold figures with their own text layer, both read fragments of it, differently.

What PP-DocLayoutV4 gave that needed an answer was the arXiv stamp, next.

### Asides, and the stamp in the margin

PP-DocLayoutV4 has PP-DocLayoutV3's 25 classes, one of them text in a margin, which the adapter
has always read as prose. It gives that class to the identifier arXiv prints up the left edge of
a first page: twelve of the 44 scripts had a line like "arXiv:2601.07483v1 [cs.CV] 12 Jan 2026",
most as their first. Heron, with
no such class, calls the stamp a page header, which is not read. (ADR-0008 recorded the same of
PP-DocLayoutV3.)

Every aside it found in the 44 papers was listed (`rail-narrator-order-survey --list Aside`): 29,
of which 12 are arXiv's stamp, 2 are an IEEE conference's line down the left edge of a first page,
and 15 are empty strips at the edge of one scanned document's pages, with no text to read. Each
of the 14 with text is a strip 2 to 4 % of the page wide and 40 to 80 % of it tall, at the left
edge, which Core reports as turned (`UprightTurns` 1) and whose glyphs PDFium gives at 270°.
`MarginStamps` takes exactly that: **a block the model called an aside and the analysis found
turned on its side**. An aside set upright is a margin note and is the author's; sideways text
that is not an aside (the caption of a landscape figure) is content. Both are still read, and a
test holds each half; the corpus has no upright aside, so that half rests on the test. After the
rule none of the 14 is in its paper's script. The rule runs for any model with the class, so PP-DocLayoutV3 gets it too.
`NarrationVersions.ProsePipeline` is bumped, as for every rule about what is skipped.

### INT8 on a processor without VNNI

ADR-0019's pull request found that the carried Heron INT8 file missed all three display
equations of a page on a CI runner. Measured since, on that runner (AMD EPYC 7763: AVX2, no
VNNI) and on the reference machine (AVX-512 VNNI), over three public arXiv papers and the
website's sample note, 49 pages, each model as INT8 and FP32 (`layout-survey`, a job in this
pull request's workflow for one run):

| | Reference machine | Runner without VNNI |
|---|---|---|
| Heron FP32 | (the reference) | the same script, every line of four documents |
| Heron INT8: display equations, captions | 53, 39 (FP32: 53, 39) | **0, 0** |
| Heron INT8: script lines differing from its FP32 | 7 of 349, 5 of 379, 0 of 25 | 286 of 324, 223 of 325, 10 of 25 |
| PP-DocLayoutV4 FP32 | (the reference) | the same script, every line of four documents |
| PP-DocLayoutV4 INT8: display equations, captions | 60, 60 (FP32: 60, 60) | 59, 61 |
| PP-DocLayoutV4 INT8: script lines differing from its FP32 | 2 of 354, 3 of 379, 0 of 25 | 6 of 354, 14 of 380, 0 of 25 |

(The fourth document's pages are figures of other documents' pages with their text layers; its
script differs by hundreds of lines between any two runs, INT8 against FP32 on one machine
included, and says nothing here.)

So FP32 is the same everywhere; Heron's INT8 file without VNNI collapses to text, headings,
figures and tables, with no equation, caption, algorithm or title at all; and PP-DocLayoutV4's
INT8 file holds. It is not untouched: on the runner it found fewer blocks than on the reference
machine (text 344 against 383, figures 30 against 41, titles 4 against 12), and the lines that
differ are figure labels and caption fragments. The reading units were the same in number but
for captions (display equations 53 and 53, prose 829 and 830, headings 77 and 80, tables 18 and
18).

The pull request's workflow now holds this: on the Linux runner the carried file must find the
sample note's three display equations. On its first run the runner was another processor
exposing AVX2 only (AMD EPYC 9V74), and it found them; the AppImage then planned the note in the
22 passages the Windows runner and the reference machine plan, where Heron's INT8 file had made
25 of it with the equations read as prose.

### Speed

Not the reason, and not measured properly: the corpus runs shared the machine with other work.
On the idle runner, 49 pages took Heron INT8 39 s, PP-DocLayoutV4 INT8 47 s, Heron FP32 48 s and
PP-DocLayoutV4 FP32 61 s. Core's record for PP-DocLayoutV4 is INT8 about 1.8× faster than its
FP32 on a processor with VNNI, at recall 0.990 and precision 0.988 on 40 pages.

## Verified

- Opt-in tests with the real files: PP-DocLayoutV4 INT8 reads a two-column page left column
  first in the model's own order; its FP32 file gives the same blocks, line counts and reading
  units on the GPU (WebGPU) as on the CPU.
- `tools/fetch-layout-model.sh` fetches the file, finds it whole on a second run, and replaces
  a file of that name with another digest (the export this one superseded, which RailReader2 may
  have left in its models directory under the same name).
- On three arXiv papers and the two with an IEEE stamp the script now opens with the title.
- The package built here (377 MB compressed, 557 MB unpacked; 380 MB and 563 MB with Heron's
  file) narrated the sample note from an empty profile with the carried file: 22 passages.
- The pull request's workflow: on Windows and from the AppImage on Ubuntu 22.04 the packaged
  copy narrated the note in an empty profile with no key, 22 of 22 passages word-timed.

## Considered

- **Carry PP-DocLayoutV4 FP32 instead** (136 MB against 63 MB; one file for both devices; the
  same on every processor by measurement). Not taken, and put to the operator, who kept INT8: INT8 holds without VNNI on what was
  measured, is faster on the CPU, and is Core's routing. It is the fallback if INT8 is found
  wanting on other processors, a one-line change (`ModelManifest.Layout`) and the fetch script.
- **Carry Heron FP32** (171 MB). Fixes the processor, keeps Heron's missing classes.
- **Choose the file by processor.** Two files in every package to avoid a problem the chosen
  file does not have.
- **Treat every aside as page furniture.** Simpler, and drops an author's margin notes.

## Not done, and risks

- **Two runners, 49 pages on one and one page on the other.** "Holds without VNNI" is that
  measurement. No Intel processor without VNNI (before Ice Lake) was run.
- **Heron INT8 is still what a reader with RailReader2's files and no release gets** when no
  PP-DocLayoutV4 file is found, and it is Core's default. On a processor without VNNI it reads
  as described above. Reported as RailReaderCore issue #243; the application does not check
  the processor.
- **The corpus run used the INT8 export that the carried one superseded** (the file RailReader2
  had downloaded). Core's registry says the two differ only in the page-geometry head, with every
  other output identical; the processor comparison and the tests used the carried file.
- **No reader has listened to a paper under PP-DocLayoutV4.** The comparison is of scripts.
- **Maths interpretation end to end under PP-DocLayoutV4** was not run with a language model.
  One page went through the formula model under it: the transcriptions compared were Heron's,
  an equation whose crop loses its first symbol included (`status.md` item 147).
- Narrations saved with documents and the website's samples were made under Heron and play as
  recorded.
