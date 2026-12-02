#!/usr/bin/env bash
set -euo pipefail

application=$(realpath "${1:?Specify the unpacked PyClicker executable}")
work=$(mktemp -d)
app_pid=
terminal_pid=
cleanup() {
  if [[ -n "$app_pid" ]]; then kill "$app_pid" 2>/dev/null || true; fi
  if [[ -n "$terminal_pid" ]]; then kill "$terminal_pid" 2>/dev/null || true; fi
  wait || true
  rm -rf -- "$work"
}
trap cleanup EXIT

export XDG_CONFIG_HOME="$work/config" XDG_SESSION_TYPE=x11 NO_AT_BRIDGE=1
unset WAYLAND_DISPLAY
"$application" >"$work/application.log" 2>&1 &
app_pid=$!
if ! timeout 45s xdotool search --sync --onlyvisible --name '^PyClicker - Free$' >/dev/null; then
  printf 'PyClicker did not open a window within 45 seconds.\n' >&2
  cat "$work/application.log" >&2
  exit 1
fi

export PYCLICKER_SMOKE_OUTPUT="$work/input.txt"
xterm -title 'PyClicker test target' -geometry 32x7+5+5 -e sh -c 'exec tee "$PYCLICKER_SMOKE_OUTPUT"' >"$work/xterm.log" 2>&1 &
terminal_pid=$!
window=$(timeout 10s xdotool search --sync --onlyvisible --name '^PyClicker test target$' | head -n 1)
xdotool windowfocus "$window"
xdotool key F6
sleep 0.15
xdotool key shift+a b shift+q Return
xdotool mousemove 160 60 click 3 click 4
sleep 0.15
xdotool key F6
sleep 0.15
xdotool key F7

for attempt in {1..30}; do
  if [[ -f "$work/input.txt" ]] && [[ "$(grep -cx 'AbQ' "$work/input.txt" || true)" == 2 ]]; then
    printf 'Recorded and replayed the keyboard sequence in a separate X11 application.\n'
    exit 0
  fi
  sleep 0.1
done
cat "$work/application.log" >&2
printf 'Expected exactly two matching lines from the original input and macro playback.\n' >&2
cat -v "$work/input.txt" >&2
exit 1
