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
| `/home/claude/jmapz/` | jmaps: `server1228/IsleServer_28.12.2026.jmap` (**use this one**, same build as the archives), older: `client/TheIsle_Client.jmap` (2026-12-17), `TheIsle.jmap` (2026-10-30) |
| `/tmp/paks/Content/Paks` | user's small IoStore test paks ("Moadra" mod). **In /tmp.** Re-extract from the upload `/mnt/user-data/uploads/*-Content.7z` with `py7zr` into `/tmp/paks`. |
| `/tmp/wp12` | Wine prefix. **In /tmp: lost on purge**; `setup.sh prefix` recreates it. |
| `/home/claude/fmodel/specs/` | viewer spec, TODO and proposals. The claude.ai project has copies at the same paths: edit here first, then update the copy. |
| `/home/claude/docs/` | `ENVIRONMENT.md` as uploaded to the claude.ai project (repo file + §10) |

## 3. Repos, branches, pushing

- Forks (custom branches): Civ01/FModel, Civ01/CUE4Parse, Civ01/UEBlueprintGraphViewer. Reference: Civ01/UnrealEngine.
- Upstreams: `4sval/FModel` (`dev`), `FabianFG/CUE4Parse` (`master`), `glgen/UEBlueprintGraphViewer`.
- **Push access is per session.** A new session can read public repos, but pushing needs the repo attached to the
  session (the `add_repo` tool with push access, which the user may have to approve). Without it, pushes fail with 403.
- **Branch deletion is refused by the proxy (403)**, even with push access. Ask the user to delete branches on GitHub.
- Commit messages end with the attribution lines from the session's system reminder.
- Don't push the fork's `dev`: it triggers upstream's `qa.yml`, which needs upstream secrets and fails.

### Upstream sync (last done 2026-12-26: FModel `0c760dfd`, CUE4Parse `158f7469`)
1. In `/home/claude/cue4parse`: `git fetch https://github.com/FabianFG/CUE4Parse <commit>` where `<commit>` is the CUE4Parse commit
   upstream FModel pins (`git ls-tree upstream/dev CUE4Parse`). Merge it into `feature/fmodel-viewers`, push to `github`, then fetch it into FModel's submodule and check it out there.
2. In FModel: `git fetch https://github.com/4sval/FModel dev:refs/remotes/upstream/dev`, then
   `git -c submodule.recurse=false merge --no-ff --no-commit upstream/dev`.
3. The only expected conflict is the CUE4Parse pointer: `git update-index --cacheinfo 160000,<merged sha>,CUE4Parse`.
   Init new submodules (`git submodule update --init <name>`) and, if `git -C CUE4Parse submodule status` shows a `+`, update that one too; build, run all kinds of tests (§4), commit, push, check CI.
   Push CUE4Parse before FModel, or CI can't check out the submodule.
- **Follow the CUE4Parse commit FModel `dev` uses**, not CUE4Parse `master`, which is usually ahead (user, 2026-12-28). Else FModel's own code has to be adapted by us.
- `master` `49004c16` was merged on 2026-12-28 (`52e36666`, FModel `2fc1e7e7`) and taken back the same day (`54806a04`). **Before the next CUE4Parse merge run `git revert 54806a04` there**:
  git counts those 12 commits as merged and would leave them out otherwise. That also brings back our adaptation of `PackageRefIndex`. Needed then on the FModel side (see `2fc1e7e7`):
  - `FModProvider.TryLoadBank` and `ExtractBankSounds(FModReader)` are static. FModel `dev` will have its own fix; check that `FmodProvider` is still created first, its constructor reads the banks' key.
  - `SelectedOnlyExporter`: pass on `ResolveOutputPath(IExporter, ...)`. It has a default body, so nothing complains if it's missing.
  - `GameFile.Path` is built on every call, `IoStoreReader.PackageIdIndex` is gone, `ExportOptions.Directories` (a folder per kind of export) is new.
- Conflicts in `AbstractVfsFileProvider.ScanForPackageRefs`: take upstream's; ours only gets the ID from the entry instead of loading the package. It has to list an asset once per archive (user).
- Proof that "Find References" is unchanged: write its result for every package to a file before and after, and compare.
- The curve fixes are in upstream's `master` since 2026-12-28 (`9963e389`, #517), line for line the same as ours: at the next sync they're no longer a difference.
- `master` of our CUE4Parse fork is upstream's, only ever fast-forwarded. Its workflow "NuGet Push" publishes upstream's packages on the 1st of every month and can't log in from a fork (401 on 2027-01-01), so it's turned off in
  the fork's Actions settings since then (user). "Tests" is still on.
- Trial merges go in a throwaway `git worktree` first. Remove it after (`git worktree remove --force`, `git worktree prune`).

## 4. Building and tests

- .NET 10 SDK in `/opt/dotnet` (installed with `dotnet-install.sh --channel 10.0`; 10.0.404 / runtime 10.0.15 at the
  time). It isn't on PATH by default: `export PATH=/opt/dotnet:$PATH DOTNET_ROOT=/opt/dotnet`.
- **`export CUE4PARSE_SKIP_NATIVE=1` for local builds.** CUE4Parse otherwise runs cmake on its native submodules (ACL,
  Alembic, Imath, UsmapGen): slow, and the Linux natives aren't used by anything we test. Also needed when building an
  old CUE4Parse commit in a worktree, where the cmake step fails.
- Tests: see "Tests" below.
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
  - **Push sparingly:** every push starts a run (Linux + Windows). GitHub disabled Actions on the fork on 2026-12-22 after 30 runs in
    five weeks, 8 of them on Dec 21; only the user can re-enable it. Commit locally as often as useful, test locally, then push once
    when a piece of work is finished, docs included. For a docs-only push put `[skip ci]` in the commit message.
  - No run after a push: `gh workflow run fork-build.yml -R Civ01/FModel --ref <branch>`. HTTP 422 "Actions has been disabled" = see above.
  - Check status: `gh run list -R Civ01/FModel -b <branch> -L 1`. A run takes ~8 min (tests ~4, Windows ~8, in parallel).

### Tests

All in `FModel.Tests` (xunit v3; not in `FModel.slnx`). Ten kinds. `bp-tests.sh` ends with "all passed", or with a list of what failed and exit code 1; a test skipped because its data is missing counts as failed.

| Kind | Run | When | Good result |
|---|---|---|---|
| **Unit tests** | `dotnet test FModel.Tests -c Release` (~35 s with build) | every change; CI runs them on each push | 505 passed, 14 skipped (the opt-in ones) |
| **Editor samples** | `tools/dev-env/bp-tests.sh samples` (seconds) | decompiler, clipboard export or table text changed | graphs: 4.27 607/629, 5.6 618/636, 5.8 264/276; tables: 1792/1792 cells in 4.27 and 5.6, checked since 2026-12-30 (before, the count was only printed) |
| **Graphs of the small games** | `tools/dev-env/bp-tests.sh graphs` (~5 min) | decompiler changed | Wild Omission 34, Sandfox 1,512, all clean; Road Nations 28 (14 with warnings) and Lotto 14 (4), both without mappings; **0 of everything else** |
| **The Isle** | `ISLE_AES_KEY=0x… tools/dev-env/bp-tests.sh game` (~10 min, ~1 GB RAM) | same, and after an upstream sync | 2,280 graphs: 2,262 clean, 18 with warnings, **0 unopened, incomplete, failed or wrong** |
| **Widgets** | `tools/dev-env/bp-tests.sh widgets` (~1.5 min) | widget preview changed | 87 (Sandfox), 61 (Wild Omission) and 3 (Road Nations) drawn, 94 animations, **0 failed**; "not shown" only for widgets that aren't in the Blueprint; then look at the pictures |
| **Exports** | `tools/dev-env/bp-tests.sh exports` (~30 s) | ref-graph export changed, and after an upstream sync | per mesh format 125 selected, 125 exported, normally 157; 0 failed (glTF 25: no animations; the test insists on both, and on 25 assets per kind), 0 different (USD 1: `M_CowSkin`, texture not selected) |
| **References** | `tools/dev-env/bp-tests.sh refs` (~10 s; The Isle runs with `game`, 25 s) | ref-graph data, class reading or CUE4Parse's reader changed, and after an upstream sync | Wild Omission 4,812 packages with 3,240 imports, sample 5.6 18 and 31, 5.8 5 and 5, The Isle 55,435 and 269,664; **0 problems** |
| **Curves** | `tools/dev-env/bp-tests.sh curves` (~20 s; The Isle runs with `game`, 1 min) | curve viewer changed, and after an upstream sync | curves: Wild Omission 5, Sandfox 35, Road Nations 4, Lotto 4, 4.27 samples 6, The Isle 774; **0 problems** |
| **Tables** | `tools/dev-env/bp-tests.sh tables` (~30 s; The Isle runs with `game`, 1 min) | table viewer, layouts or member list changed, and after an upstream sync | tables, structs and enums / Blueprints: samples 10 / 6 and 10 / 5, Wild Omission 59 / 296, Sandfox 103 / 536, Road Nations 0 / 22, Lotto 0 / 21, The Isle 305 / 1,303; **0 problems**, 0 values that CUE4Parse can't read |
| **Members** | `tools/dev-env/bp-tests.sh members` (~1 min; The Isle runs with `game`) | member list changed, and after an upstream sync | 293 (Wild Omission), 485 (Sandfox) and 1,299 (The Isle) Blueprints, **0 problems, 0 unreadable cells**; inherited components with "Show all": 489, 2,087, 2,342; C++ defaults 17,770, 31,328, 107,506 |

The script without arguments runs all opt-in kinds. The unit tests need no game files. UI behavior (mouse, menus, WPF) isn't
covered by any of them: check that in FModel itself (§5).

**Unit tests, by file**

| File | Tests | Covers |
|---|---|---|
| `ViewerCoreTests` | 9 | axis ticks, fit, zoom around the cursor, pan, world/screen conversion, a kept place |
| `CurveEvaluationTests` | 56 | curve values before, between, on and after keys as in UE (linear, constant, cubic, weighted, cycle, oscillate). "Engine" tests: values from the engine's own code, compiled for 4.23 to 5.8 outside the repo. "Editor" tests: the user's 4.27 assets, cooked ones and editor pictures in `/home/claude/samples/curves427` (not in the repo) |
| `CurveRulesTests` | 50 | from asset to picture, on 41 made-up curves: the line is where the curve is and nowhere else, a dot on every key, the card has the asset's numbers, Fit uses the space; channels read by their number, unreadable ones named, color adjustments, the strip's color |
| `CurveSceneTests` | 7 | curve rendering and PNG export, hover on keys, what Fit frames |
| `RefGraphTests` | 47 | traversal by direction and depth, node cap, cycles, Expand, unresolved imports, column layout and its speed, hover and clicks, hover card and its line breaks, assets in several archives, type filter and Hide filtered, selection, full dependency chain and its question, what the export queue logs |
| `RefGraphRulesTests` | 41 | rules for any ref-graph, on random ones: every node within the depth is there, every reference is an edge or in a badge, nothing overlaps, Hide filtered stays connected to the root, everything counted is drawn; assets that can't be read say why and are tried again with other mappings |
| `SelectedOnlyExporterTests` | 2 | "Selected Only": what an exporter adds is ignored, which asset types need it |
| `RefGraphRadialTests` | 6 | radial layout: no overlaps, order, speed |
| `RefGraphCircularTests` | 10 | circular references, direct and full chain, counts for nodes that aren't drawn |
| `BlueprintGraphTests` | 96 | pin/node colors, hover text, Go to Definition, class data from other mappings than a jmap, pure or impure without flags, owners and flags, problem reports, selection and dragging, clipboard text per UE version, names of enum values, a decimal point on any Windows, nothing dropped by the layout, errors/timeouts/deep recursion caught |
| `BlueprintGraphSearchTests` | 26 | what a search term finds per filter, whole names in quotes, order of matches, moving the view to a match, outlines |
| `BlueprintNodeExpansionTests` | 30 | putting back nodes the compiler splits up: shared Select, `++`/`--`, Compare Int, Do Once, Do N, a call on an array of targets, Async Load Asset, Play Montage, Format Text, Get Data Table Row, Add Component; the compiler's temporaries told from placed Local variables; types for unknown variables; and cases that must be left alone |
| `BlueprintMembersTests` | 13 | member list: defaults that aren't stored, user variables and the compiler's, "Show all", C++ types, C++ defaults from a jmap (also .gz), unreadable parts |
| `TableRulesTests` | 28 | rules for any table, on made-up ones: every kind of value reads as in the editor, all columns are there, sorting and filtering any of them, what can't be read says so, what a class stores on top of its parent's value |
| `TableModelTests` | 20 | table viewer: CSV text per UE version (texts, references, numbers, escaping), cell text, enum names, what has details or can be opened, row handles, sorting, filter |
| `WidgetTests` | 40 | widget preview: canvas, boxes, grid, scale and size box, hidden widgets, render transform, wrapping, merged defaults, UI scale rule and curve, values of an animation and taking them back, own size or full screen, slot text on hover, brush color and opacity, curtains left out, faint covers and transparent widgets with "Hidden widgets", what the log says about missing images; fitting again after a resize |
| `TypeLayoutTests` | 5 | layout of Blueprint structs and enums: names, types, defaults, left-out `_MAX`, nested types loaded only when opened |

Renders go to `FModel.Tests/bin/<config>/net10.0/TestResults/*-renders/`.

**Editor samples** (`BlueprintClipboardSampleTests`)
- Decompiles the user's cooked sample Blueprints (`Actor`, `Actor2`, `Actor3`, `Widget`, `Widget2` (5.6 only), `GA_Test`), exports them, and compares it node by node with what the editor's own Ctrl+C
  gave for the same graphs. Data: v22, upload `*-BP_tests_v22.7z` (5.8 is from v8, the CSV from v10: copy them over), in `/home/claude/samples/v22/{4.27,5.6,5.8}`: `NN_name.txt`, the
  cooked `Paks/` (`/Game/Mods/UEGraphExport`) and `jmap/`. Not in the repo.
- **5.8 is a regression check only; new samples are needed just for 4.27 and 5.6** (5.8 has groups 01-17). Compared 2026-12-22: same decompiled graphs and
  score as 5.6; the only new thing in the editor's text is `PureState` on casts. (Pin tooltips differ too, but the editor writes
  those at random and we don't.)
- 5.x cooks need the game's `global.utoc/.ucas` next to them, or packages don't load.
- Groups: 01 print, 02 math, 03 variables, 04 flow (Branch, Switch, Select), 05 macros, 06 casts, 07 function graph, 08 self
  calls, 09 delegates, 10 input, 11 containers, 12 spawn/construct/widget, 13 timeline, 14 empty, 15 mixed, 16 structs,
  17 increment, Compare Int, loops with unwired pins, Play Montage, Async Load Asset, shared and nested Select, Format Text,
  18 AI Move To, Format Text with arguments, Async Load Class Asset, Download Image, 19 Get Data Table Row, AI task node, string table,
  20 nodes from macros placed in the graph: Local variable, Assign, SET by-ref, 21 the same with the variable read twice.
  From v13 (4.27 and 5.6): 14 widget: bound text, mouse and drag overrides, Create Drag & Drop, animation calls; 22 ability tasks, 23 Create Event, 24 interface calls, messages, event and function, 25 construction script.
  `14_*` and `24_interface_calls` belong to `Widget`, `22_*` to `GA_Test`, the rest to `Actor`. In 4.27 `14_widget_anim.txt` also has the interface calls, which were moved to a function afterwards.
  From v14: `14_widget_anim_events`: Animation Started/Finished event nodes, Play Animation with Finished event ("(legacy)" since 5.6), an event called by the animation itself. The number in such an event's function name can
  differ from the editor's text: it's renamed when cooked.
  From v16: 26 Equal (Enum), Select, Switch and ForEach over an enum, Byte to Enum; 27 math and comparisons; 28 For Loop with Break, Reverse for Each, DoOnce MultiInput; 30 a call on an array of targets. 10 now has Debug Key (also with Ctrl),
  legacy Input Action, an axis key and its getter, 17 has Do N.
  From v17: 26 and 27 redone in 5.6; 27 has 14 of UE5's operator nodes (`K2Node_PromotableOperator`), on numbers, vectors, objects and a Slate brush.
  From v18, in `Actor2`: 31 comparisons of enums (4.27: Not Equal of bytes, once with two different enums; 5.6: Equal (Enum)), 32 a key event with modifiers, Consume Input off and Execute when Paused, Get Input Axis Value, 33 replicated custom
  events. `14_widget_anim_events` now has Play Animation Time Range too; `14_widget_anim_events_56` (in `Widget2`) has UE 5.6's new one twice.
  From v19 (only 5.6 changed): 31 is Not Equal (Enum) now, twice; `14_widget_anim_events_56` has the new Play Animation with and without Time Range and the legacy Time Range one. Fewer nodes than in v18, so the total is lower; the same 18 don't match.
  From v20, in `Actor3`: 34 Add Component by Class, with a split transform, a variable and nothing. A variable's name ends in `\`, which the copied text has to escape.
  From v22, also in `Actor3`: 34 has a component with an Expose on Spawn variable too, 35 Flip Flop with Is A wired, 36 the ordinary Add Component (Static Mesh Component).
- `Widget` has two animations, `Empty` and `TestAnimation` (the button's opacity from 1 to 0): the only UE5 test for the widget preview's animations (`WIDGETS_PAKS=/home/claude/samples/v22/5.6/Paks`). The button is plain white there
  because the jmap is a dedicated server's, which leaves the engine's default widget styles empty.
- **Not in the samples:** Expose on Spawn variables on the ordinary Add Component node (from the engine source; on Add Component by Class they're confirmed), and setting an array element as `K2Node_VariableSetRef` (the format is from sample 20, where it sets a macro's variable); "Parent: …" calls, Resolve and Make Soft Reference, Ease and Get Subsystem (from the engine source, 2027-01-02). Everything else the exporter writes on its own rule is confirmed.
- **4.27's jmap has no Gameplay Abilities** (the game doesn't use them), so ability tasks can't be put back together there: 22 matches 13 of 16. Everything else in 14 and 22-25 matches completely in both versions.
- The cooks also hold the tables for `TableSampleTests` (run by the same script; no tables in 5.8): `DT_With_Struct`, `DT_With_Struct_V2`, `DT_Composite`
  (64 rows, 27 columns of every kind, structs three deep, texture `TXT` and sound `alarm` with their data), `ST_Test` (3 entries, Cyrillic), `ST_2000`. It
  reads everything the viewer can show and compares the CSV with the editor's export, `samples/v22/DT_with_struct.csv` (from 4.27; the test's `Known`
  lists the expected differences). Report: `TestResults/tables/<version>.txt`. In 5.6 `MemberVar_39` reads `None`: the sample's
  `global.utoc` has no Synthesis plugin, so its enum can't be resolved. `BP_Enum`'s entries were never renamed, so display name = internal name.
- Writes `TestResults/bp-samples/<version>/report.txt` (per group: nodes with no match and missing links; then every property and
  pin difference), our export (`ours.<graph>.txt`) and the decompiled graph (`graph.<graph>.txt`).
- The test fails when a version scores lower than the numbers in `Expected`, on nodes, differences or missing links, or when a graph breaks a rule below. When a score gets better, put the new numbers there. What can't match:
  - reroute Knots (compiled away); a Switch on Enum whose Selection is unwired or an Enum Literal node (both compile to a plain
    byte, so the enum is gone);
  - a Branch on a pure cast's bSuccess (same bytecode as an impure cast); a Set Members with no member pins shown (compiles to
    nothing);
  - 15_mixed: the editor's Assign node (to an ordinary variable) and a function-parameter getter come out as equivalent direct wiring;
  - 31 in 4.27: Not Equal of bytes on two values of the same enum, which compiles to the same as Not Equal (Enum); we write the latter;
  - 31 in 5.6: one getter wired to both inputs, which compiles to the same as two getters;
  - 20, 21: SET by-ref and Assign on an ordinary variable, with its getter (same bytecode as SET);
  - operators in 5.6 and 5.8 that were placed in 4.27 (such as in 02, 17, 28 and two in 27) keep their old node class through the upgrade, with the same bytecode; we write what 5.x places. They
    count as matched, with "class differs" in the report.

**Whole games** (`BlueprintGraphGameTests`: The Isle, and the four small ones)
- **What makes it fail** (`BlueprintGraphChecks`; since 2026-12-29, after `SFPlayerControllerBP` couldn't be opened and the test had counted it as "not a Blueprint"):
  - a Blueprint that can't be opened, a graph that fails or breaks off, copied text that is broken;
  - a warning other than "it isn't in the archives or mappings";
  - a node left out of the graph (except leftover getters, casts and empty Make Arrays), one with an exec input that nothing leads to, one whose output nobody reads, one that leads to itself, two wires on one exec output, a pure node that is there twice or isn't left of everything that uses it;
  - a function with bytecode that is shown nowhere, an event without a node, bytecode that is cut off, an asset CUE4Parse can only read half;
  - a definition that isn't found, with a jmap (nothing else knows C++ functions). One is allowed: Sandfox binds `FinishAttractMode`, which its class doesn't have.
- Checked against the decompiler from before: it fails in Sandfox, Road Nations, Lotto and The Isle, and names the lost nodes (256 lines in The Isle, on a run that used to pass).
- Opens every package that has a Blueprint (The Isle: 485; until 2026-12-29 only the ones called BP_, WBP_ or ABP_, which hid 11 broken graphs), decompiles, lays out and renders all graphs, builds every hover text and the
  clipboard text, and checks that text (balanced blocks, unique names, every link on both pins). Looks for the definition behind every node, for interfaces in every Blueprint that implements them (`interfaces:` line); "not found" in our own output means that the node says something wrong.
- Prints `UNOPENED`, `UNREADABLE`, `FAILED`, `INCOMPLETE` or `WRONG` with package and graph per failure, macro counts, how often each readable flag shows, and node types the clipboard
  export skipped. Dec 29 2026: `++` 24, `--` 9, Compare Int 2, Do Once 15, Flip Flop 5, For Each Loop 250, with Break 13, Reverse 1,
  For Loop 71, with Break 4, Is Valid 742, While Loop 13; skipped 29 casts, 1 Task Wait Delay.
- `TestResults/bp-problems.txt` has the full detail of every warning. The archives hold some packages twice, so 18 graphs with warnings are fewer different ones.
- `TestResults/bp-locals.txt` lists the graphs with Local variable or Assign nodes, with their event, values and readers. They're no problem by themselves, but **an engine macro or node we don't know yet would only
  show up there**: 4 graphs now: 2 with a macro of the game, the rest is explained in the spec, §5.9. If the number grows, look.
  `BPGRAPH_LIMIT=N` caps the package count.
- **Without a jmap:** `ISLE_JMAP=….usmap tools/dev-env/bp-tests.sh game` (the user's usmap, 2026-12-29; not in the repo). 2,269 clean, 11 with warnings, 0 incomplete, 0 failed.
- **Comparing two versions of the decompiler:** `/home/claude/work/gdump` (not in the repo) writes every graph with nodes, pins, types and wires to a text file; `run.sh isle|sf|wo <out> [mappings]`, `NOJMAP=1` cuts a jmap
  down to what a usmap has, `cmp.py` counts the graphs with the same nodes.
- **The user's client files** (`/home/claude/samples/isle-client`, 2026-12-29, not in the repo): Ultra_Dynamic_Sky and Ultra_Dynamic_Weather as FModel's JSON. Same functions and instruction counts as in the server's archives.
- A timed-out graph keeps running and holds the decompiler lock, so the next one can time out too while it waits.

**Widgets** (`WidgetSampleTests`)
- Draws every widget Blueprint of three games the user uploaded; the first two (2026-12-26), in `/home/claude/samples/widgets`: `Sandfox-WindowsNoEditor` (4.27; its jmap is the one in
  `samples/v10/4.27`) and `WildOmission` (**5.3**, with `Wild.jmap`). Both unencrypted, with game screenshots at 1920 × 1080. Neither paks nor screenshots go into the repo.
- Pictures: `TestResults/widgets/<project>/<name>.png`. It fails if one throws; whether it looks right needs eyes. Screenshots: Sandfox 1 `WGT_PressACanvas`,
  2 `MainMenuWidgetBP`, 3 `DisplayMenuWidgetBP` + `GlobalNavigationBP`, 5 `NavigationMapBP`, 6 `PauseMenuWidgetBP`; Wild Omission 1 `WBP_CraftingMenu`, 2 `WBP_PlayerHUD`.
- `samples/widgets/WBP_Title`: The Isle's title screen as saved properties plus four images (user, 2026-12-26), as the client archives are too large to share. The
  sample test can't read it.
- `WIDGETS_ONLY=<part of a name>` limits it, `WIDGETS_HOVER=x,y` adds a picture with outlines and the hover text, `WIDGETS_HIDDEN=1` draws hidden widgets too, `WIDGETS_SCREEN=3840x2160` another screen, `WIDGETS_ANIMATIONS=1` adds
  `<name>.<animation>.start.png` and `.end.png`.
- **Road Nations** and **Lotto 6/49** (`samples/widgets/RoadNations`, `/Lotto`; user, 2026-12-29, both free on itch.io): 4.26, unencrypted, load without mappings, no jmaps. Road Nations has 3 simple widgets, Lotto none. Better as
  Blueprint samples (28 and 14 graphs) for games without any mappings: `gdump` with `-` as mappings and `ALL=1`. itch.io's downloads can't be fetched from here (it checks for a human), so the user has to attach such files.

**References** (`RefIndexGameTests`, 2026-12-30, after a review of the ref-graph's tests for blind spots)
- For every package of a game: the index has it, and gives exactly the imports the package lists by name itself, in both directions; its class can be read; up to 200 of each convertible kind load for Convert.
  Names that aren't in the archives are only listed. Packages have that list of names since UE 5.3, so older games can't be checked this way.
- With the small samples also: the same archive twice plus one whose data is all zeros. The damaged one has to be named and may not hide the others.
- Not covered by any test: the views and view models (WPF), such as what a failure looks like in FModel. That "Show Ref-Graph" didn't open without mappings was only seen by trying it.

**Curves** (`CurveGameTests`, 2026-12-30, after a review as for the ref-graph): every curve asset of a game, also those inside Blueprints: all are offered in the viewer, no channel is missing, the keys are the asset's, and the rules
of `CurveChecks` hold for each (drawn pixel by pixel at three zooms, hovered key by key).

**Tables** (`TableGameTests`, 2026-12-30, after a review as for the ref-graph; it replaces a test that picked The Isle's tables by their file names and missed 47 of 201): every string and data table, struct, enum and
Blueprint of a game, found by class, compared with the JSON FModel shows for it.
- Rows, columns, members, entries and components are exactly the asset's. Everything the JSON says about a value is in its cell and its popup, also for the nearest parent's value.
- The CSV of a row reads back to its cells, sorting keeps all rows and orders numbers, the filter finds a row by any cell.
- What a class stores is only the difference to its parent, also inside structs, sets and maps: the parent's part has to be in the cell too. The JSON doesn't show that either.
- An asset read only in part is a problem. A value CUE4Parse can't read is counted, and its cell has to say so. None is left in our games since 2027-01-01; Sandfox had 4, maps of colors (`FPropertyTag.StructContainers.cs`, spec §1). If the number goes up after a merge, look there first.
  Checked by comparing all properties of every asset with and without the fix: only the 6 assets with those maps differ, out of 31,059 in Sandfox; none in the 4.27 samples, Road Nations, Lotto and Wild Omission.
- Checked with 39 deliberate mistakes, one at a time: all are caught, one of them (names of enum entries stored in a byte) only by The Isle. The tests from before caught 5 of 30.
- Not covered: the views and view models (WPF).

**Finding out why a graph is wrong**
1. `bp-problems.txt` or `bp-locals.txt` (or FModel's log) gives the event and bytecode offsets (`@123`).
2. `tools/dev-env/bp-tests.sh dump isle /BP_Name.uasset out.txt` writes the bytecode with the same offsets.
3. A fixed shape → a macro pattern (above). A shape that contains the user's own variables, or an engine node's hidden expansion
   (`UK2Node_…::ExpandNode` in the engine source) → a step in `Decompiler/NodeExpansions.cs`, with a unit test.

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
- Table viewer: add the samples as extra `PerDirectory` profiles in `AppSettings.json` (copy The Isle's, change `GameName`, `GameDirectory`, `UeVersion`
  (`0x5060000` = 5.6, `0x41B0000` = 4.27), the jmap path and a zero AES key) and set the top-level `GameDirectory`. Playing a sound ends in a
  `WasapiOut.set_Device` error here (no sound card); the player still opens with the sound loaded.
- Widget preview: same way, with the two games in `samples/widgets` (5.3 = `0x5030000`). A minimized Search window leaves a black area here: move it away
  (`xdotool windowmove <id> 3000 3000`).
- An endless loop shows as a black window with 100% CPU. Read WPF's code with `ilspycmd` (`dotnet tool install`) from the published DLLs.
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
   `Z:\home\claude\jmapz\server1228\IsleServer_28.12.2026.jmap`, `AesKeys` = `{"mainKey": "<ISLE_AES_KEY>", "dynamicKeys": []}`.
   Top-level `ReadScriptData` is Serialize Script Bytecode (the BP graph banner can turn it on).
3. Start again: archives show green (decrypted). Load ≈ (280,153). `ctrl+shift+f` → `BP_TestHuman` → right-click the
   result (480,211) → Show Blueprint Graph ≈ (566,367). Viewer toolbar: Graph combobox ≈ (750,336).
   The jmap takes ~2 s to load the first time (cached afterwards).

### Checking what FModel put on the clipboard
`xclip` (installed with `apt-get install xclip`) can't read Wine's clipboard ("target STRING not available"). Paste into
Wine's Notepad instead: `wine notepad &`, click into it, then Edit → Paste (Ctrl+V sent with xdotool often doesn't reach
it). Kill it afterwards with `pkill -f notepad.exe`.

### Known Wine-only noise
- FModel's message boxes stay white until something repaints them: `xdotool windowunmap <id>`, then `windowmap <id>`. Their buttons work anyway.
- After closing a dialog the main window has no keyboard focus: `xdotool windowfocus --sync $(xdotool search --name "^FModel \(" | head -1)`.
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
- Server builds have no texture pixels or sound data (checked 2026-12-25: 0 of 579 textures, 0 of 2,059 sounds), so texture or audio features can't be tested with them.
- The server archives don't contain the client's UI widget Blueprints, so calls on widgets can't be resolved
  ("failed to find function … in object", e.g. `RemoveFromParent`). The graph still renders with a warnings banner.

### jmap (engine reflection data, for the BP graph and the widget preview)
- Use `/home/claude/jmapz/server1228/IsleServer_28.12.2026.jmap` (the user's server dump, 2026-12-28, 115 MB, UE 5.6, includes `interfaces`). It fits the archives
  (Steam manifest of 2026-12-19). The client dump of Dec 17 is older than them: 3 graphs miss C++ members with it.
- After downloading newer archives, ask for a jmap of the same build: `/Script/…` members "not found" mean it's outdated.
- FModel loads a jmap as its mappings file (Settings → mappings, local file, `.jmap` / `.jmap.gz`).

## 7. Profiling harnesses

- **`tools/rgprof`** (ref-graph): FModel's WPF-free viewer code against real archives. Modes are listed at the top of
  `Program.cs` (`survey`, `types`, `cycles`, `direct`, and `<asset> Dir:depth[:maxNodes[:r]]`).
  `dotnet run -c Release -- /home/claude/games/app2430930/ShooterGame/Content/Paks GAME_UE5_6 - types 400`
- **BP graph:** `tools/dev-env/bp-tests.sh game` (§4) goes through every Blueprint; per-page decompile/layout times are in the viewer status bar and the `Blueprint graph:` log lines. The old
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
