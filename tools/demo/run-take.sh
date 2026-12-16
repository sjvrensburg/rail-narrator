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
# Needs: labwc, wlr-randr and Xwayland (or Xvfb), openbox, xdotool, ImageMagick (import), bc, PipeWire
# (pactl), OpenScreen (/opt/Openscreen/openscreen or OPENSCREEN), the AppImage (RAIL_NARRATOR, default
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

# The X server. Under Xvfb the application has no GL and draws on Skia's CPU path, so the page's glide
# behind the voice comes out in steps. The default is a rootful Xwayland inside a headless labwc (as
# RailReader2's takes): Xwayland's glamor renders on the GPU's render node and gives its clients
# hardware GLX, so the application draws as it does on a desktop. Nothing appears on a screen; labwc's
# socket is in the take's own folder. RN_DEMO_X=xvfb forces Xvfb.
X_BACKEND=${RN_DEMO_X:-auto}
if [ "$X_BACKEND" = auto ]; then
  X_BACKEND=xvfb
  for n in /dev/dri/renderD*; do [ -r "$n" ] && [ -w "$n" ] && command -v labwc >/dev/null && command -v wlr-randr >/dev/null && command -v Xwayland >/dev/null && { X_BACKEND=xwayland; RENDER_NODE=$n; break; }; done
fi
if [ "$X_BACKEND" = xwayland ]; then
  RUN=$TAKE_DIR/run; mkdir -p "$RUN/labwc"; chmod 700 "$RUN"
  env -u WAYLAND_DISPLAY -u DISPLAY XDG_RUNTIME_DIR="$RUN" WLR_BACKENDS=headless WLR_RENDERER=gles2 \
    WLR_RENDER_DRM_DEVICE="${RENDER_NODE:-/dev/dri/renderD128}" WLR_LIBINPUT_NO_DEVICES=1 \
    labwc -C "$RUN/labwc" > "$TAKE_DIR/labwc.log" 2>&1 & PIDS="$PIDS $!"
  for _ in $(seq 1 50); do WSOCK=$(ls "$RUN" | grep -E '^wayland-[0-9]+$' | head -1); [ -n "$WSOCK" ] && break; sleep 0.1; done
  [ -n "$WSOCK" ] || { echo "labwc did not start (see $TAKE_DIR/labwc.log)" >&2; exit 1; }
  # The headless output starts at 1280x720 and labwc fits the X screen to it: set the take's size first.
  WAYLAND_DISPLAY="$RUN/$WSOCK" wlr-randr --output HEADLESS-1 --custom-mode 1920x1080
  env -u DISPLAY WAYLAND_DISPLAY="$RUN/$WSOCK" Xwayland :$D -geometry 1920x1080 -nolisten tcp \
    > "$TAKE_DIR/xwayland.log" 2>&1 & PIDS="$PIDS $!"; sleep 1.5
else
  Xvfb :$D -screen 0 1920x1080x24 -nolisten tcp & PIDS="$PIDS $!"; sleep 1.5
fi
# OpenScreen records the X display directly only in a session it takes for X11: with XDG_SESSION_TYPE
# or WAYLAND_DISPLAY of a Wayland desktop in its environment it asks the ScreenCast portal instead, and
# the take never starts. The take is an X11 session whatever it was started from.
unset WAYLAND_DISPLAY ELECTRON_OZONE_PLATFORM_HINT; export XDG_SESSION_TYPE=x11
GEOM=$(xdotool getdisplaygeometry 2>/dev/null)
echo "X server: $X_BACKEND ($GEOM)"
[ "$GEOM" = "1920 1080" ] || { echo "the X screen is '$GEOM', not 1920x1080" >&2; exit 1; }
openbox --config-file "$HERE/openbox-rc.xml" & PIDS="$PIDS $!"; sleep 1

SINKMOD=$(pactl load-module module-null-sink sink_name=rn_demo sink_properties=device.description=rn_demo)
cp "$PDF" "$TAKE_DIR/docs/"; DOC=$TAKE_DIR/docs/$(basename "$PDF")
# The reader's text size for the take: a quarter larger than the default, so it stays legible
# after a phone-sized crop. RN_DEMO_UI_SCALE=1.0 for the default.
mkdir -p "$TAKE_DIR/rn/c/rail-narrator"
# RN_DEMO_SETTINGS adds fields: RN_DEMO_SETTINGS='"ReadingLineFraction": 0.3'.
# The films show the installed AppImage as a reader runs it: its own Phonon library, model and voices,
# layout model and word aligner, from the folders it carries. The formula model is the one thing a
# release leaves to the reader to download, so the reader's own copy is linked into the take's profile
# (RN_DEMO_FORMULA=no leaves it out). Only a build from source (RAIL_NARRATOR not an AppImage) is given
# what tools/demo/setup-models.sh copied out of the AppImage.
DATA=${RAIL_NARRATOR_DATA:-$HOME/.local/share/rail-narrator}
M=$TAKE_DIR/rn/d/rail-narrator/models; mkdir -p "$M"
if [ "${RN_DEMO_FORMULA:-yes}" = yes ] && [ -f "$DATA/models/PP-FormulaNet_plus-M.onnx" ]; then
  ln -sf "$DATA/models/PP-FormulaNet_plus-M.onnx" "$DATA/models/PP-FormulaNet_plus-M_inference.yml" "$M/"
fi
# The reader's voice in a take: its default, Maeve. The voice-over is a man (make-vo.py): the two must
# never be taken for one another.
EXTRA=", \"PhononVoiceId\": \"${RN_DEMO_VOICE:-Maeve}\""
case "$RAIL_NARRATOR" in *.AppImage) ;; *)
  if [ -f "$HERE/models/libptts_ffi.so" ]; then
    ln -sfn "$HERE/models/cohere-aligner" "$M/cohere-aligner"
    EXTRA="$EXTRA, \"PhononLibraryPath\": \"$HERE/models/libptts_ffi.so\", \"PhononModelDirectory\": \"$DATA/phonon/phonon-6.8m-en\""
    EXTRA="$EXTRA, \"LayoutAnalyzer\": \"pp-doclayout-v4\", \"LayoutModelPath\": \"$HERE/models/layout/PP-DocLayoutV4-int8.onnx\""
  fi ;;
esac
# A settings file without MathLlmProvider is read as a local endpoint, so every take names Claude, as a
# new installation does: the maths model's answers are cached under that endpoint (tools/demo/cache), and
# a take without a key speaks them from the cache, as the reader does offline. RN_DEMO_KEY asks afresh.
EXTRA="$EXTRA, \"MathLlmProvider\": \"Anthropic\""
echo "{\"UiFontScale\": ${RN_DEMO_UI_SCALE:-1.25}$EXTRA${RN_DEMO_SETTINGS:+, $RN_DEMO_SETTINGS}}" > "$TAKE_DIR/rn/c/rail-narrator/settings.json"
rn_env() { env -u WAYLAND_DISPLAY RN_SKIP_SETUP=1 RN_FOLLOW_LOG=1 RN_PREP_LOG=1 XDG_CONFIG_HOME="$TAKE_DIR/rn/c" XDG_DATA_HOME="$TAKE_DIR/rn/d" \
  XDG_CACHE_HOME="$CACHE" XDG_STATE_HOME="$TAKE_DIR/rn/t" PIPEWIRE_NODE=rn_demo "$@"; }

# A saved narration beside the PDF plays the same audio on every take (and needs no model).
if [ -n "${USE_NARRATION:-}" ]; then cp "$USE_NARRATION" "${DOC%.pdf}.narration"
elif [ "${NARRATE:-yes}" = yes ]; then rn_env "$RAIL_NARRATOR" narrate "$DOC" ${NARRATE_ARGS:---allow-uninterpreted} > "$TAKE_DIR/narrate.log" 2>&1; fi

# RN_DEMO_KEY=ANTHROPIC_API_KEY hands that one key to the reader alone (obsidian-keys), not to the recorder.
KEYRUN=""; [ -n "${RN_DEMO_KEY:-}" ] && KEYRUN="obsidian-keys run $RN_DEMO_KEY --"
setsid bash -c "exec env RN_SKIP_SETUP=1 RN_FOLLOW_LOG=1 RN_PREP_LOG=1 XDG_CONFIG_HOME='$TAKE_DIR/rn/c' XDG_DATA_HOME='$TAKE_DIR/rn/d' XDG_CACHE_HOME='$CACHE' XDG_STATE_HOME='$TAKE_DIR/rn/t' PIPEWIRE_NODE=rn_demo $KEYRUN '$RAIL_NARRATOR' '$DOC'" > "$TAKE_DIR/rn.log" 2>&1 &
RPID=$!
for _ in $(seq 1 60); do xdotool search --name "Rail Narrator" >/dev/null 2>&1 && break; sleep 0.5; done
sleep "${LOAD_WAIT:-8}"
xdotool mousemove 960 540

if [ "$MODE" = --shot-only ]; then import -window root "$TAKE_DIR/calibrate.png"; echo "$TAKE_DIR/calibrate.png"; exit 0; fi

# The recorder takes "system audio" from the default sink's monitor. That is the take's sink only while
# the desktop has no other (headphones connected since make theirs the default, and the take is silent),
# so the recorder is pointed at the take's sink by name; the desktop's default is never changed.
( export XDG_CONFIG_HOME="$TAKE_DIR/os/c" XDG_CACHE_HOME="$TAKE_DIR/os/s" XDG_DATA_HOME="$TAKE_DIR/os/d"
  export PULSE_SOURCE=rn_demo.monitor PULSE_SINK=rn_demo PIPEWIRE_NODE=rn_demo
  timeout $((DURATION+60)) "$OPENSCREEN" record --duration "$DURATION" --system-audio --project "$TAKE_DIR/take.openscreen" --json > "$TAKE_DIR/rec.out" 2>&1 ) &
REC=$!
until grep -q "Recording started" "$TAKE_DIR/rec.out" 2>/dev/null; do
  kill -0 $REC 2>/dev/null || { echo "the recorder stopped before it started (see $TAKE_DIR/rec.out)" >&2; exit 1; }
  sleep 0.05
done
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
cp "$TAKE_DIR"/rn/t/rail-narrator/logs/follow.log "$TAKE_DIR"/rn/t/rail-narrator/logs/preparation.log "$TAKE_DIR/" 2>/dev/null
cat > "$TAKE_DIR/manifest.json" <<JSON
{"script":"$NAME","document":"$(basename "$PDF")","duration_s":$DURATION,"display":"1920x1080",
 "t0_unix":$T0,"t0_utc":"$WALL0","recorder":"openscreen-$(rpm -q --qf %{VERSION} openscreen 2>/dev/null)",
 "note":"input.jsonl 't' is seconds after the recorder logged 'Recording started'; expect up to ~0.1 s skew to the first video frame"}
JSON
LOUD=$(ffmpeg -hide_banner -i "$TAKE_DIR"/recording-*.mp4 -vn -af volumedetect -f null - 2>&1 | sed -n 's/.*max_volume: \(-\?[0-9]*\).*/\1/p')
[ "${LOUD:--99}" -gt -60 ] || echo "WARNING: the take's sound is silent (max ${LOUD} dB): the recorder did not hear the take's sink" >&2
echo "take: $TAKE_DIR"
