#!/usr/bin/env bash
# Runs Less Rebuff's in-game tests: builds the mod and the test harness, installs them and the test add-on in RimWorld's
# Mods folder, starts RimWorld once per scenario and reports each check. macOS only. See Tests/InGame/README.md.
#   Tests/InGame/run.sh [--headless]
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/../.." && pwd)
RIMWORLD_DIR=${RIMWORLD_DIR:-"$HOME/Library/Application Support/Steam/steamapps/common/RimWorld"}
LOG_DIR=${LOG_DIR:-"$HOME/Library/Application Support/Ludeon Studios/RimWorld by Ludeon Studios/Logs"}
WORK=${LR_TEST_DIR:-"${TMPDIR:-/tmp}/lessrebuff-ingame-tests"}
TIMEOUT=${LR_TEST_TIMEOUT:-300}
# Absolute: the build would read a relative path from each project's folder, and the game may not run in this one.
case "$RIMWORLD_DIR" in /*) ;; *) RIMWORLD_DIR="$PWD/$RIMWORLD_DIR" ;; esac
case "$LOG_DIR" in /*) ;; *) LOG_DIR="$PWD/$LOG_DIR" ;; esac
case "$WORK" in /*) ;; *) WORK="$PWD/$WORK" ;; esac

# The game's executable, and the DLLs the mod and the harness are built against, which must be that game's.
MANAGED_DIR="$RIMWORLD_DIR/RimWorld.app/Contents/MacOS"
GAME="$MANAGED_DIR/RimWorld"
MODS="$RIMWORLD_DIR/Mods"
MOD_COPY="$MODS/LRTest_LessRebuff"
HARNESS_COPY="$MODS/LRTest_Harness"
ADDON_COPY="$MODS/LRTest_AddOn"
BACKUP="$WORK/log-backup"
PARKED="$WORK/parked-mods"
RESULTS="$WORK/results"
# reload and language check the settings file that main leaves, so main runs first. The add-on scenarios follow from
# it too, each from the one before: with the test add-on, without it, with it again, then with it and a change of
# language.
SCENARIOS=(main reload language addon addon-off addon-on addon-language)

# The scenario whose settings file a scenario starts from, as above; none for main.
builds_on() {
  case "$1" in
    reload | language | addon) echo main ;;
    addon-off) echo addon ;;
    addon-on) echo addon-off ;;
    addon-language) echo addon-on ;;
  esac
}

die() {
  echo "run.sh: $*" >&2
  exit 2
}

# --headless: start the game with no window (-Headless). It draws no UI then, so the settings window checks are skipped.
window_arg=()
for arg in "$@"; do
  case "$arg" in
    --headless) window_arg=(-Headless) ;;
    *) die "unknown option $arg (usage: Tests/InGame/run.sh [--headless])" ;;
  esac
done

# The game ignores an argument such as -savedatafolder=<folder> when the folder's path has a "=" in it, and would then
# use the player's own save data, settings included.
case "$WORK" in
  *=*) die "the path of the tests' folder, $WORK, has a \"=\" in it, which the game can't take; set LR_TEST_DIR to another folder." ;;
esac

[ -x "$GAME" ] || die "RimWorld 1.7 was not found at $GAME; set RIMWORLD_DIR."
[ -d "$MODS" ] || die "RimWorld's Mods folder was not found at $MODS."
[ -d "$LOG_DIR" ] || die "RimWorld's log folder was not found at $LOG_DIR; set LOG_DIR."
# Recent macOS has its own timeout. GNU's, from coreutils, also works; some installs name it gtimeout, as MacPorts does.
TIMEOUT_BIN=$(command -v timeout || command -v gtimeout) ||
  die "timeout was not found. Recent macOS has its own; on older versions, install GNU's: brew install coreutils"

# One run at a time for this install, this log folder and this tests' folder: two at once would share the test mods, the
# logs or the tests' folder, where the logs' backup is, and one's cleanup would undo the other's run, or put its logs
# back in place of the other's. Each lock is a folder, which mkdir makes only if it isn't there, holding the run's
# process ID; the run removes it as it ends. Taken before the checks below, so that two runs started together can't
# both pass them.
mkdir -p "$WORK" || die "couldn't make the tests' folder, $WORK; set LR_TEST_DIR to another folder."
LOCKS=("$RIMWORLD_DIR/.lrtest-lock" "$LOG_DIR/.lrtest-lock" "$WORK/.lrtest-lock")
held_locks=()
# Invoked by the EXIT trap below and by cleanup, which shellcheck doesn't see.
# shellcheck disable=SC2329
release_locks() {
  local lock
  for lock in ${held_locks[@]+"${held_locks[@]}"}; do
    rm -f "$lock/pid"
    rmdir "$lock" || echo "run.sh: couldn't remove the lock $lock; delete it" >&2
  done
  held_locks=()
}
trap release_locks EXIT
trap 'exit 130' INT TERM
for lock in "${LOCKS[@]}"; do
  if ! mkdir "$lock" 2>/dev/null; then
    pid=$(cat "$lock/pid" 2>/dev/null || true)
    if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
      die "another run of the tests (process $pid) is using this install, its log folder or the tests' folder, $WORK; wait for it to end."
    fi
    die "$lock is there: a run that didn't finish left it${pid:+ (process $pid, no longer running)}, or one is starting. Make sure no run is going, then delete it."
  fi
  held_locks+=("$lock")
  echo "$$" >"$lock/pid"
done

# pgrep exits with 1 when nothing matches, and with 2 or 3 when it couldn't look.
pgrep_status=0
pgrep -x RimWorld >/dev/null || pgrep_status=$?
case "$pgrep_status" in
  0) die "RimWorld is running; quit it first." ;;
  1) ;;
  *) die "couldn't check whether RimWorld is running (pgrep exited with $pgrep_status)." ;;
esac
for f in "$MOD_COPY" "$HARNESS_COPY" "$ADDON_COPY"; do
  [ ! -e "$f" ] || die "$f is left from a run that didn't finish. Make sure no run is going, then delete it."
done
[ ! -e "$BACKUP" ] || die "$BACKUP holds RimWorld's logs from a run that didn't finish. Copy them back to $LOG_DIR, then delete it."
[ ! -e "$PARKED" ] || die "$PARKED holds mods moved out of $MODS by a run that didn't finish. Move them back to $MODS, then delete it."

# Any other copy of the mod in Mods, such as the one the build's DeployToRimWorld option makes, has the test copy's
# packageId: the game would load only one of the two and log an error. Those are moved aside for the run.
# A Workshop copy can stay: the game adds _steam to its packageId, finds the local copy first for -mod=, and loads only
# the mods -mod= lists.
to_park=()
for about in "$MODS"/*/About/About.xml; do
  [ -f "$about" ] || continue
  dir=${about%/About/About.xml}
  if LC_ALL=C grep -q -i -E '<packageId>[[:space:]]*githubcreaker\.LessRebuffConfigurable[[:space:]]*</packageId>' "$about"; then
    to_park+=("${dir##*/}")
  fi
done

echo "Building the mod and the harness"
# The harness references the mod's project, so this builds both, and the property reaches both.
dotnet build "$ROOT/Tests/InGame/Harness" -c Release --disable-build-servers -nologo -v quiet "-p:RimWorldManagedDir=$MANAGED_DIR/"

# Every launch of the game rotates Player.log into Player-prev.log: the run keeps both, and puts them back at the end.
# It remembers which there were, and deletes a log at the end only if there was none before. logs_saved is 1 once the
# backup is whole: until then the game hasn't run, so cleanup leaves the logs alone and drops any part of the backup.
saved_logs=()
logs_saved=0

# Invoked by the EXIT trap below, which shellcheck doesn't see. Installed before anything it undoes, from the logs'
# backup on. Releases the locks last.
# shellcheck disable=SC2329
cleanup() {
  local status=$? restored=1 parked_back=1 f
  rm -rf "$MOD_COPY" "$HARNESS_COPY" "$ADDON_COPY"
  if [ -d "$PARKED" ]; then
    for f in "$PARKED"/*; do
      [ -e "$f" ] || continue
      if [ -e "$MODS/${f##*/}" ] || ! mv "$f" "$MODS/"; then
        parked_back=0
      fi
    done
    if [ "$parked_back" = 1 ]; then
      rm -f "$PARKED/.DS_Store"
      rmdir "$PARKED" || echo "run.sh: $PARKED isn't empty; check it, then delete it" >&2
    else
      echo "run.sh: couldn't move every mod back to $MODS; the rest are in $PARKED" >&2
      status=1
    fi
  fi
  if [ "$logs_saved" = 1 ]; then
    for f in Player.log Player-prev.log; do
      case " ${saved_logs[*]-} " in
        *" $f "*) cp -p "$BACKUP/$f" "$LOG_DIR/$f" || restored=0 ;;
        *) rm -f "$LOG_DIR/$f" ;;
      esac
    done
  fi
  if [ "$restored" = 1 ]; then
    rm -rf "$BACKUP"
  else
    echo "run.sh: couldn't put RimWorld's logs back; they are in $BACKUP" >&2
    status=1
  fi
  release_locks
  exit "$status"
}
trap cleanup EXIT

mkdir -p "$BACKUP" "$RESULTS"
rm -f "$RESULTS/settings-window.png" "$RESULTS/settings-window-long-texts.png" "$RESULTS/settings-window-addon.png"
for f in Player.log Player-prev.log; do
  if [ -e "$LOG_DIR/$f" ]; then
    cp -p "$LOG_DIR/$f" "$BACKUP/$f"
    saved_logs+=("$f")
  fi
done
logs_saved=1

if [ ${#to_park[@]} -gt 0 ]; then
  mkdir -p "$PARKED"
  for f in "${to_park[@]}"; do
    echo "Moving Mods/$f aside for the run; it goes back afterwards"
    mv "$MODS/$f" "$PARKED/"
  done
fi

# -mod= loads only mods in the Mods folder (and every installed DLC), so all three go there. The test add-on is XML only.
rsync -a --exclude .DS_Store "$ROOT/Less Rebuff/" "$MOD_COPY/"
rsync -a --exclude .DS_Store "$ROOT/Tests/InGame/AddOn/" "$ADDON_COPY/"
mkdir -p "$HARNESS_COPY/Assemblies"
rsync -a --exclude .DS_Store "$ROOT/Tests/InGame/Harness/About/" "$HARNESS_COPY/About/"
cp "$ROOT/Tests/InGame/Harness/bin/LRTestHarness.dll" "$HARNESS_COPY/Assemblies/"

# A throwaway save-data folder: the game's own settings, mod list and saves aren't touched, and main starts with no
# settings file for the mod.
rm -rf "$WORK/savedata"

# Before each launch: a 1280 x 800 window rather than the game's default of full screen, muted, and still running when
# it isn't the front window (without it, a game that loses focus stops loading). No log window on the tests' warnings.
# A UI scale of 1 that ignores the display's own scaling, so the UI is 1280 x 800 on any display and the settings window
# (900 x 700) fits it whole; by default a Retina display scaled the UI by 1.5, which cut the window off on every side.
# No learning helper, which covered part of it. Dev mode, with which the game never resets the UI scale, with an error,
# for a window it finds too small.
write_prefs() {
  mkdir -p "$WORK/savedata/Config"
  cat >"$WORK/savedata/Config/Prefs.xml" <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <volumeMaster>0</volumeMaster>
  <screenWidth>1280</screenWidth>
  <screenHeight>800</screenHeight>
  <uiScale>1</uiScale>
  <ignoreSystemScaling>True</ignoreSystemScaling>
  <adaptiveTrainingEnabled>False</adaptiveTrainingEnabled>
  <fullscreen>False</fullscreen>
  <runInBackground>True</runInBackground>
  <pauseOnLoad>False</pauseOnLoad>
  <automaticPauseMode>Never</automaticPauseMode>
  <pauseOnError>False</pauseOnError>
  <openLogOnWarnings>False</openLogOnWarnings>
  <devMode>True</devMode>
  <langFolderName>English</langFolderName>
  <disableQuickStartCryptoSickness>True</disableQuickStartCryptoSickness>
</PrefsData>
EOF
}

failed=0
# One line per scenario for the summary at the end, and " main=PASSED reload=FAILED ": how each scenario did, for those
# that build on it.
summary=()
outcomes=" "
for scenario in "${SCENARIOS[@]}"; do
  run_id="$scenario-$$-$RANDOM"
  started=$(date +%s)
  log_copy="$RESULTS/player-$scenario.log"
  echo
  echo "== $scenario"
  write_prefs
  # -quicktest starts a game as soon as the game has loaded. language and addon-language start without it, at the main
  # menu, where the harness changes the language before it starts the game.
  start_arg=(-quicktest)
  case "$scenario" in
    language | addon-language) start_arg=() ;;
  esac
  # The test add-on, where a scenario has it, comes first in the list: the game loads the mods in that order, and
  # Less Rebuff must list its own events first whatever the order.
  mods="githubcreaker.LessRebuffConfigurable,lrtest.harness"
  case "$scenario" in
    addon | addon-on | addon-language) mods="lrtest.addon,$mods" ;;
  esac
  set +e
  # -NoCrashDialog: a crash ends the game instead of waiting for someone to close a dialog. --foreground lets Ctrl-C
  # reach the game, which timeout otherwise starts apart from the terminal: the script would wait until it ended.
  "$TIMEOUT_BIN" --foreground -k 10 "$TIMEOUT" "$GAME" ${start_arg[@]+"${start_arg[@]}"} -NoCrashDialog ${window_arg[@]+"${window_arg[@]}"} -savedatafolder="$WORK/savedata" \
    -mod="$mods" -lrtest="$scenario" -lrtestrun="$run_id" -lrtestshots="$RESULTS" \
    >"$RESULTS/stdout-$scenario.txt" 2>&1
  game_status=$?
  set -e
  cp "$LOG_DIR/Player.log" "$log_copy" 2>/dev/null || : >"$log_copy"

  LC_ALL=C grep -a -E '\[LRTEST\] (PASS|FAIL|SKIP) ' "$log_copy" | sed -E 's/^.*\[LRTEST\] //' || true
  # Error records, each starting with a line like "2026-12-11 02:15:14.231 ERROR [Verse] ...". The engine sometimes
  # logs a NullReferenceException from Prefs.UIScale in its first GUI frame, before the game logs its command line and
  # loads any mod: errors before that line are reported but don't fail the run.
  read -r errors early_errors < <(LC_ALL=C awk '
    /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9:.]+ +INFO \[Verse\] Command line arguments:/ { started = 1 }
    /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9] [0-9:.]+ +(ERROR|FATAL|CRITICAL) \[/ { if (started) after++; else before++ }
    END { print after + 0, before + 0 }' "$log_copy")
  result=$(LC_ALL=C grep -a -o -E '\[LRTEST\] RESULT .*' "$log_copy" | tail -n 1 || true)

  problems=()
  if ! LC_ALL=C grep -a -q -F "[LRTEST] start scenario=$scenario run=$run_id" "$log_copy"; then
    problems+=("the log isn't from this launch")
  fi
  if [ "$game_status" = 124 ] || [ "$game_status" = 137 ]; then
    problems+=("the game was stopped after ${TIMEOUT}s")
  elif [ "$game_status" != 0 ]; then
    problems+=("the game exited with status $game_status")
  fi
  case "$result" in
    "[LRTEST] RESULT PASS "*)
      # A scenario that made no check tests nothing, as one whose checks were all skipped would.
      if ! [[ $result =~ \ checks=([0-9]+) ]] || [ "${BASH_REMATCH[1]}" -eq 0 ]; then
        problems+=("no checks ran")
      fi
      ;;
    "") problems+=("no RESULT line") ;;
    *) problems+=("${result#\[LRTEST\] }") ;;
  esac
  if [ "$errors" != 0 ]; then
    problems+=("$errors error record(s) in the log")
  fi
  if [ "$early_errors" != 0 ]; then
    echo "note: $early_errors error record(s) from the engine before the game started, not counted"
  fi

  # A scenario that fails after the one it builds on failed may fail only for that: say so, and which one.
  parent=$(builds_on "$scenario")
  if [ ${#problems[@]} -gt 0 ] && [ -n "$parent" ]; then
    case "$outcomes" in
      *" $parent=FAILED "*) problems+=("it builds on $parent, which failed") ;;
    esac
  fi

  took="$(($(date +%s) - started)) s"
  if [ ${#problems[@]} -eq 0 ]; then
    echo "PASSED $scenario: ${result#\[LRTEST\] RESULT PASS }"
    outcomes="$outcomes$scenario=PASSED "
    summary+=("  $scenario: passed in $took")
  else
    failed=1
    reasons=$(printf '%s; ' "${problems[@]}")
    reasons=${reasons%; }
    echo "FAILED $scenario: $reasons"
    outcomes="$outcomes$scenario=FAILED "
    summary+=("  $scenario: FAILED in $took ($reasons)")
  fi
done

echo
echo "Summary:"
printf '%s\n' ${summary[@]+"${summary[@]}"}

echo
echo "Logs: $RESULTS"
# With a window, main saves two for a person to look at: as it is, and with texts too long for their space. addon saves
# a third, with the add-on's events.
if [ -f "$RESULTS/settings-window.png" ]; then
  echo "Screenshots of the settings window: $RESULTS/settings-window.png"
  echo "  and with texts too long for their space: $RESULTS/settings-window-long-texts.png"
  echo "  and with the test add-on's events: $RESULTS/settings-window-addon.png"
fi
exit "$failed"
