# ADR-0021: Following a paraphrase on the page

**Status:** accepted · **Date:** 2026-12-08 · **Revises:** ADR-0004's "equation paraphrases retain whole-passage highlighting" for passages that keep words of the page (an equation alone is still highlighted whole) · **Keeps:** ADR-0004's policy (no invented timings) and ADR-0018's one aligner

## Decision

A passage spoken in other words than the page's (an interpretation by a language model, a reading
by rule) is **linked back to the page word by word where it keeps the page's words, and region by
region between them** (`ParaphraseLinks.Map`, called by `MathInterpretationResolver` when it
resolves a passage). The aligner then times it as it times any passage, and the highlight follows
it:

- A word the paraphrase keeps (in the order the page has it) is linked to that word, and shown as
  a word read, in the reading colour.
- What it says between two kept words is linked to what the passage's printed reading has
  between them (the symbols it explains, or the equation after a lead-in), marked
  `SourceLink.About`, and shown as one region, in the paraphrase colour, for as long as it is
  spoken about. Consecutive words of one region are one cue (`CueGranularity.Phrase`), framed and
  held as any coarse cue is.
- Words said where the page has nothing between its two neighbours ("for **a** nonparametric
  model", where the page has "for nonparametric") hold the word before, as a pause between words
  does.
- A paraphrase that keeps no word of the page is one region, highlighted whole, and is not
  timed: a display equation alone is always this, since its anchors are never matched.

The words are matched against the passage's **printed reading** (the fallback a pending passage
holds, with its links), not against the page's text layer: that reading already says "y sub t"
where the text layer has "Yt", and the paraphrase says it the same way. A match is the longest
common subsequence of the two word lists by spelling (letters and digits, lower case), kept only
in a run of matched words holding **at least six letters** (`MinimumRunLetters`): two or three
words in a row, or one long word.

## Why

A sentence with maths in it, or a lead-in and the equation it introduces, is among the longest
passages of a page, and a lead-in and its equation can fall on two pages. It was highlighted
whole for all of it, though much of what was said was the page's own sentence read as printed,
so the place being read was lost in the passages that are hardest to follow.

### How much of a paraphrase is the page's words

The 47 interpreted passages of the Claude benchmark (`status.md` item 147: 21 of `nbag025.pdf`,
26 of Liu and Yang 2016), each answer set against the passage's text layer:

| | Spoken words | Matched in order | Kept (runs of ≥ 2 words) | Kept (runs of ≥ 6 letters) |
|---|---|---|---|---|
| Liu and Yang | 1,998 | 322 (16 %) | 261 | 235 |
| `nbag025.pdf` | 2,325 | 380 (16 %) | 317 | 264 |

Most of the kept words are a lead-in sentence said as printed; most of the rest of a paraphrase
explains an equation and becomes its region. The two rules differ only on short runs. "Two
words in a row" also keeps runs of short words: on `nbag025.pdf` mostly the "i j", "j t" and
"i j t" of one subscript matched against another's, on the other paper numbers ("0 75", "a 6 as
n"). It drops single long words ("constants", "recursively", "defined"), which "six letters"
keeps. Six letters was taken.

### The sample note, through the application

The sample note (`site/samples/smoothing-note.pdf`) narrated from an empty profile with the 7
answers Claude had given for it earlier in its cache and no key (so nothing was sent), from this
branch's build: 22 of 22 passages word-timed, where the same narration with the passages
interpreted had 15 of 22 (status item 148). Each interpreted passage was linked as below (from
the saved narration's plan):

- "Suppose we have observations y **one through y** n and want a forecast y hat t plus one of
  the next value": every word linked to its word, "one through y" to the "…," between y₁ and
  yₙ.
- "The forecast for the next period is a weighted average of the newest observation and the
  previous forecast", word by word; then "the newest observation, y sub t, gets weight lambda,
  and …" as one region, the equation that follows on the page.
- "The weight on an observation k periods old is lambda **times one minus** lambda **raised to
  the power k**, so it shrinks geometrically with age": the two explanations to "−" and to
  "k ,", the rest word by word.
- "With the one-step forecast error" to "With" (four letters, not kept alone), "e sub t plus
  one" to eₜ₊₁, "defined as the next observation minus its forecast" to "= yₜ₊₁ − ŷₜ₊₁,", "we
  minimise the sum of squared errors" word by word, and the rest to the equation after it.
- "Exponential smoothing settles the conflict with one constant **the smoothing constant**
  lambda **which lies** between zero and one": the inserted words hold "constant" and "λ".

The first version lit a kept word's own anchor in the region after it ("alone:" is one word of
the page, and its colon followed "alone" into the gap); a region now leaves out the anchors of
the two kept words around it unless nothing else is there ("xi" of "ξt", when "t" was kept).

### What the highlight claims

A word cue says: this word of the page is being said now. The word is the page's (a match of
spellings in order), and when it is said is measured by the aligner on the clip's audio, as for
any passage. A region cue says: what is being said now is about this part of the page, and the
evidence is that the paraphrase said the words on either side of it. Neither is a guess about
the audio: no time is spread over words by their length (ADR-0004). Holding a word through
inserted words is what the scheduler already does through a pause.

## Done where

- `ParaphraseLinks` (Domain, `Following.cs`) and `SourceLink.About`.
- `MathInterpretationResolver.InterpretAsync` maps every passage resolved to a paraphrase
  (`ModelGenerated` and `LocalRule`) against the passage as it was linked (the pending fallback,
  or the paraphrase a regeneration replaces), with the passage's display equations as regions.
- `NarrationCoordinator.FollowsThePage` decides what is timed: a passage read word for word, or a
  paraphrase with more than one link and at least one word of the page.
- Stored timing stays one cue a word (`BindTimings`); the cues are joined into regions when a
  clip is attached (`ShownTimings`), so a cached or saved clip is shown with the links of now.
- `CueScheduler.AttachClip` validates against the passage as spoken: the scheduler's plan holds
  the pending fallback, whose words are not the paraphrase's.
- The window shows a kept word in the reading colour and a region in the paraphrase colour, and
  frames a following paraphrase by its first word before it is played.

No version constant moved: an interpretation's text and its cache key are unchanged, the links
are made when a passage is resolved and are not cached, and a clip's cues are bound to the links
when it is attached. Interpreted passages already in the speech cache are aligned when next
played, as any clip without current word timing is. A narration saved before this keeps its
whole-passage links and plays as recorded.

## Considered

- **Asking the model to cite the words it keeps.** A prompt change (and a cache bump), and a
  claim by the model about the page where a comparison of the two texts is a fact. The
  verbaliser path that asks for cited anchors validates them for that reason.
- **Matching against the text layer.** "Yt", "σ2t" and "ξt" do not spell "y sub t", "sigma t
  squared" or "xi sub t"; the printed reading does.
- **Following a display equation alone.** Its paraphrase has no word of the page to anchor to,
  and its anchor is the equation's region; moving through its lines by the share of words said
  would be timing by length.
- **Trusting single short words.** "the", "of", "a" and the letters of subscripts are in every
  passage; trusted, they pulled the highlight back to a word read long before.

## Risks and not verified

- **Not watched in the window.** The links were read from a saved narration's plan and the cues
  are tested; nobody has listened with the page in front of them.
- **Order.** A paraphrase that says the page's clauses in another order keeps only those in
  order; the rest fall into regions.
- **A long insertion between two adjacent words** holds the word before for as long as it lasts.
- **Alignment time.** Interpreted passages are now aligned, which they were not. The note's
  narration here reported 23 s waiting for the aligner; its narration with the passages
  interpreted for status item 148 reported 21 s. Two runs, not a measurement of the cost.
- One note of 22 passages and two papers' answers in a script; no whole paper narrated with it.
