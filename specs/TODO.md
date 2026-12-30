# Viewer features: TODO

Everything that's open, in one place; replaces the old Backburner list in `viewer-features-v1.md` §8. This file lives in Civ01/FModel (`specs/`); the claude.ai project holds a copy. **Edit the repo file first**, then
update the copy. Finished items are removed here and described in the spec.

## Waiting for samples from the editor
Written from the engine source, not confirmed yet. Needed: the copied text and freshly cooked paks, 5.6 unless noted. v18 (2026-12-30) confirmed the rest. The first two differ from a confirmed node only in their class name, so there's no hurry.
- [ ] **Not Equal (Enum).** v18 has Equal (Enum) in 5.6 and Not Equal of bytes in 4.27.
- [ ] **Play Animation with Finished event** in a 5.6 widget, the one without "(legacy)" and without Time Range.
- [ ] **Add Component by Class** as one node. Shown as the compiler's Add Component plus Finish Add Component until then.

## Waiting for something else
- [ ] **FModel `dev` moves to a newer CUE4Parse:** run `git revert 54806a04` before the merge (`ENVIRONMENT.md` §3); our curve fixes stop being a difference then.
- [ ] **Reference index from CUE4Parse to FModel**, at the same time: `ref-index-migration.md` (user).
- [ ] **Widget preview: curtain rule.** "No texts or controls above" doesn't count lists, combo boxes and widgets drawn by C++ yet, so a page with a plain background and only a list on it, lying over another page, would
  lose its background. Wait for a real case (user). Fix: count those kinds in `WidgetPainter.IsContent`.
- [ ] **Plugin that pastes our copied graphs into the editor, compiles them and lists what broke:** only if testing by hand keeps finding problems (the user pasted several in 4.27 without any). The same goes for a paste helper for the editor
  (user, 2026-12-18), as long as the plain clipboard is enough.

## Backburner
To come back to, not scheduled.

**Ref-graph**
- [ ] **Option for the lines between neighbours** (user, 2026-12-30). Since then every reference between two drawn nodes is a line, also those that don't lead away from the root; the editor's Reference Viewer leaves them out. The option:
  draw them always (as now) or only while hovering one of the two nodes. For this session only, not saved. The status line should then say how many aren't drawn, as it does for graphs above 1,500 edges.
  Where: `RefGraphBuilder.Complete` adds these edges, so they can be marked there; `RefGraphScene` has separate paths for what's drawn and what only shows on hover already, and an "All edges" button for large graphs that this could join.
- [ ] **"Open Copy From ▸ pakchunk1 / pakchunk2"** in the node menu for assets in several archives (user, 2026-12-29). Open Asset always opens the copy the game reads.
- [ ] **Soft references** in the graph: put off (2026-11-19) until it's measured what reading them costs, as they aren't in the archives' headers of most versions.

**Blueprint graph**
- [ ] **Wider layout for big event graphs** (user, 2026-12-29). Events are laid out one below the other, so an event graph with many of them is a thin column: `BP_PlayerController` in The Isle has 116 events and is 7,391 wide and
  62,117 high, which fit-to-view shrinks to a line. Instead: several columns of events side by side, filled in order from top to bottom, as many as make the whole about as wide as the canvas. Fit-to-view would then show it up to about
  5 times larger. Events stay in one piece, and wires between events (few) get longer. No setting: it would simply be how big event graphs look; small ones and functions stay as they are.
- [ ] **Go to Definition: RepNotify variables** to their OnRep function, as the editor does.
- [ ] **Search in all functions** of the Blueprint: each has to be decompiled first. Would also let the member list say where a variable is used.
- [ ] **Native and Static on the hover card** are on most calls (10,133 and 6,421 of 12,920 nodes in The Isle): keep, or only with Verbose flags? (user, 2026-12-28: no big deal for now)
- [ ] **Shift-drag moves a node with everything wired to it:** `proposals.md` (user, 2026-12-21: not for now).
- [ ] **One jmap parse** shared by CUE4Parse and the decompiler, instead of two.
- [ ] **Macro drill-in:** opening a macro node to see what's inside.

**Curve viewer**
- [ ] **Curves of a Blueprint's timelines** without turning "Preview Worlds" off: FModel's 3D view of the Blueprint comes first and the curves don't show then. For example opened from the Timeline node in the Blueprint graph.

**Tables and member list**
- [ ] **Maps with structs as values in UE4 Blueprints** can't be read by CUE4Parse (Sandfox: `TimeOfDayColor` and two like it, 4 Blueprints and 3 lights placed in levels); the cell says so. Before 5.4 the asset only says "a struct", and CUE4Parse has to know which
  for those stored as plain bytes, such as colors. The Blueprint's own class says which. Tried on 2026-12-30: with 48 lines in CUE4Parse that read such a map again with that type, all 10 come out, and nothing else changes. Waiting for the user's OK.
- [ ] **Changed component values** show only what differs inside a struct, such as `LightingChannels (bChannel0=False)` without the other two channels. A set or map with entries removed would look too short, but no component in our games has one
  (27,970 looked at). Whole structs would be longer and hide what was changed, so probably best as it is.

**Widget preview**
- [ ] **Materials** beyond their main texture and color.
- [ ] **List entries:** the entry class drawn a few times.

## Not checked, for lack of a game or file
Worth a look when one turns up.
- [ ] **Ref-graph with UE4 and 5.0 to 5.2 IoStore games:** the index is only checked against the packages from 5.3 on (`bp-tests.sh refs`).
- [ ] **Color curves with adjustments** (`AdjustHue` and others): the strip follows the engine's formula, but none of our games has such a curve.
- [ ] **Two tables in one package:** a link to the second one opens the first.
- [ ] **Timespan values** read as dates ("0001.01.01-00.05.00" for 5 minutes): CUE4Parse has one type for both.
- [ ] **CSV of a string table in 5.8:** the editor's has a `DevNotes` column more, going by the source.
- [ ] **Curve classes made by a game itself:** without mappings they're unknown to CUE4Parse and don't open in the curve viewer, without a message.
- [ ] **Curves with thousands of keys** get slow to draw (made-up ones: 0.2 s per frame at 10,000 keys). The most seen in the smaller games is 53.
- [ ] **Converting an asset that can be opened but whose contents are damaged:** probably counted as queued, and only the export says what's wrong.
- [ ] **Find References with a damaged archive** probably fails, going by the code. It's FModel's own function; the ref-graph skips such an archive and says so.
