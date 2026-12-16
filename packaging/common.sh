# Shared by build-release.sh and build-windows.sh: the files every release carries besides the
# application. Sourced, not run. Needs ROOT; each function takes the directory it adds to.

# The licence, the third-party notices, and the licence texts that come with bundled components
# and bundled models.
add_release_files() {
  local stage="$1"
  cp "$ROOT/LICENSE" "$stage/LICENSE"
  cp "$ROOT/packaging/THIRD-PARTY-NOTICES.txt" "$stage/THIRD-PARTY-NOTICES.txt"
  mkdir -p "$stage/licenses"
  local packages version
  packages="$(dotnet nuget locals global-packages --list | sed -E 's/^global-packages: *//' | tr -d '\r')"
  # Git Bash on Windows: the path is C:\Users\…, which globbing below cannot walk.
  if command -v cygpath >/dev/null; then packages="$(cygpath -u "$packages")"; fi
  packages="${packages%/}"
  version="$(grep -m1 'Include="Microsoft.ML.OnnxRuntime"' "$ROOT/Directory.Packages.props" | sed -E 's/.*Version="([^"]+)".*/\1/')"
  cp "$packages/microsoft.ml.onnxruntime/$version/ThirdPartyNotices.txt" "$stage/licenses/onnxruntime-third-party-notices.txt"
  local webgpu
  webgpu="$(ls -d "$packages"/microsoft.ml.onnxruntime.ep.webgpu/*/ | sort -V | tail -1)"
  cp "$webgpu/ThirdPartyNotices.txt" "$stage/licenses/onnxruntime-webgpu-third-party-notices.txt"
  cp "$ROOT/packaging/licenses/Apache-2.0.txt" "$stage/licenses/Apache-2.0.txt"
  cp "$ROOT/packaging/licenses/CC-BY-NC-4.0.txt" "$stage/licenses/CC-BY-NC-4.0.txt"
}

# What a release carries so that it reads aloud as installed, with nothing to download: the
# voice, the layout model and the word aligner, each in a folder beside the application, where
# the application looks after the reader's own directories. All are data that only this
# application reads, each file checked by SHA-256 by the script a developer uses. All are
# Apache-2.0 but Phonon's model, which is CC BY-NC 4.0 (no commercial use) and gated on Hugging
# Face: the build needs HF_TOKEN, a token of an account that has accepted the model's terms.
#   phonon-6.8m-en/  Phonon's model and its 25 voices, 22 MB (tools/setup-phonon.sh; ADR-0009)
#   layout/          PP-DocLayoutV4 with INT8 convolutions, 63 MB (tools/fetch-layout-model.sh; ADR-0020)
#   cohere-aligner/  the word aligner, 231 MB (tools/fetch-word-aligner.sh; ADR-0018)
# Phonon's runtime is code and is built by the package build itself. The formula model (594 MB)
# and anything a reader's own server runs are not carried.
#   WITH_MODELS=yes|no  require / skip them (default: fetch them when curl is available)
#   ALIGNER_DIR=path    start the word aligner's folder from a copy already made; it is verified
add_bundled_models() {
  local app="$1"
  if [[ "${WITH_MODELS:-auto}" == "no" ]]; then
    echo "==> WITH_MODELS=no: this package has no voice, layout model or word aligner; each is downloaded or made by the reader."
    return 0
  fi
  if ! command -v curl >/dev/null; then
    if [[ "${WITH_MODELS:-auto}" == "yes" ]]; then echo "WITH_MODELS=yes needs curl." >&2; return 1; fi
    echo "==> No curl: this package has no voice, layout model or word aligner."
    return 0
  fi
  # The script puts the model in phonon-6.8m-en/ under the directory it is given, and nothing else there.
  PHONON_MODEL_ONLY=1 "$ROOT/tools/setup-phonon.sh" "$app" >/dev/null
  [[ -f "$app/phonon-6.8m-en/voices.tsv" ]] || { echo "Phonon's model was not fetched into $app/phonon-6.8m-en." >&2; return 1; }
  "$ROOT/tools/fetch-layout-model.sh" "$app/layout"
  mkdir -p "$app/cohere-aligner"
  if [[ -n "${ALIGNER_DIR:-}" ]]; then cp "$ALIGNER_DIR"/* "$app/cohere-aligner/"; fi
  "$ROOT/tools/fetch-word-aligner.sh" "$app/cohere-aligner"
}

# Every file readable by everyone, and executable only if it is a program: an ELF that is not a
# shared library, or a script. dotnet publish copies files from the NuGet cache as they are there,
# 0744 on the release machine, so the archive held 322 libraries, voices and licence texts
# executable by their owner alone, which appimagetool warns of ("Problem n/322") and may one day
# refuse. A shared library needs only to be readable to be loaded.
normalise_modes() {
  local dir="$1" f magic
  find "$dir" -type d -exec chmod 0755 {} +
  while IFS= read -r -d '' f; do
    magic="$(head -c 4 "$f" | od -An -c | tr -d ' \n')"
    case "$f" in
      *.so|*.so.*) chmod 0644 "$f" ;;
      *) if [[ "$magic" == "177ELF" || "$magic" == "#!"* ]]; then chmod 0755 "$f"; else chmod 0644 "$f"; fi ;;
    esac
  done < <(find "$dir" -type f -print0)
}
