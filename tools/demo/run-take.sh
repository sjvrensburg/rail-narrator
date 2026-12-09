#!/bin/bash
# Records one demo take of Rail Narrator with OpenScreen, in a private X11 session.
#
#   tools/demo/run-take.sh tools/demo/scripts/reading.sh path/to/document.pdf [--shot-only]
#
# A take is a folder tools/demo/out/<script>-<time>/ holding: the OpenScreen recording (video,
# system audio, cursor.json, project), input.jsonl (every pointer move, click, key, wheel and
# named step, in seconds from the recording's start), follow.log (the reader's own camera and
# frame log) and manifest.json. Nothing outside the repository is written, and the reader's
# and OpenScreen's own profiles are never used.
#
# Needs: Xvfb, openbox, xdotool, ImageMagick (import), bc, PipeWire (pactl), OpenScreen
# (/opt/Openscreen/openscreen or OPENSCREEN), the AppImage (RAIL_NARRATOR, default
# ~/.local/bin/rail-narrator-x86_64.AppImage).
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
SCRIPT=$(realpath "$1"); PDF=$(realpath "$2"); MODE=${3:-record}

if [ -z "${RN_DEMO_INNER:-}" ]; then
  # A bus of its own: no portal on it can open a picker on the reader's desktop.
  RN_DEMO_INNER=1 exec dbus-run-session -- "$0" "$@"
fi

export XDG_RUNTIME_DIR=${XDG_RUNTIME_DIR:-/run/user/$(id -u)}
OPENSCREEN=${OPENSCREEN:-/opt/Openscreen/openscreen}
RAIL_NARRATOR=${RAIL_NARRATOR:-$HOME/.local/bin/rail-narrator-x86_64.AppImage}
D=${RN_DEMO_DISPLAY:-77}; export DISPLAY=:$D
NAME=$(basename "$SCRIPT" .sh)
export TAKE_DIR=$HERE/out/$NAME-$(date +%Y%m%d-%H%M%S)
# One cache for every take (extraction, synthesised clips, the maths model's answers), so a take after a
# warm-up reads from it: the second take of a document needs no model call and starts at once.
CACHE=${RN_DEMO_CACHE:-$HERE/cache}
mkdir -p "$TAKE_DIR"/{rn/c,rn/d,rn/t,os/c,os/s,os/d,docs} "$CACHE"
: > "$TAKE_DIR/input.jsonl"
PIDS=""; SINKMOD=""
now() { date +%s.%N; }
cleanup() {
  # The application starts a session of its own, so a group kill misses it, and it does not
  # leave on SIGTERM. Find it by this take's folder (never by name: the reader runs its own copy).
  pkill -TERM -f -- "$TAKE_DIR/docs/" 2>/dev/null; sleep 2; pkill -KILL -f -- "$TAKE_DIR/docs/" 2>/dev/null
  for p in $PIDS; do kill "$p" 2>/dev/null; done
  [ -n "$SINKMOD" ] && pactl unload-module "$SINKMOD" 2>/dev/null
}
RPID=""; trap cleanup EXIT

# shellcheck disable=SC1090
. "$SCRIPT"        # defines DURATION, NARRATE_ARGS (optional) and take()

Xvfb :$D -screen 0 1920x1080x24 -nolisten tcp & PIDS="$PIDS $!"; sleep 1.5
openbox --config-file "$HERE/openbox-rc.xml" & PIDS="$PIDS $!"; sleep 1

SINKMOD=$(pactl load-module module-null-sink sink_name=rn_demo sink_properties=device.description=rn_demo)
cp "$PDF" "$TAKE_DIR/docs/"; DOC=$TAKE_DIR/docs/$(basename "$PDF")
# The reader's text size for the take: a quarter larger than the default, so it stays legible
# after a phone-sized crop. RN_DEMO_UI_SCALE=1.0 for the default.
mkdir -p "$TAKE_DIR/rn/c/rail-narrator"
# RN_DEMO_SETTINGS adds fields: RN_DEMO_SETTINGS='"ReadingLineFraction": 0.3'.
# A build from source carries none of what a release does: tools/demo/setup-models.sh copies Phonon's
# library, the layout model and the word aligner's files out of the AppImage, and a take links them into
# its own profile (the reader's own Phonon model and the formula model are read in place).
EXTRA=""
if [ -f "$HERE/models/libptts_ffi.so" ]; then
  DATA=${RAIL_NARRATOR_DATA:-$HOME/.local/share/rail-narrator}
  M=$TAKE_DIR/rn/d/rail-narrator/models; mkdir -p "$M"
  ln -sfn "$HERE/models/cohere-aligner" "$M/cohere-aligner"
  if [ "${RN_DEMO_FORMULA:-yes}" = yes ] && [ -f "$DATA/models/PP-FormulaNet_plus-M.onnx" ]; then
    ln -sf "$DATA/models/PP-FormulaNet_plus-M.onnx" "$DATA/models/PP-FormulaNet_plus-M_inference.yml" "$M/"
  fi
  EXTRA=", \"PhononLibraryPath\": \"$HERE/models/libptts_ffi.so\", \"PhononModelDirectory\": \"$DATA/phonon/phonon-31m-en\""
  EXTRA="$EXTRA, \"LayoutAnalyzer\": \"pp-doclayout-v4\", \"LayoutModelPath\": \"$HERE/models/layout/PP-DocLayoutV4-int8.onnx\""
fi
# A settings file without MathLlmProvider is read as a local endpoint; a take that interprets maths asks for Claude.
[ -n "${RN_DEMO_KEY:-}" ] && EXTRA="$EXTRA, \"MathLlmProvider\": \"Anthropic\""
echo "{\"UiFontScale\": ${RN_DEMO_UI_SCALE:-1.25}$EXTRA${RN_DEMO_SETTINGS:+, $RN_DEMO_SETTINGS}}" > "$TAKE_DIR/rn/c/rail-narrator/settings.json"
rn_env() { env RN_SKIP_SETUP=1 RN_FOLLOW_LOG=1 XDG_CONFIG_HOME="$TAKE_DIR/rn/c" XDG_DATA_HOME="$TAKE_DIR/rn/d" \
  XDG_CACHE_HOME="$CACHE" XDG_STATE_HOME="$TAKE_DIR/rn/t" PIPEWIRE_NODE=rn_demo "$@"; }

# A saved narration beside the PDF plays the same audio on every take (and needs no model).
if [ -n "${USE_NARRATION:-}" ]; then cp "$USE_NARRATION" "${DOC%.pdf}.narration"
elif [ "${NARRATE:-yes}" = yes ]; then rn_env "$RAIL_NARRATOR" narrate "$DOC" ${NARRATE_ARGS:---allow-uninterpreted} > "$TAKE_DIR/narrate.log" 2>&1; fi

# RN_DEMO_KEY=ANTHROPIC_API_KEY hands that one key to the reader alone (obsidian-keys), not to the recorder.
KEYRUN=""; [ -n "${RN_DEMO_KEY:-}" ] && KEYRUN="obsidian-keys run $RN_DEMO_KEY --"
setsid bash -c "exec env RN_SKIP_SETUP=1 RN_FOLLOW_LOG=1 XDG_CONFIG_HOME='$TAKE_DIR/rn/c' XDG_DATA_HOME='$TAKE_DIR/rn/d' XDG_CACHE_HOME='$CACHE' XDG_STATE_HOME='$TAKE_DIR/rn/t' PIPEWIRE_NODE=rn_demo $KEYRUN '$RAIL_NARRATOR' '$DOC'" > "$TAKE_DIR/rn.log" 2>&1 &
RPID=$!
for _ in $(seq 1 60); do xdotool search --name "Rail Narrator" >/dev/null 2>&1 && break; sleep 0.5; done
sleep "${LOAD_WAIT:-8}"
xdotool mousemove 960 540

if [ "$MODE" = --shot-only ]; then import -window root "$TAKE_DIR/calibrate.png"; echo "$TAKE_DIR/calibrate.png"; exit 0; fi

( export XDG_CONFIG_HOME="$TAKE_DIR/os/c" XDG_CACHE_HOME="$TAKE_DIR/os/s" XDG_DATA_HOME="$TAKE_DIR/os/d"
  timeout $((DURATION+60)) "$OPENSCREEN" record --duration "$DURATION" --system-audio --project "$TAKE_DIR/take.openscreen" --json > "$TAKE_DIR/rec.out" 2>&1 ) &
REC=$!
until grep -q "Recording started" "$TAKE_DIR/rec.out" 2>/dev/null; do sleep 0.05; done
T0=$(now); WALL0=$(date -u +%FT%T.%NZ)
echo "$T0" > "$TAKE_DIR/t0.txt"
. "$HERE/lib.sh"
take
wait $REC
cp "$TAKE_DIR"/os/c/openscreen/recordings/* "$TAKE_DIR/" 2>/dev/null
# OpenScreen draws its cursor at 3.6 (a 98 px arrow at 1080p, five times the system one); 1.1 is about
# the size of an ordinary pointer. RN_DEMO_CURSOR_SIZE changes it, and so can the editor afterwards.
python3 -I -c "
import json,sys
p=sys.argv[1]; d=json.load(open(p)); d['editor']['cursorSize']=float(sys.argv[2])
json.dump(d,open(p,'w'),indent=1)" "$TAKE_DIR/take.openscreen" "${RN_DEMO_CURSOR_SIZE:-1.1}"
cp "$TAKE_DIR"/rn/t/rail-narrator/logs/follow.log "$TAKE_DIR/" 2>/dev/null
cat > "$TAKE_DIR/manifest.json" <<JSON
{"script":"$NAME","document":"$(basename "$PDF")","duration_s":$DURATION,"display":"1920x1080",
 "t0_unix":$T0,"t0_utc":"$WALL0","recorder":"openscreen-$(rpm -q --qf %{VERSION} openscreen 2>/dev/null)",
 "note":"input.jsonl 't' is seconds after the recorder logged 'Recording started'; expect up to ~0.1 s skew to the first video frame"}
JSON
echo "take: $TAKE_DIR"
