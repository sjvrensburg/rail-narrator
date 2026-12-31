# Using the higher-quality voice model

Rail Narrator comes with Gradium's **phonon-6.8m-en**, a small speech model that answers quickly even
on a busy computer. Gradium's larger **phonon-31m-en** is the higher-quality of the two, and Rail
Narrator can use it instead, with the same 25 voices.

| | phonon-6.8m-en | phonon-31m-en |
|---|---|---|
| Comes with Rail Narrator | yes | no, you download it |
| Size of the model | 15 MB | 65 MB |
| Work for the processor | less | about two and a half times as much |
| Licence | CC BY-NC 4.0: not for commercial use | Apache 2.0: commercial use allowed |

The difference is small on ordinary prose: over 25 passages of a paper, the maintainer could barely
tell them apart. On a slow or busy computer the larger model may keep you waiting after a click.

It runs on your computer, as the one that comes with Rail Narrator does.

## In Settings (versions after 0.1.27)

In *Settings* ▸ *Speech*, set *Voice model* to *Larger: higher quality* and press *Download* (71 MB with
its voices, from Hugging Face; no account is needed). Restart when it is done. To go back, choose
*Small*: nothing is downloaded or removed, and speech already made with either model is kept.

Your voice stays the one you chose, and voices you added are kept. Each passage is spoken afresh the
first time, because it is another model's speech. A narration saved with a document plays as it was
recorded; save it again to hear it in the new model.

If you already have the larger model, from the steps below or from Rail Narrator 0.1.23 or earlier,
there is nothing to download.

## By hand (0.1.24 to 0.1.27)

These versions have no such setting. You make a folder for the larger model and name it in the settings
file. If you used Rail Narrator 0.1.23 or earlier and downloaded the Phonon speech model from its menu,
you may have the folder already (`phonon-31m-en`, where step 1 puts it). Then only step 2 is left.

### 1. Make the folder

#### Linux

These commands make `~/.local/share/rail-narrator/phonon/phonon-31m-en` and download the model's four
files into it (65 MB, from Hugging Face; no account is needed):

```bash
model=~/.local/share/rail-narrator/phonon/phonon-31m-en
mkdir -p "$model"
for file in config.json tokenizer.json model.q8.gguf default-voice.safetensors; do
  curl -fL -o "$model/$file" "https://huggingface.co/gradium/phonon-31m-en/resolve/92741c5b07d085ff840e26fea8ce43110b87852f/$file"
done
```

Then copy the voices from the copy of Rail Narrator you have. From the AppImage, in the folder that
holds it (this unpacks its voices into `squashfs-root` and does not start the application):

```bash
./rail-narrator-x86_64.AppImage --appimage-extract 'usr/lib/rail-narrator/phonon-6.8m-en/*'
cp -r squashfs-root/usr/lib/rail-narrator/phonon-6.8m-en/voices* "$model/"
```

From the archive, in the folder you unpacked:

```bash
cp -r usr/lib/rail-narrator/phonon-6.8m-en/voices* "$model/"
```

#### Windows

1. In File Explorer's address bar, open `%LOCALAPPDATA%\rail-narrator`. Make a folder `phonon` in it,
   and in that a folder `phonon-31m-en`.
2. From [the model's page](https://huggingface.co/gradium/phonon-31m-en/tree/92741c5b07d085ff840e26fea8ce43110b87852f),
   download `config.json`, `tokenizer.json`, `model.q8.gguf` and `default-voice.safetensors` into it.
3. From the folder Rail Narrator is in (`%LOCALAPPDATA%\Programs\Rail Narrator` if you installed it),
   open `phonon-6.8m-en` and copy the folder `voices` and the file `voices.tsv` into it.

Do not put the new folder inside Rail Narrator's own: an update replaces what is there.

The folder now holds the four files, `voices.tsv` and `voices`.

### 2. Name it in the settings file

Close Rail Narrator and open its settings file in a text editor:
`~/.config/rail-narrator/settings.json` on Linux, `%APPDATA%\rail-narrator\settings.json` on Windows.
Find the line with `PhononModelDirectory` and give it the folder's full path, keeping the comma at the
end of the line. `~` and `%LOCALAPPDATA%` are not understood here, and on Windows the path is written
with `/`:

```json
  "PhononModelDirectory": "/home/you/.local/share/rail-narrator/phonon/phonon-31m-en",
```

```json
  "PhononModelDirectory": "C:/Users/you/AppData/Local/rail-narrator/phonon/phonon-31m-en",
```

Start Rail Narrator again. In these versions *Settings* ▸ *Speech* still describes the model that comes with Rail Narrator, whichever is in use. If
Rail Narrator says that no voice is installed, the path or the folder's contents are not right: check
them against step 1 rather than downloading from the menu, which would put the smaller model's files in
that folder.

### Going back

Close Rail Narrator, set the line to `"PhononModelDirectory": null,` and start it again.
