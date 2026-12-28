# Moving the reference index from CUE4Parse to FModel

Written 2026-12-28. **Waiting (user, 2026-12-28): looked at again when FModel `dev` moves to a newer CUE4Parse**, then A, B or something else gets decided. Once done, move the result to `viewer-features-v1.md` (§1, §4, §7) and delete this file.

## Goal
`CUE4Parse/FileProvider/Vfs/AbstractVfsFileProvider.cs` goes back to upstream's version (ours: 30 lines added, 13 removed). Upstream changes that file often, and it was
the only conflict in the merge of 2026-12-28. The ref-graph stays exactly as it is.

## Now
| Part | Where | Used by |
|---|---|---|
| `PackageRefIndex`: who imports what, in both directions, from the container headers | our own file in CUE4Parse | ref-graph, `tools/rgprof`, Find References |
| `GetPackageRefIndex()`: keeps the index, drops it when archives are mounted or unmounted | upstream's file | ref-graph, `tools/rgprof`, Find References |
| `ScanForPackageRefs()`: rewritten to ask the index | upstream's file | Find References |

Everything the index reads is public in CUE4Parse, so it can live in FModel.

## The same in A and B
1. Revert `AbstractVfsFileProvider.cs` to the version FModel `dev` uses.
2. Move `PackageRefIndex.cs` to `FModel/Viewers/RefGraph`. Only the namespace changes.
3. New file there, `PackageRefIndexCache.cs` (no WPF): an extension method `GetPackageRefIndex()` that keeps one index per provider and drops it on the provider's
   `VfsMounted` and `VfsUnmounted` events. The ref-graph's and `rgprof`'s calls stay as they are, apart from a `using`.

## A: Find References keeps using our index
- `PackageRefIndexCache` also gets `FindReferences(asset)`, the code that's in `ScanForPackageRefs` now.
- One line changes in upstream's `CUE4ParseViewModel.FindReferences`: `Provider.ScanForPackageRefs(entry)` becomes `Provider.FindReferences(entry)`.

## B: Find References goes back to upstream's
- Nothing else to do: `ScanForPackageRefs` is upstream's again, and FModel's line stays as upstream has it.

## Difference
| | A | B |
|---|---|---|
| What the user sees | as now | a package stored in two archives is listed twice |
| Same list as the ref-graph (depth 1, Referencers) | yes | yes, apart from those second copies |
| Time per search, The Isle | instant; 0.1-0.3 s for the first one, which builds the index | about 40 ms; about 4 ms once FModel uses CUE4Parse's newer scan (`7f08cea3`) |
| Our lines in upstream's files | 1 in FModel | none |
| Upstream improves its search | we don't get it | we get it |
| New code of ours | about 50 lines | about 35 lines |

Compared on 578 packages of The Isle: both find the same packages; for 26 of them B lists at least one twice.
Example: `ATT_Omniraptor_MaxOxygen` is used by `DT_OmniraptorAttributeCurves`, which is in `pakchunk1` and `pakchunk2`: 1 entry with A, 2 with B.
More to try in an FModel without our changes (server archives; both the CUE4Parse of FModel `dev` and the newer one do it): `M_Vignette` → `MI_Vignette_Previewer`,
`T_Herrerasaurus_Adult_Pattern_5` → `DT_SkinDataList`, `CU_Dino_Foley_Wings_Membrane_Tiny_Leaves_Rustle` → `BP_Ptero_JumpScare`. Each has one user, listed twice.

**Recommendation: A**, because nothing changes for the user and it costs one line. B is the choice if having no change in upstream's code matters more than the double entries.

## Risks
- **The index gets outdated** if an event is missed. Both events are the ones used today; checked by loading and unloading archives with a ref-graph open.
- **Memory:** the cache must not keep a closed provider alive (`ConditionalWeakTable`).
- **Next CUE4Parse update:** `IoStoreReader.PackageIdIndex` is gone there. The index needs the same small change as in `52e36666`, then in FModel's copy. Undoing the revert
  (`ENVIRONMENT.md` §3) will conflict in these two files: take upstream's `AbstractVfsFileProvider.cs` and leave `PackageRefIndex.cs` deleted.

## Checks
1. Every package of The Isle and Wild Omission (62,585): the index gives the same references, in the same order, before and after. For A that is Find References itself; for B compare
   Find References with the original CUE4Parse. A trial of A outside the repo found the same packages everywhere (2026-12-28; order not compared yet).
2. Unit tests, `bp-tests.sh exports` (full chain uses the index), `rgprof` builds.
3. In FModel: ref-graph, Find References from the explorer, search and graph menus; again after unloading and loading an archive.
4. `git diff 158f7469 -- CUE4Parse/FileProvider` in CUE4Parse is empty.
