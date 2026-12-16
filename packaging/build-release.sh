#!/usr/bin/env bash
# Builds a reproducible Linux release archive for Rail Narrator.
#
# The archive is self-contained: it does not depend on the target machine's .NET
# runtime, and it carries what reading aloud needs (Phonon's model and voices, the
# layout model, the word aligner: add_bundled_models in packaging/common.sh, with
# WITH_MODELS and ALIGNER_DIR). The formula model is not included: it is 594 MB
# and downloaded on explicit user approval at runtime (see docs/model-manifest.json).
set -euo pipefail

cd "$(dirname "$0")/.."
ROOT="$PWD"
. "$ROOT/packaging/common.sh"

CONFIG="${CONFIG:-Release}"
RID="${RID:-linux-x64}"
SELF_CONTAINED="${SELF_CONTAINED:-true}"
OUT="${OUT:-$ROOT/dist}"
VERSION="$(grep -m1 '<VersionPrefix>' Directory.Build.props | sed -E 's#.*<VersionPrefix>(.*)</VersionPrefix>.*#\1#')"
NAME="rail-narrator-${VERSION}-${RID}"

echo "==> Rail Narrator ${VERSION} (${RID}, self-contained=${SELF_CONTAINED})"

# A clean publish: stale native assets from a previous RID are the usual cause of
# "works here, segfaults there".
rm -rf "$ROOT/src/RailNarrator.App/obj" "$ROOT/src/RailNarrator.App/bin"
dotnet publish "$ROOT/src/RailNarrator.App/RailNarrator.App.csproj" \
  -c "$CONFIG" -r "$RID" --self-contained "$SELF_CONTAINED" \
  -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false \
  -o "$OUT/$NAME/usr/lib/rail-narrator"

# Phonon's runtime (ADR-0009): Gradium's C library, built from a pinned commit by the same script
# a developer uses, and shipped beside the application, which looks for it there first. It is
# code, MIT OR Apache-2.0. Without cargo the archive goes out without it and cannot speak until
# tools/setup-phonon.sh has built it on the reader's machine.
if [[ "${WITH_PHONON:-auto}" != "no" ]] && command -v cargo >/dev/null; then
  PHONON_STAGE="$(mktemp -d)"
  PHONON_RUNTIME_ONLY=1 "$ROOT/tools/setup-phonon.sh" "$PHONON_STAGE"
  cp "$PHONON_STAGE/libptts_ffi.so" "$OUT/$NAME/usr/lib/rail-narrator/libptts_ffi.so"
  rm -rf "$PHONON_STAGE"
elif [[ "${WITH_PHONON:-auto}" == "yes" ]]; then
  echo "WITH_PHONON=yes needs a Rust toolchain (cargo)." >&2; exit 1
else
  echo "==> No cargo: the archive leaves out Phonon's runtime (tools/setup-phonon.sh builds it)."
fi

add_bundled_models "$OUT/$NAME/usr/lib/rail-narrator"

# Layout follows the Filesystem Hierarchy Standard so it can be staged into a
# prefix, and the launcher resolves its own directory so relocation works.
mkdir -p "$OUT/$NAME/usr/bin" "$OUT/$NAME/usr/share/applications"
cp "$ROOT/packaging/rail-narrator" "$OUT/$NAME/usr/bin/rail-narrator"
chmod 0755 "$OUT/$NAME/usr/bin/rail-narrator"
# The real binary sits next to its native dependencies; the launcher execs it.
ln -sf ../lib/rail-narrator/rail-narrator "$OUT/$NAME/usr/bin/rail-narrator-bin"
sed -i 's#exec "$bin/rail-narrator" "$@"#exec "$bin/../lib/rail-narrator/rail-narrator" "$@"#' \
  "$OUT/$NAME/usr/bin/rail-narrator"
cp "$ROOT/packaging/rail-narrator.desktop" "$OUT/$NAME/usr/share/applications/rail-narrator.desktop"
# The launcher's icon (the .desktop file names it "rail-narrator").
mkdir -p "$OUT/$NAME/usr/share/icons/hicolor/256x256/apps" "$OUT/$NAME/usr/share/icons/hicolor/scalable/apps"
cp "$ROOT/packaging/rail-narrator.png" "$OUT/$NAME/usr/share/icons/hicolor/256x256/apps/rail-narrator.png"
cp "$ROOT/packaging/rail-narrator.svg" "$OUT/$NAME/usr/share/icons/hicolor/scalable/apps/rail-narrator.svg"

cat > "$OUT/$NAME/NATIVE-DEPENDENCIES.txt" <<'TXT'
Native libraries Rail Narrator needs at runtime, beyond what the archive bundles.

Required
  libportaudio.so.2   Audio output. Fedora: portaudio. Debian/Ubuntu: libportaudio2.
  libSkiaSharp        Bundled by SkiaSharp.NativeAssets.Linux in the archive.
  libPDFium           Bundled by RailReader.Core.Pdfium in the archive.

Bundled models (Apache-2.0, licenses/Apache-2.0.txt, but for Phonon's speech model)
  Phonon              phonon-6.8m-en/, Gradium's speech model and 25 British and American
                      voices, 22 MB. The model is CC BY-NC 4.0 (licenses/CC-BY-NC-4.0.txt):
                      it may not be used commercially. The voices are Apache-2.0. Its
                      runtime, libptts_ffi.so (MIT OR Apache-2.0), is beside it. Speech
                      engine "phonon"; ADR-0009.
  Layout model        layout/, PP-DocLayoutV4 (INT8), 63 MB: headings, figures, tables,
                      equations and references, so the reading skips what it should.
  Word alignment      cohere-aligner/, 231 MB: the alignment heads of Cohere Transcribe 2
                      Nano (NOTICE.md beside them), which time each word of any voice for
                      word-by-word highlighting.

Required for scanned documents
  PP-OCRv5 models     Bundled by RailReader.Core.Ocr.RapidOcr beside the application.

Optional: layout analysis on the GPU (setting LayoutAcceleration, default Auto)
  libvulkan.so.1      Vulkan loader plus a GPU driver. Fedora: vulkan-loader.
                      Debian/Ubuntu: libvulkan1. The WebGPU plugin
                      (libonnxruntime_providers_webgpu.so) is bundled. Without a
                      usable GPU the layout model runs on the CPU and the app says why.

Downloaded on explicit user approval (never fetched implicitly)
  Formula model       PP-FormulaNet_plus-M, 594 MB, Apache-2.0: display equations to LaTeX.
                      Models and endpoints > Download formula model, in the app.
  Layout model, FP32  164 MB, for a GPU. Models and endpoints, in the app.
  ZONOS3-Mini GGUFs   ~2.9 GB total, Apache-2.0 weights / MIT runtime. Only if the
                      ZONOS3 provider is selected; a sidecar built from source.

Optional
  A local OpenAI-compatible text endpoint, for natural maths narration.
  A local OpenAI-compatible vision endpoint, for equation transcription.
TXT

cat > "$OUT/$NAME/README.txt" <<TXT
Rail Narrator ${VERSION}

Run:  usr/bin/rail-narrator [file.pdf]

Install into a prefix, e.g.:
  cp -r usr /usr/local        # or \$HOME/.local

It reads aloud as it is: the voice, the layout model and the word aligner are included.
For maths read for meaning, choose a language model in Settings > Maths.

Licence: LICENSE (MIT); bundled components: THIRD-PARTY-NOTICES.txt.

A PDF passed on the command line is opened but never read aloud automatically.
TXT

add_release_files "$OUT/$NAME"
normalise_modes "$OUT/$NAME"

# COMPRESS=gz for a .tar.gz, which every Linux can open; the default is zstd when it is there.
ARCHIVE="$OUT/${NAME}.tar.zst"
if [[ "${COMPRESS:-}" == "gz" ]]; then
  ARCHIVE="$OUT/${NAME}.tar.gz"
  tar -C "$OUT" -czf "$ARCHIVE" "$NAME"
elif command -v zstd >/dev/null 2>&1; then
  tar -C "$OUT" --zstd -cf "$ARCHIVE" "$NAME"
else
  ARCHIVE="$OUT/${NAME}.tar.gz"
  tar -C "$OUT" -czf "$ARCHIVE" "$NAME"
fi

echo "==> $ARCHIVE ($(du -h "$ARCHIVE" | cut -f1))"
echo "==> staging dir: $OUT/$NAME"
