#!/bin/bash
# Lets a build from source do what a release does in a take: copies what a release carries beside the
# application (Phonon's C library, the layout model, the word aligner's files) out of the installed
# AppImage into tools/demo/models/, which is not tracked. A take links them into its own profile.
# Phonon's model and voices, and the formula model, are read in place from the AppImage reader's
# profile (~/.local/share/rail-narrator, override with RAIL_NARRATOR_DATA). Nothing outside the
# repository is written.
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
APPIMAGE=${RAIL_NARRATOR_APPIMAGE:-$HOME/.local/bin/rail-narrator-x86_64.AppImage}
DATA=${RAIL_NARRATOR_DATA:-$HOME/.local/share/rail-narrator}
[ -f "$DATA/phonon/phonon-6.8m-en/model.q8.gguf" ] || { echo "no Phonon model in $DATA/phonon/phonon-6.8m-en" >&2; exit 1; }
WORK=$(mktemp -d "$HERE/.extract-XXXXXX"); trap 'rm -rf "$WORK"' EXIT
( cd "$WORK"
  for part in libptts_ffi.so 'layout/*' 'cohere-aligner/*'; do
    "$APPIMAGE" --appimage-extract "usr/lib/rail-narrator/$part" >/dev/null
  done )
SRC=$WORK/squashfs-root/usr/lib/rail-narrator
rm -rf "$HERE/models"; mkdir -p "$HERE/models"
cp "$SRC/libptts_ffi.so" "$HERE/models/"
cp -r "$SRC/layout" "$SRC/cohere-aligner" "$HERE/models/"
du -sh "$HERE/models"/* | sed "s|$HERE/||"
