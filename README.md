# Rail Narrator

Rail Narrator reads a PDF aloud. While it reads, it highlights the passage being spoken in the
page itself and keeps that passage in view. It is made for papers and technical documents,
mathematics included: instead of reading out symbols, it can say what an equation *means*, in the
paper's own terms.

Hear it read a page, maths included, on its [website](https://sjvrensburg.github.io/rail-narrator/).

It is a companion to [RailReader2](https://github.com/sjvrensburg/railreader2) and is built on the
same PDF engine, [RailReaderCore](https://github.com/sjvrensburg/RailReaderCore).

> **Early release (v0.1).** It works end to end on Linux, where it was developed. The Windows
> build is a **preview**: it is built and tested automatically, but nobody has yet run it on a
> Windows PC. Please [report what you find](https://github.com/sjvrensburg/rail-narrator/issues).

## What it does

- **Reads aloud with the page in front of you.** The sentence being read is highlighted where it
  is printed, and the highlight moves word by word, whichever voice reads: a model that comes
  with Rail Narrator measures where each word lies in the audio. A passage of maths said in
  other words than the page's is followed too: the words it keeps of the sentence are
  highlighted one by one, and the equation or symbols it is explaining while it explains them
  (an equation on its own is highlighted whole). The view follows the reading, at any zoom.
- **Reads maths for meaning.** Give it a key for Claude (the default) or OpenAI, or point it at a
  model on your own computer (any OpenAI-compatible server). The model looks at each equation and each
  sentence with maths in it, and the narrator then says what the maths means. Without a model,
  an optional formula model reads display equations aloud as notation ("x sub t equals …"), and
  without that the narrator says that an equation is there.
- **Skips what you would skip.** It passes over contents pages and the affiliations on a first
  page. With the layout model, which comes with it, it also leaves out running heads, page numbers,
  footnotes, references, figures and table cells.
- **Lets you take notes as you listen.** Press N to note what was just read, or H to highlight
  it; pressed just after the next sentence starts, they still mean the one you heard. Annotate mode (Ctrl+E) gives you highlighters, underline, strikeout, sticky notes, a pen
  and boxes; a double click on a mark writes its note, overlapping marks of one colour become one,
  and notes are spell checked. You can select and copy text, copy and paste a note or a drawing, reply to a note (a co-reviewer's too), mark it accepted or completed, and filter the list of notes by whose they are, their colour and their status. With the first note on a PDF you are asked, once, whether your notes should be written into the file, where any PDF reader shows them, or kept apart. You can export them as Markdown, as
  an annotated copy of the PDF, or for RailReader2, and they follow you to a revised version of
  the same paper.
- **Narrates a whole document ahead of time.** File ▸ Save narration with document… prepares
  every passage once and keeps the result beside the PDF. From then on it plays with no language
  model and no speech engine. File ▸ Export audiobook (M4B)… turns it into an audiobook with a
  chapter at each heading. A saved narration is played as it was recorded: File ▸ Reload without
  the saved narration reads the pages again (for a correction, or to narrate it anew), and File ▸
  Delete the saved narration… removes it.
- **Keeps your work on your computer.** Speech, layout and formula models run locally. Nothing
  leaves your machine unless you set up a remote maths endpoint yourself.

## Install

Download the latest version from the
[releases page](https://github.com/sjvrensburg/rail-narrator/releases/latest).

### Linux (x64)

**AppImage** (simplest): download `rail-narrator-x86_64.AppImage`, make it executable and run
it. It includes everything it needs, sound included.

```bash
chmod +x rail-narrator-x86_64.AppImage
./rail-narrator-x86_64.AppImage            # or: ./rail-narrator-x86_64.AppImage paper.pdf
```

[AppImageUpdate](https://github.com/AppImageCommunity/AppImageUpdate) can bring it up to the
latest release, and tools such as Gear Lever add it to your applications menu.

**Archive:** `rail-narrator-<version>-linux-x64.tar.gz` needs PortAudio for sound
(`sudo apt install libportaudio2` on Debian and Ubuntu, `sudo dnf install portaudio` on Fedora).

```bash
tar -xzf rail-narrator-*-linux-x64.tar.gz
cd rail-narrator-*-linux-x64
usr/bin/rail-narrator                      # or install it for your user, with a menu entry:
cp -r usr/. ~/.local/
```

Either needs a Linux from 2022 or later (glibc 2.35: Ubuntu 22.04, Debian 12, Fedora 36).

### Windows (x64), preview

Run `rail-narrator-setup-x64.exe`. It installs for your user, needs no administrator rights, and
can add Rail Narrator to *Open with* for PDFs. If you'd rather not install anything, unzip
`rail-narrator-<version>-win-x64.zip` anywhere and run `rail-narrator.exe`.

Neither is code-signed, so Windows SmartScreen may warn you. Choose **More info**, then
**Run anyway**.

## Getting started

Rail Narrator reads aloud as installed: there is nothing to download first. It comes with a voice
(Phonon, with 25 British and American voices), the layout model that finds headings, figures,
tables and equations so the reading skips what it should, and the model that times each word for
the highlight. Use *File* ▸ *Open PDF…* (Ctrl+O), or drop a file on the window, and press
**Space** to start. A document is never read aloud until you ask.

The one thing left to choose is how maths is read. *Help* ▸ *Set up Rail Narrator…* takes you
through it (leave it for later, download the formula model, or set up a language model), and
[Reading maths](docs/maths.md) says what each choice does, sends and costs. Nothing is fetched
before the window's last button, where every download is listed with its size, its licence and
where it comes from.

Everything can also be done one piece at a time: models from the *Models and endpoints* menu, the
voice in *Settings* ▸ *Speech* and the language model in *Settings* ▸ *Maths*. A change made there
applies after a restart, which the app offers.

**A voice of your own.** A voice you make in [Gradium Studio](https://studio.gradium.ai/) (the
company behind Phonon) can be added to Phonon: download it there (a `.safetensors` file), then
drop it on the window, or choose it in *Settings* ▸ *Speech* ▸ *Voices you added to Phonon*, give it
a name, and *Add voice*. Rail Narrator checks that it is a voice made for the model it carries, has
Phonon speak a sentence in it, keeps a copy on your computer, and lists it in the toolbar after a
restart. Add only a voice made from a recording you have the right to use.

**A higher-quality voice model.** Phonon's voices speak through a small model, chosen because it answers
quickly. Gradium's larger one has the same voices, is a 71 MB download and may be used commercially:
*Settings* ▸ *Speech* ▸ *Voice model*, in 0.1.28 and later.
[Using the higher-quality voice model](docs/voice-model.md) says how the two compare, and how to set it
up by hand in earlier versions.

**A speech server instead of a model on this computer.** Any server that answers OpenAI's
`/v1/audio/speech` can be the voice: OpenAI itself, or one on your own machine or network. In
*Settings* ▸ *Speech*, choose *Speech server (OpenAI's speech route)*, then under the advanced
settings give its address (the part before `/audio/speech`, such as `http://127.0.0.1:19191/v1`),
its model, the voices to offer, and a key if it needs one. Each passage's text is sent to that
server. Its words are highlighted one by one as any voice's are, from timing measured on the audio
by a model that comes with Rail Narrator.

**Between passages.** An engine speaks each passage on its own, so passages can differ in loudness
(Phonon's by up to 6 dB on two pages of a paper), and with a speech server one can run into the
next or end on a click. *Settings* ▸ *Speech* ▸ *Between passages* evens out the loudness and
smooths the joins (fades, and a pause of at least 500 ms after each passage), for any engine. Until
you choose, a speech server gets both, Phonon even loudness only, and ZONOS3 neither;
changing either makes the speech again, after a restart.

### Reading maths

Text needs nothing more than a voice. Maths is read in one of three ways:

- **With nothing set up**, a sentence with maths in it is read as printed, and an equation on a
  line of its own is announced, not read.
- **The formula model** (594 MB, on your computer) reads such an equation as notation.
- **A language model** says what the maths means in plain words. Claude is chosen from the
  start and needs only an API key from your Anthropic account; OpenAI, with a key from your OpenAI
  account, is the other hosted choice. With either, each passage with maths is sent to that
  company, as an image of the page area with the text around it, and is paid for by use. A model
  on your own computer, through any OpenAI-compatible server (for example llama.cpp's
  `llama-server`), sends nothing out.

[Reading maths](docs/maths.md) has the detail: how to fill in each field, what leaves your
computer, and what one paper cost.

### Keys worth knowing

| Key | Does |
|---|---|
| Space | Play / pause |
| Ctrl+→ / Ctrl+← | Next / previous passage |
| Ctrl+R | Replay the passage |
| Ctrl+F | Follow the reading on or off |
| F9 | Resume following after you scroll away |
| N / H | Note / highlight what was just read |
| Ctrl+↑ / Ctrl+↓ | Move that note or highlight to the sentence before or after |
| Ctrl+E | Annotate mode |
| C | Next colour filter (high contrast, amber, invert) |
| F6 | Sidebar: outline, script, maths review, notes |
| F1 | All keyboard shortcuts |

### From the command line

```bash
rail-narrator narrate paper.pdf        # prepares paper.narration beside the PDF
rail-narrator export paper.pdf         # writes paper.m4b, an audiobook with chapters
rail-narrator voice add my-voice.safetensors --name "My voice" --accent british   # a voice from Gradium Studio
rail-narrator voice list               # the voices you added; voice remove NAME removes one
```

On Windows, use `rail-narrator-cli.exe` in place of `rail-narrator`. Exporting an audiobook
needs [ffmpeg](https://ffmpeg.org/), which you install yourself (`sudo apt install ffmpeg`, or
`winget install ffmpeg` on Windows). Rail Narrator does not include it.

## Where your things are kept

| | Linux | Windows |
|---|---|---|
| Settings | `~/.config/rail-narrator` | `%APPDATA%\rail-narrator` |
| Models, notes, reading positions, voices you added | `~/.local/share/rail-narrator` | `%LOCALAPPDATA%\rail-narrator` |
| Caches (safe to delete) | `~/.cache/rail-narrator` | `%LOCALAPPDATA%\rail-narrator\cache` |

A PDF is changed only if you say so. With your first highlight or note on it you are asked whether
to write your annotations into the file; *Review* ▸ *Keep annotations in the PDF* changes the answer.
Its pages and other people's annotations stay as they are, and a signed PDF is never written. An
annotation you delete in another program is removed here too, or you are asked when that program may only
have saved an older copy; *Review* ▸ *Bring back notes deleted elsewhere* undoes it. Either way Rail Narrator keeps its own copy of your notes, and *Review* ▸ *Export* ▸ *Save an annotated copy
of the PDF…* makes a separate file. The highlight that follows the voice is never saved. An API key
typed into Settings is stored in the settings file, which only your user can read.

## Known limitations

- English only, for now.
- The Windows build has not yet been run on a Windows PC.
- Pages are shown one at a time, with no continuous scrolling.
- Scanned PDFs are read through OCR, which has been tried on only a few scans.
- How quickly a highlight follows the sound has been checked against the audio device's own
  clock, not measured with a microphone. Expect small delays on Bluetooth headphones.

[docs/status.md](docs/status.md) lists what has been verified, how it was measured, and what has
not.

## Licence and credits

Rail Narrator is released under the [MIT licence](LICENSE). It is built on RailReaderCore and
uses PDFium, SkiaSharp, Avalonia, ONNX Runtime and PortAudio, with Phonon (Gradium) for speech,
PP-DocLayoutV4 for layout, Cohere Transcribe's alignment heads for word timing, and PP-FormulaNet
for formulas. Each is under its own
licence: see [THIRD-PARTY-NOTICES.txt](packaging/THIRD-PARTY-NOTICES.txt). Phonon's speech
model is under CC BY-NC 4.0: the voice that comes with Rail Narrator is for non-commercial use. Icons are from Lucide
(ISC).

## Building from source

See [docs/development.md](docs/development.md) for building, testing, how the project is laid out,
and how releases are made.
