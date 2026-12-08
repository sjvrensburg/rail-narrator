#!/usr/bin/env bash
set -euo pipefail

# Downloads the layout model a release carries (ADR-0008): Docling Heron with an INT8 backbone,
# for the CPU. 69 MB, Apache-2.0. It is the file Models and endpoints ▸ Download layout model
# fetches (ModelManifest.LayoutHeronInt8; LayoutBundleTests holds the two together), checked
# against the same SHA-256. A file already there and whole is not fetched again.
#
# Usage: tools/fetch-layout-model.sh [directory]
#   default directory: ${XDG_DATA_HOME:-~/.local/share}/rail-narrator/models; on Windows (run it
#   from Git Bash) %LOCALAPPDATA%\rail-narrator\models.
#   HF_ENDPOINT names a mirror of huggingface.co; the digest is the check either way.
#
# A release carries the file in layout/ beside the application (packaging/common.sh), where the
# application looks after the reader's own models directories.

file="docling-layout-heron-int8.onnx"
url_path="stefanj0/docling-layout-heron-int8-onnx/resolve/main/docling-layout-heron-int8.onnx"
sha256="087ed4fa1ae3ee03003d8f02f8e5c4d1497cb45e4122e62dfa531acbbe841364"
hf="${HF_ENDPOINT:-https://huggingface.co}"

if [[ -n "${LOCALAPPDATA:-}" && -z "${XDG_DATA_HOME:-}" ]] && command -v cygpath >/dev/null; then
    data="$(cygpath -u "$LOCALAPPDATA")"
else
    data="${XDG_DATA_HOME:-$HOME/.local/share}"
fi
dir="${1:-$data/rail-narrator/models}"

command -v curl >/dev/null || { echo "This needs curl." >&2; exit 1; }
command -v sha256sum >/dev/null || { echo "This needs sha256sum." >&2; exit 1; }
mkdir -p "$dir"

to="$dir/$file"
if [[ -f "$to" ]] && echo "$sha256  $to" | sha256sum -c --quiet 2>/dev/null; then
    echo "The layout model is in $dir."
    exit 0
fi
echo "Fetching the layout model (69 MB) into $dir…"
curl -fsSL --retry 3 -o "$to.part" "$hf/$url_path"
echo "$sha256  $to.part" | sha256sum -c --quiet || { echo "Checksum mismatch for $file" >&2; rm -f "$to.part"; exit 1; }
mv "$to.part" "$to"
echo "The layout model is in $dir."
