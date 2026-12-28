# ADR-0014: Review annotations

**Status:** accepted, implemented (2026-11-24) · **Date:** 2026-11-24 · **Follows:** ADR-0001, ADR-0012 · **Amended by:** ADR-0024 (the annotations go into the reader's PDF once they say so)

## Decision

A reader can mark up a document while listening to it: pause, write a note on what was just read,
and carry on. This is for reviewing papers and student work by ear. The reader chose the
following (2026-11-24):

- After a note is saved, narration **stays paused**. Ctrl+Enter saves and resumes in one step.
- Annotations are kept in **Rail Narrator's own data directory, keyed by the PDF's content
  hash**. The reader's PDF is never modified. **Export annotated PDF…** writes a copy with
  native PDF annotations in it.
- Tools: a note or highlight on the sentence or passage just read, drag-select markup
  (highlight, underline, strikeout, squiggly), sticky notes and free text, pen and rectangle.
- Export: an annotated PDF copy, the notes as Markdown with the text they refer to, and
  RailReader2's annotation JSON in both directions.

## User annotations are not narration highlights

The brief forbids writing *narration highlights* into the PDF. Those are transient overlays that
follow the audio, and the rule stands. Annotations are a different thing: the reader's own
work, which they asked for and which must survive.

They are a separate layer:
- They are drawn under the narration highlight, so the passage being read stays visible.
- They do not touch the plan, the generation token, any cache key or any version constant.
- A narration saved with the document (ADR-0012) does not carry them, and the headless `narrate`
  and `export` commands ignore them.

## What is reused from RailReaderCore 0.94.0, and what is not

All of these are public in Core 0.94.0. Reused:

- **The model and its JSON**: `RailReader.Core.Models.Annotations`, written and read with
  `AnnotationService.ExportJson` / `ImportJson`. Core's own serialiser context is internal; these
  static helpers take any path and touch neither `AppConfig` nor Core's annotation directory.
  The format is Core's version 1, so RailReader2 can read the files.
- **Drawing**: `RailReader.Renderer.Skia.AnnotationRenderer.DrawAnnotations`. It draws in page
  points under a matrix the caller sets.
- **Hit-testing and bounds**: `AnnotationGeometry`.
- **Undo**: Core's `IUndoAction` implementations, which act on a bare `AnnotationFile`.
- **Highlight boxes from text**: `AnnotationInteractionHandler.BuildHighlightRects` and
  `CreateTextMarkup`. Both are public statics, used without a handler instance. They are fed a
  `PageText` built from the extraction snapshot's own character boxes, so a highlight needs no
  PDFium call.
- **The native PDF writer and reader** (`PdfAnnotationWriter.AddAuthoredAnnotations`,
  `PdfAnnotationReader.Read`), for the exported copy and for showing annotations the PDF already
  has.

Not reused:

- **Core's tool state machine** (`AnnotationInteractionHandler`'s pointer handling). It works
  through `Viewport` and `DocumentModel`, normally built by `DocumentController`. Rail Narrator
  extracts by calling Core directly and never builds those (`RailReaderExtractionSource`).
  Building one only for annotations would open the PDF a second time and run Core's animation
  loop beside this application's camera. The tools this application needs are written in the Pdf
  project instead, as a state machine that can be tested without a window, on top of Core's
  model, geometry and undo actions.
- **Core's stores** (`AnnotationService.Default`, `CompositeAnnotationStore.Default`). Their
  directory is fixed to `~/.config/railreader2`, the same boundary as `AppConfig`.
  `NullAnnotationStore` stays as Core's store. Rail Narrator's annotations live in a store of its
  own.
- **Writing into the original PDF** (until ADR-0024). `WriteReconciled` rewrites the whole file and breaks a
  digital signature. Only the export writes a PDF, to a path the reader chose, never over the
  source.

## Shape

- **Storage**: `$XDG_DATA_HOME/rail-narrator/annotations/<sha256>/`.
  - `annotations.json` is Core's format.
  - `links.json` is Rail Narrator's own: for each annotation, its id, the segment and reading unit
    it was made on, the extraction identity, the source character ranges, the quoted text and
    the creation time.
  - Writes are atomic (a temporary file, then a rename).
  - A file that cannot be read is renamed aside and reported, never replaced by an empty one.
  - The data directory, not the cache: annotations cannot be regenerated.
- **Links are kept beside the annotation, not in it.** Core's annotation has no field for host
  data, and unknown JSON keys are dropped. `Subject` survives the PDF round trip, but other
  viewers show it as a label. Rail Narrator sets `NativeId` (the PDF `/NM`) to a new GUID when it
  creates an annotation, and keys its links by that.
- **A note on what was just read is a highlight with a comment.** It is a `HighlightAnnotation`
  whose `Contents` is the note. The sentence is the reading unit holding the last cue; with
  Shift, it is the passage. A unit across a page break gives one annotation per page. An
  equation recovered from pixels, with no characters behind it, is highlighted by its anchor's
  own disjoint rectangles.
- **Painting draws a copy.** Undo actions change annotation objects in place, and the draw runs
  on the render thread. So the layer draws a deep copy of each page's annotations, made on the
  UI thread when they change.
- **A revised PDF has another hash.** `index.json` remembers the hash each path last had. A
  document with nothing of its own, opened at a path that had another hash with notes, is offered
  that earlier version's notes (Review ▸ Bring notes from the earlier version, and a notice); a
  revision saved under another name is chosen by hand (Review ▸ Bring notes from another version
  of this PDF…, matched by the chosen file's hash). `ReviewCarryOver`:
  - places a text markup only where its link's quoted text is found again in the new extraction,
    compared by letters and digits only, lower-cased, ligatures spelled out, so line-end hyphens,
    spacing and punctuation the text layer disagrees about do not matter. Where the words occur
    more than once, an occurrence on word boundaries wins, then the nearest to where the note was
    (page, then height); a quote under 12 letters must be found once (among whole-word
    occurrences, if any), or it waits as not placed. The mark gets the new character boxes and the passage that reads them now;
  - keeps everything else as **not placed**: a mark whose words are gone, and a sticky note, text
    box, drawing or imported mark, which quotes no text. Nothing is placed by position or by a near
    match. A text is looked for first among the characters the narration reads (so a page
    number or running head between the halves of a sentence across a page break does not hide
    it), then in all the page text. Not-placed notes are kept in the new document's
    `unplaced.json` (Core's format) with their links and earlier pages in `unplaced-links.json`
    (`earlier.json` holds only which version and when), listed at the end of Review notes, and
    exported in their own Markdown section; never drawn, never written into a PDF copy;
  - keeps each not-placed note under the page it would go on: the page its earlier page became,
    when the notes placed from that page all agree, else the same page number. *Place as before*
    puts it, with its replies, at the same coordinates there (the reader's choice, never
    automatic), and refuses when that page is not in this version. *Discard* drops it.
  - carries a reply with the note it answers (placed with it, or waiting with it), never as a
    note of its own; records each version notes were brought from (`BroughtFrom`), so the same
    version is never brought twice and a chosen PDF does not close the earlier version's offer;
  - gives every copy an id of its own (and its replies and group the matching ids), so the same
    note brought to a document twice is two annotations, never two under one /NM.
  Bringing notes over, placing one and discarding one are undoable steps. The earlier version is
  read with `Peek`, which never sets a file aside: one that cannot be read is reported, not moved.
- **A saved narration (ADR-0012) carries no annotations.** `paper.narration` holds the plan and
  audio; notes stay in the data directory, keyed by the PDF's hash, and the headless `narrate` and
  `export` commands neither read nor write them.

## Marking while listening: sentences, and a moment late (2026-12-04)

Two things got in the way of reviewing by ear (the reader, 2026-12-04): a mark made by hand often
covered a word or part of one, when the sentence was meant; and the importance of a sentence, or
its mistake, is often noticed only after the narrator has moved on. Each change is a setting
(Settings ▸ Annotations), applied at once:

- **What was heard is remembered** (`HeardHistory`, Pdf project): each sentence (or, with no word
  timing, each passage) as its cue arrives, with when it began in listening time, a stopwatch that
  runs only while the narration is audible. N or H pressed less than `NoteLookBackSeconds` (2 by
  default; 0 off) after a new sentence began goes on the sentence before it, with Shift the passage
  before, but only when that was heard straight before in reading order, so after a seek nothing
  from elsewhere is taken. The note card's title says so, and H a notice with *Use the next one*:
  the status line gives way to the reading at once and cannot say it. The history follows a newer
  copy of the same plan (`HeardHistory.Follow`: maths interpreted ahead replaces the plan every
  few seconds) and starts again only for a plan of other passages.
- **A whole-passage cue says no sentence.** With no timing inside a passage, the cue names every
  sentence's anchors; the target was the sentence with the most of them, so usually the longest.
  It is now the passage (`ReviewTarget.HeardUnit`).
- **A target moves by sentences** (`SentenceSteps`, in the narration's reading order across
  passages and pages): Ctrl+Up and Ctrl+Down with the note card open move a new note's target, or
  move the selected mark of the reader's own (H selects the one it makes); with Shift they take in
  the sentence before or after. From several sentences, Ctrl+Up keeps the last and Ctrl+Down the
  first. A mark moved is `ReviewSession.Retarget`: one undoable step that keeps its kind, colour,
  note, author and id, so replies stay with it. A run of sentences that is neither one sentence
  nor one whole passage is kept as marked by hand, so it is never taken for a sentence's or a
  passage's own mark (`MadeOn`). Not Alt: it shows the menu's access keys and, released outside a
  text box, gives the menu the keyboard.
- **Marks by hand are whole words by default** (`MarkupSnap`: `Word`, `Sentence`, `Character`;
  Ctrl while dragging gives the characters). A word hyphenated at a line end is one word. With
  `Sentence`, a drag marks every sentence it touches, from the first to the last, on as many pages
  as they run to; text the narration does not read is marked by words. A click on text with a
  markup tool marks its sentence, and a double click grows that mark to the passage
  (`ClickMarksSentence`, on by default); a click on an annotation still selects it, and so does a
  click on words already inside a mark (`ReviewSession.CoveredBy`), which catches a third click and
  a click between a marked passage's lines, where nothing is drawn. A new note moved onto words
  that already carry their own mark (`MadeOn`) joins that mark's note rather than adding a second.
  Ctrl+Up and Ctrl+Down are left alone while a list, tree, slider or drop-down, or a part of one,
  has the focus.
- **H's colour** is `QuickHighlightColourIndex` (yellow by default): H does not pause, so a colour
  of its own is a mark made now for a note written later from Review notes.
- **After a pause for a note**, the next Play may go back `StepBackAfterNoteSeconds` within the
  passage (0 by default), only if the reading is still where the note paused it. It is a resume
  that moves the paused clip back (`NarrationCoordinator.ResumeSteppedBackAsync`), not a seek: a
  seek is a request to read and would end a pause in following that the reader's browsing began.

None of this touches the plan, a cache key, the generation or a version constant.

## Closer to RailReader2's tools (2026-12-14)

The reader, after some weeks of use (2026-12-14): a highlight could not be given a note by double
click, the note card could not be moved, dictation (Handy) did not reach it, notes were not spell
checked, a paragraph could not be marked from beside it, and overlapping highlights stacked.

- **A double click on a mark writes its note**, in annotate mode (on a mark that was there before
  the click; a mark the first click made still grows to its passage) and outside it. Outside it a
  click on text reads from there, so on a mark the click waits 350 ms for a second one before it
  reads (`PdfSurface`). Enter does the same for the selected annotation, and a right click on an
  annotation opens its menu (note, copy, colour, join, delete).
- **Overlapping marks of one kind and colour are joined** (`ReviewSession.MergeOverlapping`, Core's
  `TextMarkupMerge` and `MergeAnnotationsAction`): a mark made by hand joins the marks it overlaps
  as part of the same undoable step (setting `MergeOverlappingMarks`, on by default; RailReader2's
  is off by default), and Review ▸ Join overlapping marks does it for the selected mark or the page
  shown. Marks made here are compared by the text they are on, not by their boxes, so two that
  only touch are left apart and the leading between lines joins nothing; a mark with no link (an
  import) by its boxes, as Core compares them. The joined mark has a new id, the union of the
  ranges, its quote read from the page again, and `ByHand`. Never joined: marks whose notes differ,
  a reply, a mark across a page break (one annotation a page), and the PDF's own annotations. H
  and N still make their own mark (`MadeOn`).
- **A drag may begin beside the text** (`MarkupDrag`): a press on blank paper anchors at the
  nearest character, as Core's does, but marks nothing until the pointer is on a line of text, so a
  paragraph is marked from the margin and a slip in the margin still marks nothing. A click there
  is not a click on a sentence (`StartedOnText`).
- **The note card is moved by its title** and stays where it is put until the note is closed. It
  is still a card in the window, not a window of its own as RailReader2's dialogue is: it follows
  the target (Ctrl+Up, Ctrl+Down) and keeps the page in view.
- **Spelling** (`SpellCheckService` in Infrastructure, `TextBoxSpellCheck` in the App, both
  adapted from RailReader2): Hunspell dictionaries read by WeCantSpell.Hunspell; en_GB and en_US
  are carried in `dictionaries/` beside the application, the reader's own in
  `$XDG_DATA_HOME/rail-narrator/dictionaries/` win, and on Linux the system's are offered too.
  Settings ▸ Annotations (`SpellCheck`, `SpellCheckLanguage`), applied at once.
- **Dictation pasted through Wayland's virtual keyboard arrives as Escape.** Handy sets the
  clipboard and sends Shift+Insert with wtype, which brings its own keymap with Insert at the first
  key code. Under Xwayland Avalonia keeps the old keymap, so the key is Escape with Shift held
  (measured with wtype 0.4 under labwc: `Escape phys=Escape mods=Shift`), and the note card took it
  as Cancel. In a text box of the main window, Escape with exactly Shift or exactly Ctrl now pastes
  (`MainWindow.IsPasteFromAVirtualKeyboard`). Text such a tool types key by key still arrives as
  other keys; that needs Avalonia to take up the keymap, or a tool that types through uinput.
- Also from RailReader2: Ctrl+C copies the selected mark's text, Backspace deletes, and Shift
  with the pen draws a straight line.

## The rest of RailReader2's tools (2026-12-14)

The five tools the section above left to RailReader2, as it has them:

- **Select text** is a tool of annotate mode: a drag selects exactly the characters it covers (a
  double click, the word), nothing is marked, Ctrl+C copies the words (quoted as a mark's are:
  ligatures written out, a word broken at a line end joined), and a right click on the selection
  marks it with a markup tool in that tool's colour. The selection lasts until the next press or
  another tool.
- **Copy, cut and paste** (Ctrl+C, Ctrl+X, Ctrl+V) for what Core calls copyable: a sticky note, a
  text box, a box, a pen stroke. A text markup belongs to the text it is on, so Ctrl+C on one
  still copies its words. A paste is a new annotation of the reader's (new id, their name, now),
  put on the page shown: where the original is, a step of 10 points aside for each paste onto
  the page it was copied from, and kept inside the page. The clipboard (`AnnotationClipboard`) is
  the application's, so a copy can be pasted into the next document opened; one of the PDF's own
  annotations can be copied too, and the copy is the reader's.
- **Replies** (R, the menu on an annotation, *Reply* in the list): a sticky note of the reader's
  that names the first note of the thread (`InReplyTo`), so threads are flat, as Acrobat and
  RailReader2 keep them. A reviewer's note that the PDF carries is answered the same way and the
  reply is kept with the reader's annotations; the PDF's note is not changed, and one with no
  `/NM` cannot be answered (nothing here may give it a name). A reply is listed under its note
  and **not drawn on the page**, where it would sit on the note it answers (Core's renderer
  draws it as another note icon at the same corner); a PDF viewer shows it in the thread too.
- **Review state** (accepted, rejected, cancelled, completed, or none), on the reader's own
  annotations and replies, from the menu on an annotation, the Review menu or *Status* in the
  list. Core writes it into an annotated copy as Acrobat's `/State` with `/StateModel /Review`.
- **Filters on the list**: whose (everyone's, the reader's, the PDF's), which colour (by the
  reader's names for the five), which status. A note is listed with its replies and by any of
  them. Copying or saving the notes as Markdown takes what the list shows, and says so when a
  filter is on. The filters are not remembered between sessions.

An annotated copy with a reply in it is written by Core's `WriteReconciled`, not
`AddAuthoredAnnotations`: only the reconciling save writes `/IRT`, which PDFium cannot. That save
makes each page it visits hold the named annotations of the file it is given and deletes the
others, so every such page is given the PDF's own named annotations too, as Core reads them
(it finds them unchanged and leaves them alone; one without `/NM` it never touches). A copy with
no reply is written as before.

Not done: pasting at the pointer (a paste is moved with the Select tool), remembering the
filters, and a state on a note of the PDF's own (Acrobat records that as a reply that carries the
state; here the reader replies and sets the reply's state).

## Consequences

- Annotations made here open in RailReader2 by export and import. They do not appear there on
  their own, because the two applications keep separate stores.
- The exported copy appends annotations to the original's bytes, so annotations already in the
  PDF (a co-reviewer's, say) are kept. A signed PDF's copy is no longer validly signed, and the
  export says so.
- Notes follow a revision only by the words they are on. A sentence the author reworded, even by
  one word, leaves its note not placed rather than on the nearest text.
- Verified in the GUI (2026-11-24) on a 27-page journal article revised with `qpdf` (cover page
  and last page dropped): of six notes, the N highlight and a hand mark ending mid-word were
  placed on the same words one page earlier; the pen stroke, two boxes and a note on the dropped
  page were not placed; *Place as before* put the pen circle back round the same keywords on the
  page its page became. A revision at another path took the same notes through the file chooser.
