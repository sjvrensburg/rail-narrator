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
  is printed. With a voice that times its words, the highlight moves word by word. The view
  follows the reading, at any zoom.
- **Reads maths for meaning.** Give it a key for Claude (the default) or OpenAI, or point it at a
  model on your own computer (any OpenAI-compatible server). The model looks at each equation and each
  sentence with maths in it, and the narrator then says what the maths means. Without a model,
  an optional formula model reads display equations aloud as notation ("x sub t equals …"), and
  without that the narrator says that an equation is there.
- **Skips what you would skip.** It passes over contents pages and the affiliations on a first
  page. With the layout model installed, it also leaves out running heads, page numbers,
  footnotes, references, figures and table cells.
- **Lets you take notes as you listen.** Press N to note what was just read, or H to highlight
  it; pressed just after the next sentence starts, they still mean the one you heard. Annotate mode (Ctrl+E) gives you highlighters, underline, strikeout, sticky notes, a pen
  and boxes. Your notes stay beside the PDF, never inside it. You can export them as Markdown, as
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

The first time Rail Narrator starts, a set-up window takes you through three choices and then
downloads what you chose. Nothing is fetched before its last button, where every download is
listed with its size, its licence and where it comes from.

1. **A voice.** Rail Narrator comes without a speech model. You have two choices:
   - **Phonon** (71 MB, recommended): a fast voice with British and American accents, which
     highlights each word as it is spoken.
   - **Kokoro** (164 MB): another set of voices, slower. Tick *Highlight each word as it is
     spoken* to have its word timing too (163 MB more).
2. **The layout model** (69 MB, recommended). It finds headings, figures, tables and equations,
   so the reading skips what it should.
3. **Maths.** Leave it for later, download the formula model, or set up a language model.
   [Reading maths](docs/maths.md) says what each choice does, sends and costs.

When the downloads are done Rail Narrator opens, ready to read. Use *File* ▸ *Open PDF…*
(Ctrl+O), or drop a file on the window, and press **Space** to start. A document is never read
aloud until you ask.

You can skip set-up and open it again from *Help* ▸ *Set up Rail Narrator…*. It is offered at
each start until a voice is installed, unless you tick *Do not offer this at start again*.
Everything in it can also be done one piece at a time: models from the *Models and endpoints*
menu, the voice in *Settings* ▸ *Speech* and the language model in *Settings* ▸ *Maths*. A
change made there applies after a restart, which the app offers.

**A speech server instead of a model on this computer.** Any server that answers OpenAI's
`/v1/audio/speech` can be the voice: OpenAI itself, or one on your own machine or network. In
*Settings* ▸ *Speech*, choose *Speech server (OpenAI's speech route)*, then under the advanced
settings give its address (the part before `/audio/speech`, such as `http://127.0.0.1:19191/v1`),
its model, the voices to offer, and a key if it needs one. Each passage's text is sent to that
server. Its words are highlighted one by one only with the optional aligner installed (Settings ▸
Reading says whether it is).

**Between passages.** An engine speaks each passage on its own, so passages can differ in loudness
(Phonon's by up to 6 dB on two pages of a paper), and with a speech server one can run into the
next or end on a click. *Settings* ▸ *Speech* ▸ *Between passages* evens out the loudness and
smooths the joins (fades, and a pause of at least 500 ms after each passage), for any engine. Until
you choose, a speech server gets both, Phonon even loudness only, and Kokoro and ZONOS3 neither;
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
```

On Windows, use `rail-narrator-cli.exe` in place of `rail-narrator`. Exporting an audiobook
needs [ffmpeg](https://ffmpeg.org/), which you install yourself (`sudo apt install ffmpeg`, or
`winget install ffmpeg` on Windows). Rail Narrator does not include it.

## Where your things are kept

| | Linux | Windows |
|---|---|---|
| Settings | `~/.config/rail-narrator` | `%APPDATA%\rail-narrator` |
| Models, notes, reading positions | `~/.local/share/rail-narrator` | `%LOCALAPPDATA%\rail-narrator` |
| Caches (safe to delete) | `~/.cache/rail-narrator` | `%LOCALAPPDATA%\rail-narrator\cache` |

Your PDFs are never changed. Highlights and notes are kept separately, by the PDF's content, and
*Review* ▸ *Export* ▸ *Save an annotated copy of the PDF…* writes them into a copy. An API key
typed into Settings is stored in the settings file, which only your user can read.

## Known limitations

- English only, for now.
- The Windows build has not yet been run on a Windows PC.
- The optional forced aligner, which measures word timing more closely, is Linux-only and is
  installed from the source code ([how](docs/word-highlighting.md)).
- Pages are shown one at a time, with no continuous scrolling.
- Scanned PDFs are read through OCR, which has been tried on only a few scans.
- How quickly a highlight follows the sound has been checked against the audio device's own
  clock, not measured with a microphone. Expect small delays on Bluetooth headphones.

[docs/status.md](docs/status.md) lists what has been verified, how it was measured, and what has
not.

## Licence and credits

Rail Narrator is released under the [MIT licence](LICENSE). It is built on RailReaderCore and
uses PDFium, SkiaSharp, Avalonia, ONNX Runtime and PortAudio, with Kokoro and Phonon (Gradium)
for speech, Docling Heron for layout, and PP-FormulaNet for formulas. Each is under its own
licence: see [THIRD-PARTY-NOTICES.txt](packaging/THIRD-PARTY-NOTICES.txt). Icons are from Lucide
(ISC).

## Building from source

See [docs/development.md](docs/development.md) for building, testing, how the project is laid out,
and how releases are made.
