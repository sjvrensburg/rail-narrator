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
- a note of the reader's that is missing there is taken out here only when it was certainly deleted
  there; otherwise it is kept, goes back in with the next write, and the reader is asked (next section).

## A note missing from the PDF (amended 30 December 2026)

At first every missing note was kept, so one deleted in another program came back; losing one was
judged worse. The trial with RailReader2 had shown the difficulty: open on the same file, it saved
without a highlight written since it had read the file, which nobody had deleted. It reads the
annotations once and saves from that copy, making each page it holds annotations on what the copy says.

A note is **certainly deleted** only when the program must have read it (`NotesElsewhere`):

1. another note of ours, *first* written with it or later, is still on **its page**: the program held
   that note, so it read the file after that write, and the missing one was there by then; or
2. the file begins with the very bytes last written here, so the program only added to them. Poppler
   (Okular, Evince, Papers) saves so.

`pdf.json` keeps two numbers for each note: the write that first put it into the PDF, which is
evidence, and the write since which it has been there without a break, which is what it is judged by.
They must not be one number: a note put back has a new second one, but a program may have known it
since the first. A note made or imported elsewhere has no first number, because the program it came
from never needed to read it here; nor has one written before this was recorded. A note on another
page proves nothing, because a page the program holds nothing on is not touched.

- Certainly deleted: taken out here too, said in a notice with *Bring back*, and kept in
  `deleted-elsewhere.json` (Review ▸ *Bring back notes deleted elsewhere*, the latest removed first).
  Ctrl+Z puts it back as well.
- Not certain, or with a reply still standing, or one page of a sentence marked across a page
  break: kept, and a notice offers to remove it.
- Changed here since it was written, or its card open: kept without asking.
- Deleted *here* and brought back by an older copy: the reader's again, and a notice offers to remove
  it. `pdf.json` keeps the ids of deleted notes for this. Before, it came back without a word.

A write that finds the file changed judges in the same way, so it does not put back what was deleted.

*Measured:* the first three forms of the rule were wrong (one number for each note; notes made elsewhere
counted as evidence; a number surviving its note's absence), each found by random histories of
the reader and two RailReader2 windows left open. As it is, 1,200 such histories (25 steps each, through
the application's writer and Core's store) had about 10,700 notes missing though nobody deleted them,
counted each time one was looked at, and none was judged deleted; 787 deletions were recognised. 40 others
are a test, which fails with any of three such mistakes put back. In an earlier run about a fifth of the
real deletions met were certain and the rest asked about; the histories are harsher than use, with
old windows open most of the time. Real saves by Poppler 26.01 were judged rightly, fresh and from
an older copy.

*Not covered:* the deletion of a page's only or newest note by a program that saves the whole file is
asked about, never certain. A note taken out by the write made on closing is said nowhere; the Review
menu brings it back. The maintainer tried
it with RailReader2 itself on 31 December 2026: the first of two highlights on a page, deleted there,
was removed here with *Bring back*. Acrobat and Windows have not been tried.

## Measured

Thirteen PDFs from the reference machine (1 to 99 pages, up to 10 MB), one highlight written: every page drew
the same after the save; the save took 0–69 ms, reading the annotations 0–142 ms and drawing
all pages about 6–36 ms a page. A write draws the pages twice, so it is done off the UI thread.
Repeated on Core 0.107.1 with a note, a rectangle and a pen stroke in each of 13 papers: all three
read back, and the other pages compared (up to the first 8 of each PDF) drew the same.

## Consequences

- The whole file is saved again, so its size changes a little (one grew from 1.8 to 3.9 MB) and a
  sync service uploads it again after each run of edits.
- An undo of an edit does not win over the same note changed by another program in the same session.
- An annotated copy made from a PDF that holds the notes goes through the same reconciling save, so
  it has them once. Copies do not carry the last line: they are documents of their own.
- `rail-narrator-interpret-export` still hashes files as they are.
