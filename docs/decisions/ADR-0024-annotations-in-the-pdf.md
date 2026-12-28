# ADR-0024: Annotations go into the reader's PDF, once they say so

**Status:** accepted, implemented (2026-12-28) · **Date:** 2026-12-28 · **Amends:** ADR-0014 ("The reader's PDF is never modified")

## Decision

The reader's annotations are written into the PDF they were made on, as native annotations, after
the reader is asked **once for each document**. The operator asked for this on 28 December 2026, in
place of keeping them only in a sidecar, and chose the question once a document over writing
without asking.

- The question comes with the first annotation on a document. *Write into the PDF* and *Leave the
  PDF alone* are remembered; closing the dialogue without an answer leaves the PDF alone until the
  document is next opened. Neither button has the focus: a Space meant to pause the reading, pressed as the
  dialogue opened, answered it in the first version. Review ▸ *Keep annotations in the PDF* changes
  the answer later.
- A digitally signed or read-only PDF is not written, and the reader is told why.
- Narration highlights are still never written into a PDF.

## The document stays the same one

Extraction, plan, reading position, notes and a saved narration are found by the SHA-256 of the
PDF's bytes, which every write changes. A document's **id** is now the hash of its bytes *as first
seen*. A file never written to is its own id, so nothing kept before moves and no version constant
changed. `DocumentIdentities` finds the id of a file, in this order:

1. `annotations/identities.json`: this computer wrote it (hash to id, recorded before the file is
   replaced).
2. Its last line, `%RailNarrator-Document: <id> <SHA-256 of everything before the line>`, after
   `%%EOF`, where a PDF reader ignores it. This is how another computer knows it. The digest ends
   the claim as soon as another program changes the file, by appending or by rewriting.
3. The pages: the file lies where a document annotated here lay, and its page sizes, drawing
   (400 pixels on the long side) and text are the same. This is for a file RailReader2 saved its own
   annotations into. The fingerprint carries Core's version, because another PDFium may draw a page
   otherwise; a document is then not recognised this way until it is next written.

Anything else is another document, and an earlier version's notes are offered as before.

## How it is written

`annotations.json` and its companions stay, written at every change as before. They are the working
copy, hold what a PDF annotation has no field for (links to the narration, notes not placed), and
are the backup. `pdf.json` beside them holds the answer, the ids written, and digests of the file
and the notes last written. The PDF is written from them 3 s after the last change, and on closing
or changing the document. Notes made before this existed go in with the first write after the answer.

`AnnotationsInPdf.Write` uses Core's reconciling save, which makes a page's named annotations those
it is given and deletes the rest. So each page touched is given everyone else's as well. The new
file replaces the old one, by a rename, only when:

- everyone else's annotations read back exactly as before;
- every page has the same fingerprint as before;
- the file was not changed by another program meanwhile, and is still this document.

Until Core 0.104.0 one case could not be seen that way: a pen mark of a single point was not read,
and one with a name was deleted, so such a PDF was left alone. Core now reads and keeps it
(RailReaderCore#254) and the check is gone. A pen mark with no points at all is still not read, but
stays in the file; tests hold both.

When the PDF was changed elsewhere:

- a note changed there later than here is taken (dates are compared only when the file is not the
  one last written here, because Core stamps an edit in place with the time of the write);
- marks signed with the reader's name and made by Core's writer (RailReader2, or Rail Narrator on
  another computer) become the reader's own to change;
- a note of the reader's that is missing there is **kept**, and goes back in with the next write. A
  note deleted in another program therefore returns; losing one was judged worse.
  The trial with RailReader2 showed why the two cannot be told apart: open on the same file, it saved
  without a highlight written since it had read the file, which nobody had deleted.

## Measured

Thirteen PDFs from the reference machine (1 to 99 pages, up to 10 MB), one highlight written: every page drew
the same after the save; the save took 0–69 ms, reading the annotations 0–142 ms and drawing
all pages about 6–36 ms a page. A write draws the pages twice, so it is done off the UI thread.
Repeated on Core 0.104.0 with a note, a rectangle and a pen stroke in each of 13 papers: all three
read back, and the other pages compared (up to the first 8 of each PDF) drew the same.

## Consequences

- The whole file is saved again, so its size changes a little (one grew from 1.8 to 3.9 MB) and a
  sync service uploads it again after each run of edits.
- An undo of an edit does not win over the same note changed by another program in the same session.
- An annotated copy made from a PDF that holds the notes goes through the same reconciling save, so
  it has them once. Copies do not carry the last line: they are documents of their own.
- `rail-narrator-interpret-export` still hashes files as they are.
