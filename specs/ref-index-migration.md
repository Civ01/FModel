# Moving the reference index from CUE4Parse to FModel

Written 2026-12-28. **Waiting (user): looked at again when FModel `dev` moves to a newer CUE4Parse.** Once done, move the result to `viewer-features-v1.md` (§1, §4, §7) and delete this file.

## Goal
`CUE4Parse/FileProvider/Vfs/AbstractVfsFileProvider.cs` goes back to upstream's version. Upstream changes that file often, and it was the only conflict in the merge of 2026-12-28. The ref-graph stays exactly as it is.

## Now
| Part | Where | Used by |
|---|---|---|
| `PackageRefIndex`: who imports what, in both directions, and which packages are in several archives | our own file in CUE4Parse | ref-graph, `tools/rgprof` |
| `GetPackageRefIndex()`: keeps the index, drops it when archives are mounted or unmounted (24 lines) | upstream's file | ref-graph, `tools/rgprof` |
| `ScanForPackageRefs()`: gets the asset's ID without loading it (2 lines) | upstream's file | Find References |

Everything the index reads is public in CUE4Parse, so it can live in FModel.

**The choice between A (Find References on our index) and B (upstream's) is settled:** Find References is upstream's again since 2026-12-28. It lists an asset once per archive, and that's right, because modders have to know which
archive to edit (user). Our index-based version hid that.

## Steps
1. Revert `AbstractVfsFileProvider.cs` to the version FModel `dev` uses. See first whether upstream's newer scan (`7f08cea3`) still loads the package. If it does, either keep our two lines or offer them upstream: without them
   Find References fails when no mappings are loaded, and takes about 40 ms instead of 2.
2. Move `PackageRefIndex.cs` to `FModel/Viewers/RefGraph`. Only the namespace changes.
3. New file there, `PackageRefIndexCache.cs` (no WPF): an extension method `GetPackageRefIndex()` that keeps one index per provider and drops it on the provider's
   `VfsMounted` and `VfsUnmounted` events. The ref-graph's and `rgprof`'s calls stay as they are, apart from a `using`.

About 35 new lines, none in upstream's files.

## Risks
- **The index gets outdated** if an event is missed. Both events are the ones used today; checked by loading and unloading archives with a ref-graph open.
- **Memory:** the cache must not keep a closed provider alive (`ConditionalWeakTable`).
- **Next CUE4Parse update:** `IoStoreReader.PackageIdIndex` is gone there. The index needs the same small change as in `52e36666`, then in FModel's copy. Undoing the revert
  (`ENVIRONMENT.md` §3) will conflict in these two files: take upstream's `AbstractVfsFileProvider.cs` and leave `PackageRefIndex.cs` deleted.

## Checks
1. Every package of The Isle and Wild Omission (62,585): the index gives the same references before and after, and Find References the same as the original CUE4Parse, archives included.
   Good to try by hand: `M_Vignette`, `T_Herrerasaurus_Adult_Pattern_5`, `CU_Dino_Foley_Wings_Membrane_Tiny_Leaves_Rustle` have users listed once for `pakchunk1` and once for `pakchunk2`.
2. Unit tests, `bp-tests.sh exports` (full chain uses the index), `rgprof` builds.
3. In FModel: ref-graph, Find References from the explorer, search and graph menus; again after unloading and loading an archive.
4. `git diff 158f7469 -- CUE4Parse/FileProvider` in CUE4Parse is empty.
