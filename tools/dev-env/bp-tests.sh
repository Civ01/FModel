#!/usr/bin/env bash
# Builds FModel.Tests and runs the Blueprint, table, widget, reference and curve checks that need data outside the repo. What they cover: ENVIRONMENT.md §4.
# Ends with "all passed", or with the list of what failed and exit code 1.
#   tools/dev-env/bp-tests.sh                    # everything below
#   tools/dev-env/bp-tests.sh samples            # editor samples (4.27, 5.6, 5.8)
#   tools/dev-env/bp-tests.sh graphs             # every Blueprint graph of the four small games (~5 min)
#   tools/dev-env/bp-tests.sh widgets            # draws all widget Blueprints of three games
#   tools/dev-env/bp-tests.sh exports            # "Selected Only" against FModel's normal export, all mesh formats
#   tools/dev-env/bp-tests.sh refs               # the ref-graph's data against the packages, in one game and two samples
#   tools/dev-env/bp-tests.sh curves             # every curve asset of the four small games and the 4.27 samples
#   tools/dev-env/bp-tests.sh members            # member lists of all Blueprints of two games
#   tools/dev-env/bp-tests.sh tables             # every table, struct, enum and Blueprint of the four small games and two samples: is everything in the viewer?
#   ISLE_AES_KEY=0x... tools/dev-env/bp-tests.sh game   # references, curves, tables, member lists and graphs of The Isle. ISLE_JMAP=….usmap: the graphs without a .jmap
#   ISLE_AES_KEY=0x... tools/dev-env/bp-tests.sh dump <isle|4.27|5.6|5.8> </BP_Name.uasset> <out.txt>   # bytecode as text
set -euo pipefail

SAMPLES=${SAMPLES:-/home/claude/samples/v18}
WIDGETS=${WIDGETS:-/home/claude/samples/widgets}
CURVES=${CURVES:-/home/claude/samples/curves427}
ISLE_PAKS=${ISLE_PAKS:-/home/claude/games/evrima/TheIsle/Content/Paks}
ISLE_JMAP=${ISLE_JMAP:-/home/claude/jmapz/server1228/IsleServer_28.12.2026.jmap}
export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet CUE4PARSE_SKIP_NATIVE=1
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
OUT=FModel.Tests/bin/Release/net10.0
LOG=$(mktemp)
FAILED=()

# check <what> <test class or class.test> <lines to show>: a test that fails, crashes or is skipped (its data is missing) counts as failed.
check() {
  local code=0 filter=-class
  if [[ $2 == *.* ]]; then filter=-method; fi
  dotnet "$OUT/FModel.Tests.dll" $filter "FModel.Tests.$2" -showLiveOutput > "$LOG" 2>&1 || code=$?
  # A failed test repeats its output, in colour and indented.
  sed -E 's/\x1b\[[0-9;]*m//g; s/.*\[OUTPUT\] /   /; s/^ {8}/   /' "$LOG" | grep -E "$3|WRONG|UNOPENED|UNREADABLE|FAILED|INCOMPLETE|worse than|\[FAIL\]|\[SKIP\]|Exception" | awk '!seen[$0]++' || true
  if [[ $code != 0 ]] || ! grep -q 'Failed: 0, Skipped: 0' "$LOG"; then FAILED+=("$1"); fi
}
sample_jmap() { ls "$SAMPLES/$1"/jmap/*.jmap | head -1; }

samples() {
  local v report
  for v in 4.27 5.6 5.8; do
    report=$OUT/TestResults/bp-samples/$v/report.txt
    if [[ -f $report ]]; then : > "$report"; fi # not the last run's, if this one fails
    echo "== samples $v"
    export BPSAMPLES=$SAMPLES BPSAMPLES_VERSION=$v BPSAMPLES_JMAP=$(sample_jmap "$v") BPSAMPLES_DUMPGRAPH=1
    check "samples $v" BlueprintClipboardSampleTests 'matched,'
    grep '^==' "$report" | sed 's/^== /   /' || true
    [[ $v == 5.8 ]] && continue # no tables in this one
    echo "== tables $v"
    check "tables $v" TableSampleTests.Tables_ReadAndMatchTheEditorsCsv 'nested tables|TOTAL'
  done
  unset BPSAMPLES BPSAMPLES_VERSION BPSAMPLES_JMAP BPSAMPLES_DUMPGRAPH
}

GRAPH_LINES='pages:|problems:|locals:|interfaces:|definitions:|flags:|search:|macros:|clipboard:'

graphs() {
  local games=("Wild Omission (5.3)|$WIDGETS/WildOmission/Paks|$WIDGETS/WildOmission/Wild.jmap|GAME_UE5_3" "Sandfox (4.27)|$WIDGETS/Sandfox-WindowsNoEditor/Paks|$(sample_jmap 4.27)|GAME_UE4_27"
    "Road Nations (4.26, no mappings)|$(paks_of RoadNations)|none|GAME_UE4_26" "Lotto (4.26, no mappings)|$(paks_of Lotto)|none|GAME_UE4_26")
  local entry name paks jmap game
  for entry in "${games[@]}"; do
    IFS='|' read -r name paks jmap game <<< "$entry"
    echo "== graphs: $name"
    BPGRAPH_PAKS=$paks BPGRAPH_JMAP=$jmap BPGRAPH_GAME=$game check "graphs: $name" BlueprintGraphGameTests "$GRAPH_LINES"
  done
}
paks_of() { dirname "$(find "$WIDGETS/$1" -name '*.pak' | sort | head -1)"; }

widgets() {
  local games=("$WIDGETS/Sandfox-WindowsNoEditor/Paks|$(sample_jmap 4.27)|GAME_UE4_27" "$WIDGETS/WildOmission/Paks|$WIDGETS/WildOmission/Wild.jmap|GAME_UE5_3"
    "$WIDGETS/RoadNations|$(sample_jmap 4.27)|GAME_UE4_26") # came without a .jmap: that of 4.27 for the engine's defaults
  local entry paks jmap game
  for entry in "${games[@]}"; do
    IFS='|' read -r paks jmap game <<< "$entry"
    echo "== widgets $game: $paks"
    WIDGETS_PAKS=$paks WIDGETS_JMAP=$jmap WIDGETS_GAME=$game check "widgets $game" WidgetSampleTests 'drawn|missing|animations|not shown|^     '
  done
}

exports() {
  echo "== exports: Wild Omission"
  EXPORT_PAKS=$WIDGETS/WildOmission/Paks EXPORT_JMAP=$WIDGETS/WildOmission/Wild.jmap EXPORT_GAME=GAME_UE5_3 check exports ExportSampleTests 'selected,|different:|failed:|Assert'
}

refs() {
  echo "== references: Wild Omission, samples 5.6 and 5.8"
  REFS_PAKS=$WIDGETS/WildOmission/Paks REFS_JMAP=$WIDGETS/WildOmission/Wild.jmap REFS_GAME=GAME_UE5_3 check "references: Wild Omission" RefIndexGameTests.Index_IsWhatThePackagesImport "$REF_LINES"
  REFS_PAKS=$SAMPLES/5.8/Paks REFS_JMAP=$(sample_jmap 5.8) REFS_GAME=GAME_UE5_8 check "references: 5.8" RefIndexGameTests "$REF_LINES"
  REFS_PAKS=$SAMPLES/5.6/Paks REFS_JMAP=$(sample_jmap 5.6) REFS_GAME=GAME_UE5_6 check "references: 5.6" RefIndexGameTests "$REF_LINES"
}
REF_LINES='references:|Assert'

curves() {
  local games=("Wild Omission|$WIDGETS/WildOmission/Paks|$WIDGETS/WildOmission/Wild.jmap|GAME_UE5_3" "Sandfox|$WIDGETS/Sandfox-WindowsNoEditor/Paks|$(sample_jmap 4.27)|GAME_UE4_27"
    "Road Nations|$(paks_of RoadNations)|none|GAME_UE4_26" "Lotto|$(paks_of Lotto)|none|GAME_UE4_26" "samples 4.27|$CURVES|$(sample_jmap 4.27)|GAME_UE4_27")
  local entry name paks jmap game
  for entry in "${games[@]}"; do
    IFS='|' read -r name paks jmap game <<< "$entry"
    echo "== curves: $name"
    CURVES_PAKS=$paks CURVES_JMAP=$jmap CURVES_GAME=$game check "curves: $name" CurveGameTests "$CURVE_LINES"
  done
}
CURVE_LINES='curves:|Assert'

members() {
  echo "== members: Wild Omission, Sandfox"
  BPGRAPH_PAKS=$WIDGETS/WildOmission/Paks BPGRAPH_JMAP=$WIDGETS/WildOmission/Wild.jmap BPGRAPH_GAME=GAME_UE5_3 check "members: Wild Omission" BlueprintMembersGameTests "$MEMBER_LINES"
  BPGRAPH_PAKS=$WIDGETS/Sandfox-WindowsNoEditor/Paks BPGRAPH_JMAP=$(sample_jmap 4.27) BPGRAPH_GAME=GAME_UE4_27 check "members: Sandfox" BlueprintMembersGameTests "$MEMBER_LINES"
}
MEMBER_LINES="members:|can't be read|Assert"

tables() {
  local games=("samples 4.27|$SAMPLES/4.27/Paks|$(sample_jmap 4.27)|GAME_UE4_27" "samples 5.6|$SAMPLES/5.6/Paks|$(sample_jmap 5.6)|GAME_UE5_6"
    "Wild Omission|$WIDGETS/WildOmission/Paks|$WIDGETS/WildOmission/Wild.jmap|GAME_UE5_3" "Sandfox|$WIDGETS/Sandfox-WindowsNoEditor/Paks|$(sample_jmap 4.27)|GAME_UE4_27"
    "Road Nations|$(paks_of RoadNations)|none|GAME_UE4_26" "Lotto|$(paks_of Lotto)|none|GAME_UE4_26")
  local entry name paks jmap game
  for entry in "${games[@]}"; do
    IFS='|' read -r name paks jmap game <<< "$entry"
    echo "== tables: $name"
    BPGRAPH_PAKS=$paks BPGRAPH_JMAP=$jmap BPGRAPH_GAME=$game check "tables: $name" TableGameTests "$TABLE_LINES"
  done
}
TABLE_LINES='viewer:|Assert'

game() {
  : "${ISLE_AES_KEY:?The Isle needs ISLE_AES_KEY}"
  echo "== The Isle (~10 min)"
  export BPGRAPH_PAKS=$ISLE_PAKS BPGRAPH_JMAP=$ISLE_JMAP BPGRAPH_AES=$ISLE_AES_KEY
  if [[ $ISLE_JMAP == *.jmap ]]; then # with a .usmap: only the graphs
    REFS_PAKS=$ISLE_PAKS REFS_JMAP=$ISLE_JMAP REFS_GAME=GAME_UE5_6 REFS_AES=$ISLE_AES_KEY check "The Isle: references" RefIndexGameTests.Index_IsWhatThePackagesImport "$REF_LINES"
    CURVES_PAKS=$ISLE_PAKS CURVES_JMAP=$ISLE_JMAP CURVES_GAME=GAME_UE5_6 CURVES_AES=$ISLE_AES_KEY check "The Isle: curves" CurveGameTests "$CURVE_LINES"
    check "The Isle: tables" TableGameTests "$TABLE_LINES"
    check "The Isle: members" BlueprintMembersGameTests "$MEMBER_LINES"
  fi
  check "The Isle: graphs" BlueprintGraphGameTests "$GRAPH_LINES"
  unset BPGRAPH_PAKS BPGRAPH_JMAP BPGRAPH_AES
}

dump() {
  local jmap paks game aes=
  case $1 in
    isle) paks=$ISLE_PAKS jmap=$ISLE_JMAP game=GAME_UE5_6 aes=${ISLE_AES_KEY:?The Isle needs ISLE_AES_KEY} ;;
    4.27) paks=$SAMPLES/4.27/Paks jmap=$(sample_jmap 4.27) game=GAME_UE4_27 ;;
    5.6)  paks=$SAMPLES/5.6/Paks jmap=$(sample_jmap 5.6) game=GAME_UE5_6 ;;
    5.8)  paks=$SAMPLES/5.8/Paks jmap=$(sample_jmap 5.8) game=GAME_UE5_8 ;;
    *)    echo "dump: isle, 4.27, 5.6 or 5.8" >&2; exit 1 ;;
  esac
  BPDUMP_PAKS=$paks BPDUMP_JMAP=$jmap BPDUMP_GAME=$game BPDUMP_AES=$aes BPDUMP_ASSET=$2 BPDUMP_OUT=$(realpath -m "$3") check dump BlueprintBytecodeDump "Assert"
  if [[ ${#FAILED[@]} == 0 ]]; then wc -l "$3"; fi
}

dotnet build FModel.Tests -c Release -v q -clp:ErrorsOnly
case ${1:-all} in
  samples) samples ;;
  graphs) graphs ;;
  game) game ;;
  dump) dump "$2" "$3" "$4" ;;
  widgets) widgets ;;
  exports) exports ;;
  refs) refs ;;
  curves) curves ;;
  members) members ;;
  tables) tables ;;
  all) samples; graphs; widgets; exports; refs; curves; members; tables; game ;;
  *) echo "unknown: $1 (samples, graphs, widgets, exports, refs, curves, members, tables, game or dump)" >&2; exit 1 ;;
esac
if [[ ${#FAILED[@]} == 0 ]]; then echo "== all passed"; else printf '== FAILED: %s\n' "${FAILED[@]}"; exit 1; fi
