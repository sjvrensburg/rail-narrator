# Shared by build-release.sh and build-windows.sh: the files every release carries besides the
# application. Sourced, not run. Needs ROOT and the staging directory as $1.

# The licence, the third-party notices, the licence texts that come with bundled components, and
# install-phonon.sh: tools/setup-phonon.sh in its model-only mode, since a release already carries
# Phonon's runtime beside the application.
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
  sed -e 's/^model_only="\${PHONON_MODEL_ONLY:-}"$/model_only="${PHONON_MODEL_ONLY:-1}"   # a release carries the runtime/' \
      "$ROOT/tools/setup-phonon.sh" > "$stage/install-phonon.sh"
  grep -q 'PHONON_MODEL_ONLY:-1' "$stage/install-phonon.sh" || { echo "install-phonon.sh: the model-only default was not set." >&2; return 1; }
  chmod 0755 "$stage/install-phonon.sh"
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
