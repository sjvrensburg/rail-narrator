#!/usr/bin/env bash
set -euo pipefail

# Downloads the word aligner's files (ADR-0018): the alignment heads of Cohere Transcribe 2 Nano as
# tools/cohere-aligner-model.py makes them, hosted on Hugging Face so that a release build, and
# anyone running from the source code, needs neither Python nor the 260 MB the recipe starts from.
# 231 MB, Apache-2.0. Each file is checked against its SHA-256; a file already there and whole is
# not fetched again, so a directory made by the recipe is verified and given only the licence text,
# which the recipe does not write.
#
# Usage: tools/fetch-word-aligner.sh [directory]
#   default directory: ${XDG_DATA_HOME:-~/.local/share}/rail-narrator/models/cohere-aligner; on
#   Windows (run it from Git Bash) %LOCALAPPDATA%\rail-narrator\models\cohere-aligner.
#   HF_ENDPOINT names a mirror of huggingface.co; the digests are the check either way.
#
# A release carries these files beside the application (packaging/common.sh), where the
# application looks when the models directory has none. Change the recipe's output (its RECIPE)
# and the files here change with it: upload them, then set the revision and the digests below.

repo="stefanj0/rail-narrator-word-aligner"
rev="b0c68897659c095279c2b82cb358502dcee2cd86"
hf="${HF_ENDPOINT:-https://huggingface.co}"

if [[ -n "${LOCALAPPDATA:-}" && -z "${XDG_DATA_HOME:-}" ]] && command -v cygpath >/dev/null; then
    data="$(cygpath -u "$LOCALAPPDATA")"
else
    data="${XDG_DATA_HOME:-$HOME/.local/share}"
fi
dir="${1:-$data/rail-narrator/models/cohere-aligner}"

command -v curl >/dev/null || { echo "This needs curl." >&2; exit 1; }
command -v sha256sum >/dev/null || { echo "This needs sha256sum." >&2; exit 1; }
mkdir -p "$dir"

fetch() {   # file, sha256
    local to="$dir/$1"
    if [[ -f "$to" ]] && echo "$2  $to" | sha256sum -c --quiet 2>/dev/null; then return; fi
    curl -fsSL --retry 3 -o "$to.part" "$hf/$repo/resolve/$rev/$1"
    echo "$2  $to.part" | sha256sum -c --quiet || { echo "Checksum mismatch for $1" >&2; rm -f "$to.part"; exit 1; }
    mv "$to.part" "$to"
}

# aligner.json last: the application takes the directory for installed once it is there, and it
# names the digests of the five files before it.
echo "Fetching the word alignment model (231 MB) into $dir…"
fetch encoder.onnx.data 18c463c065b07c89b6b1e6dba85d462c12889563170f9c44427274282df7ab43
fetch encoder.onnx      0f8f8060caca437e614697b807a11bb20ec80bb046bba64dee28ed0259a6d382
fetch heads.onnx        27eb430ebbfca3a8e1928d410311ec1ef62ba499ecafcf9bd48917e8eaaf9582
fetch tokenizer.json    f8cc0473d6eddf38289a2084c3a12bbf211911ff95819fe5f3ee43c113bb1587
fetch frontend.f32      9146ac7cbdcc9daa9d28e4ef7ee9959b44a6990a30e8af2698ead4ab49176f9f
fetch NOTICE.md         38501d5f93033182f69dbf28189a073649a0fca41e8ca48d60f9e1d3d2e60d7b
fetch LICENSE           cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30
fetch aligner.json      325b1348b3b5bc5b6a6fbebb84cccee0d73be92c6e5aea020045fed1d5a527e1
echo "The word alignment model is in $dir."
