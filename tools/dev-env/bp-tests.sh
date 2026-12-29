#!/usr/bin/env bash
# Builds FModel.Tests and runs the Blueprint, table and widget checks that need data outside the repo. What they cover: ENVIRONMENT.md §4.
#   tools/dev-env/bp-tests.sh                    # editor samples (4.27, 5.6, 5.8), widgets, exports, members, then The Isle
#   tools/dev-env/bp-tests.sh samples            # only the samples
#   tools/dev-env/bp-tests.sh widgets            # draws all widget Blueprints of two games
#   tools/dev-env/bp-tests.sh exports            # "Selected Only" against FModel's normal export, all mesh formats
#   tools/dev-env/bp-tests.sh members            # member lists of all Blueprints of the same two games
#   ISLE_AES_KEY=0x... tools/dev-env/bp-tests.sh game   # ISLE_JMAP=….usmap: the graphs without a .jmap
#   ISLE_AES_KEY=0x... tools/dev-env/bp-tests.sh dump <isle|4.27|5.6|5.8> </BP_Name.uasset> <out.txt>   # bytecode as text
set -euo pipefail

SAMPLES=${SAMPLES:-/home/claude/samples/v14}
WIDGETS=${WIDGETS:-/home/claude/samples/widgets}
ISLE_PAKS=${ISLE_PAKS:-/home/claude/games/evrima/TheIsle/Content/Paks}
ISLE_JMAP=${ISLE_JMAP:-/home/claude/jmapz/server1228/IsleServer_28.12.2026.jmap}
export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet CUE4PARSE_SKIP_NATIVE=1
cd "$(dirname "${BASH_SOURCE[0]}")/../.."
OUT=FModel.Tests/bin/Release/net10.0

run() { dotnet "$OUT/FModel.Tests.dll" -class "FModel.Tests.$1" -showLiveOutput 2>&1; }
sample_jmap() { ls "$SAMPLES/$1"/jmap/*.jmap | head -1; }

samples() {
  for v in 4.27 5.6 5.8; do
    BPSAMPLES=$SAMPLES BPSAMPLES_VERSION=$v BPSAMPLES_JMAP=$(sample_jmap "$v") BPSAMPLES_DUMPGRAPH=1 run BlueprintClipboardSampleTests | grep -E "\[FAIL\]|Exception" || true
    local report=$OUT/TestResults/bp-samples/$v/report.txt
    echo "== samples $v: $(grep -m1 '^TOTAL' "$report")"
    grep '^==' "$report" | sed 's/^== /   /'
    [[ $v == 5.8 ]] && continue # no tables in this one
    BPSAMPLES=$SAMPLES BPSAMPLES_VERSION=$v BPSAMPLES_JMAP=$(sample_jmap "$v") run TableSampleTests |
      sed 's/.*\[OUTPUT\] /   /' | grep -E 'nested tables|TOTAL|\[FAIL\]|Exception' | sed 's/   TOTAL/== tables '"$v"'/'
  done
}

widgets() {
  local games=("$WIDGETS/Sandfox-WindowsNoEditor/Paks|$(sample_jmap 4.27)|GAME_UE4_27" "$WIDGETS/WildOmission/Paks|$WIDGETS/WildOmission/Wild.jmap|GAME_UE5_3"
    "$WIDGETS/RoadNations|$(sample_jmap 4.27)|GAME_UE4_26") # came without a .jmap: that of 4.27 for the engine's defaults
  local paks jmap game
  for entry in "${games[@]}"; do
    IFS='|' read -r paks jmap game <<< "$entry"
    echo "== widgets $game: $paks"
    WIDGETS_PAKS=$paks WIDGETS_JMAP=$jmap WIDGETS_GAME=$game run WidgetSampleTests | sed 's/.*\[OUTPUT\] /   /' | grep -E 'drawn|missing|animations|not shown|^     |FAILED|\[FAIL\]|Exception' || true
  done
}

exports() {
  echo "== exports: Wild Omission"
  EXPORT_PAKS=$WIDGETS/WildOmission/Paks EXPORT_JMAP=$WIDGETS/WildOmission/Wild.jmap EXPORT_GAME=GAME_UE5_3 run ExportSampleTests |
    sed 's/.*\[OUTPUT\] /   /' | grep -E 'selected,|different:|failed:|\[FAIL\]|Exception|Assert' || true
}

members() {
  echo "== members: Wild Omission, Sandfox"
  BPGRAPH_PAKS=$WIDGETS/WildOmission/Paks BPGRAPH_JMAP=$WIDGETS/WildOmission/Wild.jmap BPGRAPH_GAME=GAME_UE5_3 run_members
  BPGRAPH_PAKS=$WIDGETS/Sandfox-WindowsNoEditor/Paks BPGRAPH_JMAP=$(sample_jmap 4.27) BPGRAPH_GAME=GAME_UE4_27 run_members
}

run_members() {
  run BlueprintMembersGameTests | sed 's/.*\[OUTPUT\] /   /' | grep -E "members:|can't be read|\[FAIL\]|Exception|Assert" || true
}

game() {
  : "${ISLE_AES_KEY:?The Isle needs ISLE_AES_KEY}"
  echo "== The Isle (~2 min)"
  if [[ $ISLE_JMAP == *.jmap ]]; then # with a .usmap: only the graphs
    BPGRAPH_PAKS=$ISLE_PAKS BPGRAPH_JMAP=$ISLE_JMAP BPGRAPH_AES=$ISLE_AES_KEY run TableSampleTests |
      sed 's/.*\[OUTPUT\] //' | grep -E '^tables:|^layouts:|^  [A-Z]|\[FAIL\]|Exception'
    BPGRAPH_PAKS=$ISLE_PAKS BPGRAPH_JMAP=$ISLE_JMAP BPGRAPH_AES=$ISLE_AES_KEY run_members
  fi
  BPGRAPH_PAKS=$ISLE_PAKS BPGRAPH_JMAP=$ISLE_JMAP BPGRAPH_AES=$ISLE_AES_KEY run BlueprintGraphGameTests |
    sed 's/.*\[OUTPUT\] //' | grep -E '^FAILED|^INCOMPLETE|pages:|problems:|locals:|interfaces:|definitions:|flags:|search:|macros:|clipboard:|\[FAIL\]|Exception'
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
  BPDUMP_PAKS=$paks BPDUMP_JMAP=$jmap BPDUMP_GAME=$game BPDUMP_AES=$aes BPDUMP_ASSET=$2 BPDUMP_OUT=$(realpath -m "$3") run BlueprintBytecodeDump | grep -E "\[FAIL\]|Exception" || wc -l "$3"
}

dotnet build FModel.Tests -c Release -v q -clp:ErrorsOnly
case ${1:-all} in
  samples) samples ;;
  game) game ;;
  dump) dump "$2" "$3" "$4" ;;
  widgets) widgets ;;
  exports) exports ;;
  members) members ;;
  *) samples; widgets; exports; members; game ;;
esac
