# Development environment (Claude cloud workspace)

How the Linux workspace for the FModel viewer work is set up, what's odd about it, and how to rebuild it if the VM is
suspended or purged. Fork-only file; not meant for upstream.

**Rebuild:** `tools/dev-env/setup.sh` (safe to re-run; each step checks whether it's already done), then
`ISLE_AES_KEY=0x… tools/dev-env/setup.sh games` for the test games. Details and reasons below.

## 1. The machine

| | |
|---|---|
| OS | Ubuntu 24.04, kernel 6.18, x86-64, running as **root** |
| CPU / RAM | 2 cores, 8 GB (no swap). An OOM kill happened once with FModel + a build running. |
| Disk | 252 GB volume, but only **~4–5 GB free**. Check `df -h /` before downloads. |
| GPU | none (no OpenGL: FModel's 3D viewers / Snooper can't be tested here) |
| Network | HTTPS through an agent proxy (CA bundle `~/.ccr/ca-bundle.crt`, notes `~/.ccr/README.md`). Package registries, GitHub, Steam CDN, WineHQ, SourceForge and Epic's CDN worked. A 403 from the proxy is a policy denial: don't retry it. |
| Missing | no `7z` binary: use `py7zr` (`python3 -I -c "import py7zr; py7zr.SevenZipFile(path).extractall(dir)"`). |

Uploads from the user arrive read-only in `/mnt/user-data/uploads/`. Treat archives as untrusted: extract each into
its own new, empty folder.

## 2. Folder layout

| Path | What |
|---|---|
| `/home/claude/fmodel` | Civ01/FModel clone (remote `github`). Branch `feature/bp-graph`, the only working branch: `feature/curve-viewer` and `feature/ref-graph` were deleted 2026-12-22, everything is in it. |
| `/home/claude/fmodel/CUE4Parse` | submodule → Civ01/CUE4Parse `feature/fmodel-viewers`. A separate clone is at `/home/claude/cue4parse` (remote `github`). |
| `/home/claude/fmodel/Snooper` | upstream submodule (3D preview). Its nested `CUE4Parse` stays deinitialized (unused). |
| `/home/claude/ueblueprintgraphviewer` | Civ01/UEBlueprintGraphViewer working clone (`feature/fmodel-core`, remote `github`), commit and push from here; then `git -C /home/claude/fmodel/UEBlueprintGraphViewer fetch /home/claude/ueblueprintgraphviewer feature/fmodel-core && git checkout FETCH_HEAD` to build FModel with it. |
| `/home/claude/src/jmap` | trumank/jmap (format + `jmap_dumper`); not re-cloned since the Dec 21 reset |
| `/home/claude/unrealengine` | Civ01/UnrealEngine (default branch = 5.8). Reference only; other versions via `gh api repos/Civ01/UnrealEngine/contents/<path>?ref=5.6`. |
| `/home/claude/tools/dd` | DepotDownloader build |
| `/home/claude/games/evrima/TheIsle/Content/Paks` | The Isle (evrima) dedicated server archives |
| `/home/claude/games/app2430930/ShooterGame/Content/Paks` | ARK: Survival Ascended dedicated server archives |
| `/home/claude/jmapz/` | jmaps: `TheIsle.jmap` (2026-10-30), `client/TheIsle_Client.jmap` (2026-12-17, use this one) |
| `/tmp/paks/Content/Paks` | user's small IoStore test paks ("Moadra" mod). **In /tmp.** Re-extract from the upload `/mnt/user-data/uploads/*-Content.7z` with `py7zr` into `/tmp/paks`. |
| `/tmp/wp12` | Wine prefix. **In /tmp: lost on purge**; `setup.sh prefix` recreates it. |
| `/home/claude/fmodel/specs/` | viewer spec and proposals. The claude.ai project has copies at the same paths: edit here first, then update the copy. |
| `/home/claude/docs/` | `ENVIRONMENT.md` as uploaded to the claude.ai project (repo file + §10) |

## 3. Repos, branches, pushing

- Forks (custom branches): Civ01/FModel, Civ01/CUE4Parse, Civ01/UEBlueprintGraphViewer. Reference: Civ01/UnrealEngine.
- Upstreams: `4sval/FModel` (`dev`), `FabianFG/CUE4Parse` (`master`), `glgen/UEBlueprintGraphViewer`.
- **Push access is per session.** A new session can read public repos, but pushing needs the repo attached to the
  session (the `add_repo` tool with push access, which the user may have to approve). Without it, pushes fail with 403.
- **Branch deletion is refused by the proxy (403)**, even with push access. Ask the user to delete branches on GitHub.
- Commit messages end with the attribution lines from the session's system reminder.
- Don't push the fork's `dev`: it triggers upstream's `qa.yml`, which needs upstream secrets and fails.

### Upstream sync (last done 2026-12-22: FModel `f0206ee3`, CUE4Parse `04ed2299`)
1. In `/home/claude/cue4parse`: `git fetch https://github.com/FabianFG/CUE4Parse <commit>` where `<commit>` is the CUE4Parse commit
   upstream FModel pins (`git ls-tree upstream/dev CUE4Parse`). Merge it into `feature/fmodel-viewers`, push to `github`, then fetch it into FModel's submodule and check it out there.
2. In FModel: `git fetch https://github.com/4sval/FModel dev:refs/remotes/upstream/dev`, then
   `git -c submodule.recurse=false merge --no-ff --no-commit upstream/dev`.
3. The only expected conflict is the CUE4Parse pointer: `git update-index --cacheinfo 160000,<merged sha>,CUE4Parse`.
   Init new submodules (`git submodule update --init <name>`), build, run the tests, samples and Isle run (§4), commit, push, check CI.
   Push CUE4Parse before FModel, or CI can't check out the submodule.
- Trial merges go in a throwaway `git worktree` first. Remove it after (`git worktree remove --force`, `git worktree prune`).

## 4. Building and tests

- .NET 10 SDK in `/opt/dotnet` (installed with `dotnet-install.sh --channel 10.0`; 10.0.404 / runtime 10.0.15 at the
  time). It isn't on PATH by default: `export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet`.
- **`export CUE4PARSE_SKIP_NATIVE=1` for local builds.** CUE4Parse otherwise runs cmake on its native submodules (ACL,
  Alembic, Imath, UsmapGen): slow, and the Linux natives aren't used by anything we test. Also needed when building an
  old CUE4Parse commit in a worktree, where the cmake step fails.
- Tests: `dotnet test FModel.Tests/FModel.Tests.csproj` (123 tests, ~35 s incl. build). Renders go to
  `FModel.Tests/bin/<config>/net10.0/TestResults/*-renders/`. `FModel.Tests` isn't in `FModel.slnx`.
- Blueprint graph game test (`BlueprintGraphGameTests`) is skipped unless pointed at a game. Against The Isle it opens all
  433 `BP_/WBP_/ABP_` packages, decompiles and renders all 717 graphs (~2 min, ~1 GB RAM):
  ```bash
  export BPGRAPH_PAKS=/home/claude/games/evrima/TheIsle/Content/Paks \
         BPGRAPH_JMAP=/home/claude/jmapz/client/TheIsle_Client.jmap BPGRAPH_AES=$ISLE_AES_KEY   # BPGRAPH_GAME defaults to GAME_UE5_6
  dotnet build FModel.Tests -c Release && dotnet FModel.Tests/bin/Release/net10.0/FModel.Tests.dll -class "FModel.Tests.BlueprintGraphGameTests"
  ```
  The game test also prints macro counts (`macros: …`), how often each readable flag shows on hover (`flags: …`; Dec 21:
  Native 10133, Static 6421 of 12920 nodes with function flags), what the clipboard export skipped, and a
  `FAILED <package> / <graph>` line per failure. Dec 21 2026 (game updated since Dec 17): 433 packages, 717 graphs, 679 clean, 38 with
  warnings, 0 failed, ~110 s. `ABP_Dinosaur`'s Event Graph (27k nodes) used to time out: macro matching was quadratic
  (List.IndexOf), 52 s → 3.4 s after the fix. A timed-out graph keeps running and holds the decompiler lock, so the
  next graph can time out too while it waits. The full detail of every graph's warnings goes to `TestResults/bp-problems.txt`
  (leftover `Temp_*` variables with their event, values and readers): start there to find missing macros. `BPGRAPH_LIMIT=N` caps the package count. It writes a 1:1 close-up PNG to `TestResults/bp-renders/`.
- Clipboard export vs the editor's own Ctrl+C text (`BlueprintClipboardSampleTests`, opt-in): the user's samples (v6,
  upload `*-BP_tests_v6.7z`) are in `/home/claude/samples/v6/{4.27,5.6}`: `NN_name.txt` + a cooked `Paks/` of
  `/Game/Mods/UEGraphExport/Actor` + `jmap/` (4.27 `Sandfox.jmap`, 5.6 `TheIsle_Client.jmap`). Writes
  `TestResults/bp-samples/<version>/report.txt` (matched nodes, every property/pin difference) and our export per graph
  (`ours.<graph>.txt`); `BPSAMPLES_DUMPGRAPH=1` also writes the decompiled graph (`graph.<graph>.txt`):
  ```bash
  export BPSAMPLES=/home/claude/samples/v6 BPSAMPLES_VERSION=4.27 BPSAMPLES_JMAP=/home/claude/samples/v6/4.27/jmap/Sandfox.jmap
  dotnet FModel.Tests/bin/Release/net10.0/FModel.Tests.dll -class "FModel.Tests.BlueprintClipboardSampleTests"
  ```
  Scores (Dec 21 2026): 4.27 225/237, 5.6 225/237. What can't match and why:
  - reroute Knots (compiled away); a Switch on Enum whose Selection is unwired or an Enum Literal node (both compile
    to a plain byte, MakeLiteralByte for the literal, so the enum is gone);
  - a Branch on a pure cast's bSuccess (same bytecode as an impure cast); a Set Members with no member pins shown
    (compiles to nothing);
  - 15_mixed: the editor's Assign node and a function-parameter getter come out as equivalent direct wiring.
  Problem details (stack traces, leftover variables) are in `BlueprintProblem.Detail`; FModel writes them to its log file.
- Macro patterns (`UEBlueprintGraphViewer/Macros/*.json`, all embedded): matched against the decompiled graph *before*
  macros are collapsed and temporaries cleared, so build new ones from that raw graph (`FunctionDecompiler` with
  `GlobalContext.IsParsingMacros = false` and `IsClearingTempVars = false`, then `BPGraph.ToMacro(nodes, title)` and
  `GraphJson.ToJson`). Rename the tunnel pins to the editor's pin names: the exporter maps macro pins by name when the
  pattern doesn't have all of them. `Gate.json` and `Do Once3`/`Do Once4` were made this way from the 4.27 samples;
  in the Do Once patterns the Start Closed Branch's Condition was then wired to a `Start Closed` tunnel input, so they
  match either setting and the value reaches the macro node. Patterns are tried largest first (Gate contains a Do Once
  shape).
  A macro whose entry Sequence is merged with the Sequence feeding it (Do Once on a While Loop's body) is handled at
  collapse time: the graph Sequence keeps its extra outputs and gets one output that runs the macro. Build such a
  pattern with that Sequence trimmed to the macro's own outputs.
- Submodule `UEBlueprintGraphViewer` (branch `feature/fmodel-core` of our fork): FModel references its
  `UEBlueprintGraphViewer.Core` project, which builds against FModel's CUE4Parse through `CUE4ParseDir`
  (`Directory.Build.props`). Its own nested CUE4Parse submodule is never needed: don't init it.
- FModel itself targets `net10.0-windows`. On Linux add `-p:EnableWindowsTargeting=true` to build or publish it.
- CI: `.github/workflows/fork-build.yml` runs on pushes to `feature/**`, `fix/**`, on PRs and manually.
  - Linux job: tests, uploads renders (`viewer-test-renders`).
  - Windows job: publishes `FModel.exe` (artifact `FModel-<branch>-<sha>`).
  - Checkout: top-level submodules, then `git submodule update --init --recursive CUE4Parse` (skips Snooper's nested CUE4Parse).
  - Check status: `gh run list -R Civ01/FModel -b <branch> -L 1`. A run takes ~8 min (tests ~4, Windows ~8, in parallel).

## 5. Running FModel under Wine

Used to reproduce crashes and to check UI and performance without Windows. Works for WPF, the viewers and asset loading.

### Setup (all in `setup.sh`)
- **Wine:** WineHQ `winehq-stable` 11 from `dl.winehq.org` (needs `dpkg --add-architecture i386`). Ubuntu's Wine 9
  aborts in its loader (`free(): invalid pointer`) in this VM.
- **Display:** `Xvfb :5 -screen 0 1600x900x24`. All coordinates below are for that size.
- **Prefix:** `WINEPREFIX=/tmp/wp12 WINEDLLOVERRIDES="mshtml=" wineboot -i`.
  - Keep Wine's `mscoree` enabled. Disabling it breaks loading IL-only DLLs such as `System.Runtime.dll`.
  - `wineboot` hangs on the Mono install prompt (`control.exe appwiz.cpl install_mono`): kill that process.
- **Fonts:** WPF hard-crashes without them (`FailFast` in `FontFamily.get_FirstFontFamily` /
  `TypefaceMap.MapUnresolvedCharacters`).
  - Put fonts in `/opt/wine-stable/share/wine/fonts` (Wine shows it as `C:\windows\Fonts`). Copying fonts into the
    prefix's real Fonts folder broke WPF's font fallback.
  - Microsoft core fonts (arial, courier, times, verdana) from `downloads.sourceforge.net/corefonts/*.exe` via `cabextract`.
  - `tools/dev-env/rename-fonts.py` copies Liberation Mono as "Consolas" and "Cascadia Mono" and Liberation Sans as
    "Segoe UI" (FModel's editor/log and UI fonts).

### Build and run
```bash
export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet
cd /home/claude/fmodel
dotnet publish FModel/FModel.csproj -c Release -r win-x64 --self-contained true -f net10.0-windows \
  -p:EnableWindowsTargeting=true -p:PublishSingleFile=false -o /tmp/fmpub-x      # ~250 MB, self-contained
export DISPLAY=:5 WINEPREFIX=/tmp/wp12 WINEDLLOVERRIDES="mshtml="
cd /tmp/fmpub-x && (wine FModel.exe > /tmp/fm-x.log 2>&1 &)
```
- Drive it with `xdotool` (`mousemove X Y click 1`, `type --delay 20 '…'`, `key ctrl+shift+f`) and look with
  `import -window root /tmp/shot.png` (`-crop WxH+X+Y` for a detail). **Screenshot before every click sequence**:
  positions change between builds.
- Logs: stdout (`/tmp/fm-x.log`) and `/tmp/fmpub-x/Output/Logs/FModel-Log-<date>.log`. Viewer lines start with
  `Ref-graph:` and `Viewer: slow frame`.
- Settings aren't saved when the process is killed, so the Directory Selector shows on every start.
- Stop with `pkill -f "fmpub-x/FModel.exe"`. Delete old publish folders: they're 250 MB each and the disk is small.

### Directory Selector and main window (1600×900, build `7b72c4c`)
- Startup takes 40–50 s. **Wait for the selector and take a screenshot before typing.**
- **Trap:** the selector's default Directory is `fortnite-live.manifest`. If the typed path misses the field and OK is
  clicked, FModel loads Fortnite's live manifest and downloads chunks from Epic's CDN into `Output/.data/chunks`
  (1.6 GB on 2026-12-16). Delete `Output/.data/chunks` and `Output/.data/manifests` if it happens.
- Directory field ≈ (826,471): click, `ctrl+a`, type `Z:\home\claude\games\app2430930\ShooterGame\Content\Paks`, Tab, check, then OK ≈ (852,574).
- Main window: update dialog close ≈ (1057,128), Archives "Load" ≈ (280,153) (≈25 px lower than before the upstream sync).
- Search: `ctrl+shift+f`, type, Enter; first result ≈ (480,211); right-click → Show Ref-Graph ≈ (552,339).
  Close the Search window afterwards (`xdotool search --name "Search For Packages" | head -1 | xargs xdotool windowclose`);
  left open it leaves a black redraw area.
- Ref-graph toolbar: Show ≈ (720,336), Depth ≈ (845,336), Circular ≈ (1045,360 before the sync; check), Radial next to it.

### The Isle in FModel under Wine (for the Blueprint graph)
FModel only saves settings on a clean exit, so seed them once:
1. Start FModel, in the Directory Selector type `Z:\home\claude\games\evrima\TheIsle\Content\Paks` in Directory,
   click UE Versions and type `GAME_UE5_6` + Enter, OK. Close the update dialog, then close FModel with the window's X
   (not `pkill`) so `AppSettings.json` is written.
2. Edit `/tmp/wp12/drive_c/users/root/AppData/Roaming/FModel/AppSettings.json` → `PerDirectory["Z:\\home\\…\\Paks"]`.
   The selector copies the *Fortnite* profile into it, so: `GameName` "The Isle", `IsManual` true, `Directories` [],
   `Endpoints[0]` (AES) `Url`/`Path` null, `Endpoints[1]` (mappings) `Overwrite` true and `FilePath`
   `Z:\home\claude\jmapz\client\TheIsle_Client.jmap`, `AesKeys` = `{"mainKey": "<ISLE_AES_KEY>", "dynamicKeys": []}`.
   Top-level `ReadScriptData` is Serialize Script Bytecode (the BP graph banner can turn it on).
3. Start again: archives show green (decrypted). Load ≈ (280,153). `ctrl+shift+f` → `BP_TestHuman` → right-click the
   result (480,211) → Show Blueprint Graph ≈ (566,367). Viewer toolbar: Graph combobox ≈ (750,336).
   The jmap takes ~2 s to load the first time (cached afterwards).

### Checking what FModel put on the clipboard
`xclip` (installed with `apt-get install xclip`) can't read Wine's clipboard ("target STRING not available"). Paste into
Wine's Notepad instead: `wine notepad &`, click into it, then Edit → Paste (Ctrl+V sent with xdotool often doesn't reach
it). Kill it afterwards with `pkill -f notepad.exe`.

### Known Wine-only noise
- `GLFW` / `WGL: Failed to create OpenGL context` (no GPU). ALSA errors (no sound card).
- `fixme:` lines from Wine.

## 6. Test data

### Games (DepotDownloader, anonymous Steam login)
- Build: `git clone https://github.com/SteamRE/DepotDownloader`, `dotnet publish … -o /home/claude/tools/dd`.
  Run with `DOTNET_ROOT=/opt/dotnet`.
- Download only archives: `-filelist paks.txt` with the line `regex:.*\.(pak|utoc|ucas|sig)$`.
  List a depot without downloading: `-manifest-only -dir <dir>`.

| Game | Command | Size | FModel settings |
|---|---|---|---|
| The Isle (evrima) server, Windows | `-app 412680 -beta evrima -depot 412681` | ~2 GB | `GAME_UE5_6`, AES key needed (`ISLE_AES_KEY`). 55k packages, 441 Blueprints. |
| ARK: Survival Ascended server | `-app 2430930 -depot 2430931` | ~4 GB (archives ~9 GB on disk) | Auto-detects "Fortnite / GAME_UE6_0"; archives load. Use `GAME_UE5_6`/`5_7` for anything beyond headers. 207k packages. `.pak` files log "unknown format"; the `.utoc` containers are fine. |

- Depot 412682 is The Isle's **Linux** server (1.5 GB) and 412683 another Windows one. The Linux one isn't useful for
  jmaps (see §8).
- The server archives don't contain the client's UI widget Blueprints, so calls on widgets can't be resolved
  ("failed to find function … in object", e.g. `RemoveFromParent`). The graph still renders with a warnings banner.

### jmap (engine reflection data, needed for the BP graph)
- Use `/home/claude/jmapz/client/TheIsle_Client.jmap` (client dump, 2026-12-17, 120 MB, UE 5.6, includes `interfaces`).
  It gives the same results as the Oct 30 server-era one against the server archives.
- FModel loads a jmap as its mappings file (Settings → mappings, local file, `.jmap` / `.jmap.gz`).

## 7. Profiling harnesses

- **`tools/rgprof`** (ref-graph): FModel's WPF-free viewer code against real archives. Modes are listed at the top of
  `Program.cs` (`survey`, `types`, `cycles`, `direct`, and `<asset> Dir:depth[:maxNodes[:r]]`).
  `dotnet run -c Release -- /home/claude/games/app2430930/ShooterGame/Content/Paks GAME_UE5_6 - types 400`
- **BP graph:** the opt-in `BlueprintGraphGameTests` (§4) decompiles, lays out and renders every Blueprint and prints
  counts; per-page decompile/layout times are in the viewer status bar and the `Blueprint graph:` log lines. The old
  standalone `bpprobe` (`/home/claude/work/bpprobe`, not in the repo) adds timing percentiles and memory.
- **Cold vs warm cache:** ARK's archives (~9 GB) don't fit in the page cache. The first header reads after other disk
  work cost ~150–180 ms each vs 2.2–2.7 ms warm (2026-12-17). Run a pass once to warm up, and never compare a cold run
  with a warm one. Under Wine the first type pass showed 35–66 ms per header for the same reason.
- Comparing CUE4Parse versions: put the old commit in a `git worktree`, build both with `CUE4PARSE_SKIP_NATIVE=1`.

## 8. Dumping a jmap (what does and doesn't work)

- `jmap_dumper` builds with `cargo build --release -p jmap_dumper` (Rust is in `~/.cargo`).
- Its Linux mode (patternsleuth) **only reads Windows `.exe` images running under Wine/Proton**. It can't dump a native
  Linux game ("no main module found").
- The Isle's Linux server: Unreal refuses to run as root (use a separate user). It also exits right after startup
  without Epic Online Services server credentials (`RequestExit(1)` after "Unable to initialize EOS platform").
- The Windows server under Wine would hit the same EOS exit. **Dump on Windows** and upload (the user did, 2026-12-17).

## 9. Issues and workarounds (summary)

| Problem | Workaround |
|---|---|
| `dotnet: command not found` | `export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet` |
| Build runs cmake for CUE4Parse natives / fails in an old worktree | `CUE4PARSE_SKIP_NATIVE=1` |
| Ubuntu Wine 9 aborts | WineHQ 11 |
| WPF FailFast in font code under Wine | fonts in Wine's virtual fonts dir + renamed Liberation fonts |
| IL-only DLLs fail to load under Wine | keep `mscoree` enabled, override only `mshtml` |
| `wineboot` hangs | kill the Mono install prompt |
| FModel downloads Fortnite | typed path missed the selector field; screenshot first |
| Black area after Search | close the Search window |
| Push 403 | repo not attached with push access this session (`add_repo`) |
| Branch delete 403 | not allowed from the session; user deletes on GitHub |
| `git status` shows `m Snooper` | Snooper's nested CUE4Parse got checked out: `git -C Snooper submodule deinit -f CUE4Parse` |
| Slow first header reads | cold page cache; warm up before measuring |
| Unreal server "refusing to run with root" | run as a separate user |
| No `7z` | `py7zr` |
| `xclip` can't read Wine's clipboard | paste into `wine notepad` (Edit → Paste) |
| Settings reset after `pkill` (e.g. Serialize Script Bytecode off again) | close FModel with the window's X to save settings |
