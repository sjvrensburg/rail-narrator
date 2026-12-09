#!/bin/bash
# Lets a build from source speak in a take: copies Phonon's C library out of the installed AppImage
# (a release carries it; a source build has none) into tools/demo/phonon/, which is not tracked.
# The model and voices are the ones the AppImage's reader already has, read in place:
# ~/.local/share/rail-narrator/phonon/phonon-31m-en (override with PHONON_MODEL_DIR).
# Nothing outside the repository is written.
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
APPIMAGE=${RAIL_NARRATOR_APPIMAGE:-$HOME/.local/bin/rail-narrator-x86_64.AppImage}
MODEL=${PHONON_MODEL_DIR:-$HOME/.local/share/rail-narrator/phonon/phonon-31m-en}
[ -f "$MODEL/model.q8.gguf" ] || { echo "no Phonon model in $MODEL" >&2; exit 1; }
WORK=$(mktemp -d "$HERE/.extract-XXXXXX"); trap 'rm -rf "$WORK"' EXIT
( cd "$WORK" && "$APPIMAGE" --appimage-extract 'usr/lib/rail-narrator/libptts_ffi.so' >/dev/null )
mkdir -p "$HERE/phonon"
cp "$WORK/squashfs-root/usr/lib/rail-narrator/libptts_ffi.so" "$HERE/phonon/libptts_ffi.so"
echo "library: $HERE/phonon/libptts_ffi.so"
echo "model:   $MODEL"
