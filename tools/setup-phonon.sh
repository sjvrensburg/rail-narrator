#!/usr/bin/env bash
set -euo pipefail

# Installs Phonon, Gradium's on-device speech model, as Rail Narrator's second speech engine. See
# ADR-0009.
#
# Only this explicit command builds or downloads anything; the application never does. It
#   1. builds Gradium's C library (libptts_ffi.so) from xn-ptts at a pinned release commit, as
#      Gradium publishes it; this needs git and a Rust toolchain (cargo, edition 2024), and takes
#      about a minute;
#   2. downloads phonon-6.8m-en (CC BY-NC 4.0: no commercial use) at a pinned revision, and the 25
#      British and American English voices of Gradium's voice catalog (Apache 2.0), each verified
#      by its SHA-256. The model is gated on Hugging Face: accept its terms at
#      https://huggingface.co/gradium/phonon-6.8m-en with your account, and give this script a
#      token of that account in HF_TOKEN (or HUGGING_FACE_HUB_TOKEN). The token goes to
#      huggingface.co with the model's four files and nowhere else; the voices need none.
#
# Usage: tools/setup-phonon.sh [install-dir]
#   default install-dir: ${XDG_DATA_HOME:-~/.local/share}/rail-narrator/phonon; on Windows (run it
#   from Git Bash) %LOCALAPPDATA%\rail-narrator\phonon, where the application looks.
#   PHONON_RUNTIME_ONLY=1 builds the library and stops (packaging/build-release.sh uses it).
#   PHONON_MODEL_ONLY=1 skips the library and downloads the model and voices only, which needs
#   neither git nor cargo: the package builds use it to put phonon-6.8m-en/ beside the application
#   (packaging/common.sh), so a release carries the model and its voices as well as the library.
#   On Windows the library is ptts_ffi.dll, built with the Rust toolchain's default (MSVC) target.

case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*) windows=1; lib="ptts_ffi.dll" ;;
    *) windows=0; lib="libptts_ffi.so" ;;
esac
if [[ $windows == 1 && -z "${XDG_DATA_HOME:-}" ]]; then
    [[ -n "${LOCALAPPDATA:-}" ]] || { echo "LOCALAPPDATA is not set." >&2; exit 1; }
    default_dir="$(cygpath -u "$LOCALAPPDATA")/rail-narrator/phonon"
else
    default_dir="${XDG_DATA_HOME:-$HOME/.local/share}/rail-narrator/phonon"
fi
dir="${1:-$default_dir}"
model="$dir/phonon-6.8m-en"
runtime_tag="v0.9.0"
runtime_commit="cdb528cd7569514fbd77830bce31f6fe2233bb68"
model_rev="eaeeb489e98d5e6f22cff7cfd5c6d47ca3589b7f"
voices_rev="da6c9ec0d47be8df5c87c730a3aa97187f3229c3"
hf="https://huggingface.co"

model_only="${PHONON_MODEL_ONLY:-}"
if [[ "$model_only" != 1 ]]; then
    command -v git >/dev/null || { echo "Needs git." >&2; exit 1; }
    command -v cargo >/dev/null || { echo "Needs a Rust toolchain (cargo): https://rustup.rs" >&2; exit 1; }
fi
command -v curl >/dev/null || { echo "Needs curl." >&2; exit 1; }
mkdir -p "$model/voices"

fetch() {   # url, destination, sha256, then any further arguments for curl
    if [[ -f "$2" ]] && echo "$3  $2" | sha256sum -c --quiet 2>/dev/null; then return; fi
    curl -fsSL "${@:4}" -o "$2.part" "$1"
    echo "$3  $2.part" | sha256sum -c --quiet || { echo "Checksum mismatch for $1" >&2; rm -f "$2.part"; exit 1; }
    mv "$2.part" "$2"
}

# ---- the runtime -------------------------------------------------------------------------------
# Built as Gradium publishes it: word timing is the word aligner's (ADR-0018), not the engine's.
# The library is rebuilt when the pinned commit changes, and once for a library built with the
# word-timing patch that earlier versions of this script applied.
if [[ "$model_only" != 1 ]]; then
runtime_id="$runtime_commit"
if [[ ! -f "$dir/$lib" || "$(cat "$dir/runtime-commit" 2>/dev/null)" != "$runtime_id" ]]; then
    build="$(mktemp -d)"
    trap 'rm -rf "$build"' EXIT
    echo "Building Gradium's runtime $runtime_tag (about a minute)…"
    git -c advice.detachedHead=false -c core.autocrlf=false clone -q --depth 1 --branch "$runtime_tag" https://github.com/gradium-ai/xn-ptts.git "$build/xn-ptts"
    [[ "$(git -C "$build/xn-ptts" rev-parse HEAD)" == "$runtime_commit" ]] || { echo "The $runtime_tag tag no longer points at $runtime_commit; refusing to build it." >&2; exit 1; }
    CARGO_TARGET_DIR="$build/target" cargo build -q --release --manifest-path "$build/xn-ptts/Cargo.toml" -p ptts-ffi
    cp "$build/target/release/$lib" "$dir/$lib.part"
    mv "$dir/$lib.part" "$dir/$lib"
    echo "$runtime_id" > "$dir/runtime-commit"
fi
fi

# The release build wants the library alone.
[[ "${PHONON_RUNTIME_ONLY:-}" == 1 ]] && exit 0

# ---- the model ---------------------------------------------------------------------------------
# Gated: each file is asked for with the account's token, which curl takes from its standard
# input so that it is in no command line, and does not send on to the host a download redirects to.
token="${HF_TOKEN:-${HUGGING_FACE_HUB_TOKEN:-}}"
gated() {   # file, sha256
    if [[ -f "$model/$1" ]] && echo "$2  $model/$1" | sha256sum -c --quiet 2>/dev/null; then return; fi
    [[ -n "$token" ]] || { echo "phonon-6.8m-en is gated: accept its terms at $hf/gradium/phonon-6.8m-en and set HF_TOKEN to a token of that account." >&2; exit 1; }
    printf 'header = "Authorization: Bearer %s"\n' "$token" | fetch "$hf/gradium/phonon-6.8m-en/resolve/$model_rev/$1" "$model/$1" "$2" --config - \
        || { echo "Could not fetch $1 of phonon-6.8m-en: has the token's account accepted the model's terms at $hf/gradium/phonon-6.8m-en?" >&2; exit 1; }
}
echo "Downloading phonon-6.8m-en (15 MB)…"
gated config.json 29bc9fd62463aca416dfbccb9401795b4e48aa132860d62454992930ac2b36b1
gated tokenizer.json 6f96d721c7f5c279af1cc91e986015b67d65b92048dd508d2a441c3b564f2f0f
gated model.q8.gguf 7cb8106a65d662086a93111cc144b01daee5d264626bb481aa788f699f370183
gated default-voice.safetensors 97c7f8c253413574406ab80dd23f49c3ebb2517163b00a9bf86b9c4cf43e7e23

# ---- the voices: name, catalog file, sha256, locale, gender ---------------------------------------
echo "Downloading 25 English voices (6 MB)…"
: > "$model/voices.tsv.part"
while read -r name file sha locale gender; do
    fetch "$hf/gradium/phonon-voices/resolve/$voices_rev/$file" "$model/voices/$name.safetensors" "$sha"
    printf '%s\t%s\t%s\n' "$name" "$locale" "$gender" >> "$model/voices.tsv.part"
done <<'VOICES'
Zoey voices/NbpkqMVS3CJeq2j8.safetensors 97c7f8c253413574406ab80dd23f49c3ebb2517163b00a9bf86b9c4cf43e7e23 en-us female
Juniper voices/NIWIOv5vTi5eRMj8.safetensors 444378eb06b7c492b86e8fc7d13e4db1a3c0cf3e68891a960bf6f0a41a13ef35 en-us female
Everly voices/vjFyp2BcCyTlUmYb.safetensors 958ea94da14f46dd48c7f64adac11ed2ad2aa45f7ccd165dfebab5272664402e en-us female
Harper voices/4SZHfMpw-p46Ywgs.safetensors 6b3da6e2d796a20c51af892c482bd6509fb88267a221aff83c870843dee2a123 en-us female
Hadley voices/bXwrkHhURL1VFJdG.safetensors a879938aa9a2df0a8220bdadef88137929f71e887bd91e7db205bd5fa11661d2 en-us female
Delia voices/nGzMHMPAWGaJFHOo.safetensors a0c3dcb91b2247eca56536be9ae8e8becc1c807b1136c5fe101552d6a155b24a en-us female
Easton voices/LMDIYE0Oa377Qh6Z.safetensors 45c582673cb20edb04ddcca2b5a8865ddfb0a82599efadb269021e87d20fbdd4 en-us male
Micah voices/40QrMVgAxFiUnP9f.safetensors 0de1098d1051686a138d068e83ff09deb5053328bc74ec9541a1fdb90bfc24da en-us male
Trevor voices/0zLApsZfVLLNaEGl.safetensors dc1341c8937af5534e6bbcc5c0fc5e7c10312229b59061228074f93683fe2261 en-us male
Russell voices/_6Aslh2DxfmnRLmP.safetensors beae9e4030efce0a935fcb0f807dc0784d598bcaa87ad4aacb047436b1eaa411 en-us male
Preston voices/qIxlZ7Ei8KvWlyQH.safetensors 6e04b84d3ae8751b22bca0a4f63936f9cb648f4f2182b2d0788071ea1c0b68a1 en-us male
Miles voices/d9XCyhjo4JhkHF1d.safetensors eab20e4f159b48cfbc01b1885804e24f681f80e7a64f909182763a4e3361bee8 en-us male
Maeve voices/6PWnV0Nq4wu7RVBT.safetensors 56494ee67d533ad227ff0dfd0b1c13ff5aa91f1ad6e596e66c2986ba3005e844 en-gb female
Freya voices/GgfEkEJtxZR7gnpy.safetensors eb3cd47418349e618408c16bea7153988b3ad04b41a6033039dd474a9a4dcd23 en-gb female
Pippa voices/uem82D50GRv2Dwma.safetensors d41a8f01d6e33450f1ce062d332914da10beee99e585dab531750706f187c48a en-gb female
Elodie-Rose voices/y9bQqIDnyxwqK01t.safetensors 21eade9d83b2e66b9364e1b6cd999a3a6704c000a71f27f34e05ace5cdfd58bb en-gb female
Imogen voices/gDT1nz7Ie36ZhL-C.safetensors 1980ab3c35fa98a25b5f3b5e643fd852e14ca8a12a4a26b06aaf1abf2a8c68b1 en-gb female
Lottie voices/m9MxpY6IUGXtWp76.safetensors a906ebf17e43fded12b3d6bd077abb2df33bc86eff51c1beeb82e5d416527db3 en-gb female
Alfie voices/X6NceqF285Gr04gb.safetensors 4de75497fff3030168e8aa6dca23ffeb332b1bc8c25d0bf3507ceadac953ae9c en-gb male
Hugh voices/YyKcxPG7iIgS3jsK.safetensors 3169d74b47a54d1eb15e4c243f56393abe9fe90c7e1c308ecf96ee67618b152a en-gb male
Edwin voices/zUCxzrOrugTSis03.safetensors ff1d0735b8b45710462b1d1f846da040f970c6eb62c7c2f36dbfb8e5bde74f1e en-gb male
Spencer voices/JOW0vchyswkQUMDS.safetensors cc9ac1107b0ffce282374a19beb7bfa95847724e6b7afbac991b4ae4277d5e6d en-gb male
Toby voices/dME3IWyZBvmh1n1q.safetensors 09ab315c7f4b72b4d71e66cb756184cedfb1f14d222d096e115bf95bfe7b29dc en-gb male
Teddy voices/Zn7g6NxLqXlJb7Qi.safetensors baea0ea9506f3237a5ebfc61afb7c72dbd189c5603b199ef42fbb00dbda379e0 en-gb male
Bryony voices/gfP44RlHwr2kEwk7.safetensors bcc207a73b7885e45b49ab633d3377a10158292e3a7cef9cd6764ad107f1cb9b en-gb female
VOICES
mv "$model/voices.tsv.part" "$model/voices.tsv"

printf 'Installed Phonon in %s.\nIn Rail Narrator choose Settings ▸ Speech ▸ Engine ▸ Phonon, and restart when asked.\n' "$dir"
