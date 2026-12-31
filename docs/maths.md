# Reading maths

Rail Narrator reads ordinary text with nothing more than a voice. Maths needs a choice from you,
because a speech engine cannot read notation. This page says what the choices are, what each one
downloads, what it sends off your computer and what it costs.

Make the choice in the set-up window (*Help* ▸ *Set up Rail Narrator…*) or in *Settings* ▸
*Maths*. A change made in Settings applies after a restart.

## The choices at a glance

Maths appears in two places: as **an equation on a line of its own**, and **inside a sentence**.

| What you set up | An equation on its own line | Maths inside a sentence | Download | Sent off your computer | Cost |
|---|---|---|---|---|---|
| Nothing | announced, not read | read as printed | none | nothing | free |
| The formula model | read as notation: "x sub t equals…" | read as printed | 594 MB, once | nothing | free |
| Claude (the default: it needs only a key) | said in plain words | said in plain words | none | each passage with maths | paid by use |
| OpenAI | said in plain words | said in plain words | none | each passage with maths | paid by use |
| A language model on your own computer | said in plain words | said in plain words | the model is yours to install | nothing | free |

Claude is chosen from the start: give it an API key and maths is read in plain words. Until a key
is given, at the first passage with maths a message says that Claude needs one, and maths is
read as in the first two rows. To use none, choose *None* as the service.

The formula model and a language model work together: with both, the language model is given
the formula model's reading alongside the picture of the equation, and an equation the language
model will not answer is still read as notation.

## Nothing set up

A sentence with maths in it is read as it is printed, which is often good enough for a symbol or
two. An equation on its own line is announced ("This equation could not be read reliably") and
passed over. Nothing is downloaded and nothing leaves your computer.

## The formula model

A model that reads the picture of an equation and writes it out, which Rail Narrator then speaks
symbol by symbol. You hear the notation, not what it means.

- **Get it:** tick it in the set-up window, or choose *Models and endpoints* ▸ *Download formula
  model*. It is 594 MB, downloaded once.
- **It runs on your computer**, on the processor, in about a second for each equation.
- **It reads only equations on a line of their own.** Maths inside a sentence is still read as
  printed.
- **It is checked against the page.** Where its reading disagrees with the page's own text (a
  Greek letter, a number), the equation is announced as not read reliably rather than read
  wrongly.

## A language model

A language model says what the maths means, in plain words, for equations and for maths inside
sentences. It is written for someone listening with the page at hand rather than someone who must
picture every symbol: a symbol is called by its name in the paper ("the smoothed estimate") or by
its letter ("x tilde"), without its indices, and a long equation is said by what it does ("a
weighted sum of the past squared shocks"), in no more time than reading it out would take. A
short expression may still be read as it is printed, "y equals x beta plus u". It is asked while
you listen, a few passages ahead of the voice, and each answer is kept, so a passage is asked only
once; the exact notation is on the page, highlighted as it is read.

Set it up in *Settings* ▸ *Maths* ▸ *Language model*, or in the set-up window. **Test** asks the
service for its list of models with the values you typed; it costs nothing.

### Claude

| Field | What to give |
|---|---|
| Service | Claude (Anthropic) |
| Address | leave empty |
| Model | leave empty for `claude-opus-5-5`, or name another Claude model |
| API key | a key from your Anthropic account: choose *Stored in the settings file* and paste it |

Make the key in Anthropic's console, <https://platform.claude.com/settings/keys> (the link under
the key in Settings opens it). A key in the `ANTHROPIC_API_KEY` environment variable, or a sign-in
with `ant auth login`, is found without being entered.

### OpenAI

| Field | What to give |
|---|---|
| Service | OpenAI |
| Address | leave empty |
| Model | leave empty for `gpt-6.2-sol`, or name another (press **Test**, then choose from the list) |
| API key | a key from your OpenAI account: choose *Stored in the settings file* and paste it |

Make the key at <https://platform.openai.com/api-keys>. A key in the `OPENAI_API_KEY` environment
variable is found without being entered.

### What sending to Claude or OpenAI means

- **What is sent:** each passage with maths goes to the company you chose, as a picture of that
  part of the page with the text around it, and the formula model's reading when that is
  installed. Passages without maths are not sent.
- **What it costs:** you pay for what you use, through your account with them. See *What has been
  measured* below for one paper's bill with Claude.
- **The key** is stored in the settings file, which only you can read. To keep it out of the
  file, name an environment variable instead. A variable set in `~/.bashrc` is not seen when
  Rail Narrator is started from the desktop menu; set it in `~/.profile`, or store the key.
- **To send no pictures:** install the formula model and set *Settings* ▸ *Maths* ▸ *Give the
  language model* to *The formula model's LaTeX only*. Maths inside a sentence is then
  interpreted from its text alone.

### On your own computer

Any server that speaks the OpenAI chat API: llama.cpp's `llama-server`, Ollama, LM Studio. Choose
*Another OpenAI-compatible server* as the service and give its address (ending in `/v1`, for
example `http://127.0.0.1:8080/v1`) and the model's name; a server on your own computer needs no
key. A model that accepts images works best, because it is shown the equation as printed. Nothing
leaves your computer and there is nothing to pay.

## Paying once: a saved narration

*File* ▸ *Save narration with document…* interprets and speaks the whole document once and keeps
the result beside the PDF. From then on it plays with no language model and no speech engine, so
a document read with Claude is paid for once.

## When something is wrong

- **The service cannot be asked** (a refused key, a used-up quota, a server that is not running):
  a message at the bottom left of the page says so once, with a button to *Settings* ▸ *Maths*, and equations fall back to
  the formula model's reading or to an announcement until it is put right.
- **A reading is wrong:** open the sidebar (F6) ▸ *Maths review* to correct the words, or choose
  *Maths* ▸ *Regenerate narration* to ask the model again.
- **A sentence is treated as maths, or maths as a sentence:** *Maths* ▸ *Mark this passage as
  maths* or *Restore this passage as prose*, then reload the document.

## What has been measured

On one 27-page statistics paper with 208 maths passages:

| | Interpreted | Time for the maths | Cost |
|---|---|---|---|
| Claude Opus 5.5 | 206 of 208 | 9 minutes | about US$2.84 |
| A 35-billion-parameter model on the same computer | 186 of 208 | 34 minutes | none |

The passages not interpreted were read as notation (one, with the local model, as printed).
Other papers, other models and later prices will differ: this is one paper, and Claude's
readings were checked by reading eight of them beside the page, not by listening. The detail is in [status.md](status.md), items 117 and 122.
