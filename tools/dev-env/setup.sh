#!/usr/bin/env bash
# Rebuilds the Linux workspace used for FModel viewer work: .NET SDK, tests, Wine + fonts to run FModel.exe,
# DepotDownloader + test games, helper repos. See ENVIRONMENT.md for why each step exists.
#
# Every step checks whether it's already done, so re-running on a live workspace is safe.
#   tools/dev-env/setup.sh                # everything except game downloads
#   tools/dev-env/setup.sh base wine      # only some steps
#   ISLE_AES_KEY=0x... tools/dev-env/setup.sh games   # also download the test games (~6 GB)
# Steps: base dotnet wine fonts prefix tools repos games
set -euo pipefail

HOME_DIR=/home/claude
DOTNET_DIR=/opt/dotnet
WINE_FONTS=/opt/wine-stable/share/wine/fonts
WINEPREFIX_DIR=${WINEPREFIX_DIR:-/tmp/wp12}
GAMES=$HOME_DIR/games
TOOLS=$HOME_DIR/tools
SRC=$HOME_DIR/src
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

log() { printf '\n== %s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }

step_base() {
  log "apt packages"
  local pkgs=(xvfb xdotool imagemagick cabextract fonts-liberation fonts-liberation2 gdb cmake clang)
  local missing=()
  for p in "${pkgs[@]}"; do dpkg -s "$p" >/dev/null 2>&1 || missing+=("$p"); done
  if ((${#missing[@]})); then apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "${missing[@]}"; fi
  python3 -c "import fontTools" 2>/dev/null || pip3 install -q --break-system-packages fonttools
  python3 -c "import py7zr" 2>/dev/null || pip3 install -q --break-system-packages py7zr   # no 7z binary here
}

step_dotnet() {
  log ".NET 10 SDK -> $DOTNET_DIR"
  if [[ -x $DOTNET_DIR/dotnet ]] && $DOTNET_DIR/dotnet --list-sdks | grep -q '^10\.'; then echo "present: $($DOTNET_DIR/dotnet --list-sdks | tail -1)"; return; fi
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$DOTNET_DIR"
}

step_wine() {
  log "WineHQ stable (Ubuntu's wine 9 aborts in this VM)"
  if have wine && wine --version | grep -q '^wine-1[1-9]'; then echo "present: $(wine --version)"; return; fi
  dpkg --print-foreign-architectures | grep -q i386 || dpkg --add-architecture i386
  mkdir -p /etc/apt/keyrings
  [[ -f /etc/apt/keyrings/winehq-archive.key ]] || curl -fsSL https://dl.winehq.org/wine-builds/winehq.key -o /etc/apt/keyrings/winehq-archive.key
  [[ -f /etc/apt/sources.list.d/winehq-noble.sources ]] || curl -fsSL https://dl.winehq.org/wine-builds/ubuntu/dists/noble/winehq-noble.sources -o /etc/apt/sources.list.d/winehq-noble.sources
  apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --install-recommends winehq-stable
}

step_fonts() {
  log "fonts in Wine's virtual C:\\windows\\Fonts ($WINE_FONTS)"
  # Put fonts here, NOT in the prefix's drive_c/windows/Fonts: that broke WPF's font fallback.
  if [[ ! -f $WINE_FONTS/arial.ttf || ! -f $WINE_FONTS/verdana.ttf ]]; then
    mkdir -p /tmp/corefonts/ttf
    for f in arial32 courie32 times32 verdan32; do
      [[ -f /tmp/corefonts/$f.exe ]] || curl -fsSL "https://downloads.sourceforge.net/corefonts/$f.exe" -o "/tmp/corefonts/$f.exe"
      cabextract -q -L -d /tmp/corefonts/ttf "/tmp/corefonts/$f.exe"
    done
    cp -n /tmp/corefonts/ttf/*.ttf "$WINE_FONTS/"
  else
    echo "core fonts present"
  fi
  python3 -I "$HERE/rename-fonts.py" /usr/share/fonts/truetype/liberation "$WINE_FONTS"
}

step_prefix() {
  log "Wine prefix $WINEPREFIX_DIR on Xvfb :5"
  pgrep -f "Xvfb :5" >/dev/null || { Xvfb :5 -screen 0 1600x900x24 >/dev/null 2>&1 & sleep 2; }
  if [[ -f $WINEPREFIX_DIR/system.reg ]]; then echo "present"; return; fi
  # mscoree must stay enabled (IL-only DLLs fail to load otherwise); only mshtml is disabled.
  # wineboot can hang on the Mono install prompt: kill that control.exe and setup continues.
  ( DISPLAY=:5 WINEPREFIX=$WINEPREFIX_DIR WINEDLLOVERRIDES="mshtml=" wineboot -i >/tmp/wineboot.log 2>&1 & )
  for _ in $(seq 1 60); do
    sleep 5
    pkill -f "appwiz.cpl install_mono" 2>/dev/null || true
    [[ -f $WINEPREFIX_DIR/system.reg ]] && ! pgrep -f wineboot >/dev/null && break
  done
  [[ -f $WINEPREFIX_DIR/system.reg ]] && echo "created" || { echo "wineboot did not finish, see /tmp/wineboot.log"; return 1; }
}

step_tools() {
  log "DepotDownloader -> $TOOLS/dd"
  if [[ ! -x $TOOLS/dd/DepotDownloader ]]; then
    mkdir -p "$TOOLS"
    [[ -d /tmp/DepotDownloader ]] || git clone -q https://github.com/SteamRE/DepotDownloader /tmp/DepotDownloader
    DOTNET_ROOT=$DOTNET_DIR $DOTNET_DIR/dotnet publish /tmp/DepotDownloader/DepotDownloader/DepotDownloader.csproj -c Release -o "$TOOLS/dd" -v q
  else
    echo "present"
  fi
  log "Rust (for jmap_dumper)"
  have cargo || [[ -x $HOME/.cargo/bin/cargo ]] || curl -fsSL https://sh.rustup.rs | sh -s -- -y --profile minimal
}

step_repos() {
  log "repos -> $HOME_DIR"
  if [[ ! -e $HOME_DIR/fmodel ]]; then
    git clone -q -o github -b feature/bp-graph https://github.com/Civ01/FModel "$HOME_DIR/fmodel"
  fi
  # CUE4Parse needs its native submodules; nested CUE4Parse copies in the others are never built (see ENVIRONMENT.md).
  git -C "$HOME_DIR/fmodel" submodule update --init Snooper UEBlueprintGraphViewer
  git -C "$HOME_DIR/fmodel" submodule update --init --recursive CUE4Parse
  # Working clones for commits to the two forks; FModel's submodules fetch from them.
  [[ -e $HOME_DIR/cue4parse ]] || git clone -q -o github -b feature/fmodel-viewers https://github.com/Civ01/CUE4Parse "$HOME_DIR/cue4parse"
  [[ -e $HOME_DIR/ueblueprintgraphviewer ]] || git clone -q -o github -b feature/fmodel-core https://github.com/Civ01/UEBlueprintGraphViewer "$HOME_DIR/ueblueprintgraphviewer"
  mkdir -p "$SRC"
  [[ -d $SRC/jmap/.git ]] || git clone -q https://github.com/trumank/jmap "$SRC/jmap"
  if [[ ! -d $HOME_DIR/unrealengine/.git ]]; then
    # Reference only. Blobless + sparse: the full repo is far too big for this disk.
    git clone -q --filter=blob:none --no-checkout -b release https://github.com/Civ01/UnrealEngine "$HOME_DIR/unrealengine"
    git -C "$HOME_DIR/unrealengine" sparse-checkout set Engine/Source/Runtime/Engine/Private/Curves Engine/Source/Runtime/Engine/Classes/Curves Engine/Build/Build.version
    git -C "$HOME_DIR/unrealengine" checkout -q release
  fi
}

step_games() {
  log "test games -> $GAMES (DepotDownloader, anonymous)"
  mkdir -p "$GAMES"
  echo 'regex:.*\.(pak|utoc|ucas|sig)$' > "$GAMES/paks.txt"
  local dd=$TOOLS/dd/DepotDownloader
  if [[ ! -d $GAMES/evrima/TheIsle/Content/Paks ]]; then
    DOTNET_ROOT=$DOTNET_DIR "$dd" -app 412680 -beta evrima -depot 412681 -filelist "$GAMES/paks.txt" -dir "$GAMES/evrima" | tail -2
  else echo "The Isle present"; fi
  if [[ ! -d $GAMES/app2430930/ShooterGame/Content/Paks ]]; then
    DOTNET_ROOT=$DOTNET_DIR "$dd" -app 2430930 -depot 2430931 -filelist "$GAMES/paks.txt" -dir "$GAMES/app2430930" | tail -2
  else echo "ARK present"; fi
  [[ -n ${ISLE_AES_KEY:-} ]] || echo "note: The Isle needs its AES key (ISLE_AES_KEY / project chat) to load."
}

steps=("$@")
((${#steps[@]})) || steps=(base dotnet wine fonts prefix tools repos)
for s in "${steps[@]}"; do "step_$s"; done
log "done"
