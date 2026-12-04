# StorySync v4 — patch note: EntityPool parallel-mode branch (APPLIED)

**Status: applied to `RageCoop.Client/Sync/EntityPool.cs` in the
Draythianna clone tree on 2026-12-03, in clearly marked `// v4:`
sections. Nothing else in EntityPool.cs was touched.**

**REVIEW-VERIFIED ONLY — NOT COMPILED.** `RageCoop.Client.dll` cannot
be built on this Linux VM (it needs NuGet packages + Fody), so this
patch was verified by reading only, exactly like the v3 gate: the
edits are condition-guard additions on existing `if` statements plus
one comment block, using only methods that already exist
(`MissionGateV3.IsParallelOffsetModel`, `MissionGateV3.ParallelActive`)
and types already in scope. The first Windows build of
`RageCoop.Client.dll` must confirm it compiles. Do NOT claim it
compiles until that build passes.

Line numbers refer to `EntityPool.cs` as read on 2026-12-03 (990
lines before the patch, 1030 after — the v3 gate was already applied
in this tree).

---

## 1. What changes, and why

In parallel mode (StorySync v4) the non-host runs a second live
instance of the mission. Its player-driven mission vehicles (the
offset set: armenian1 `ninef2` / `rapidgt2` / `buffalo`, tonya1-5
`towtruck`) must SYNC to the host after the offset enforcer moves
them — that is the whole point of offsetting instead of shadowing.
But the v3 pickup filter treats every mission-flagged handle on a
non-host as a shadow/delete candidate, so without a v4 branch the
offset cars would be hidden (or deleted in rogue mode) the tick they
spawn, and offsetting would be pointless.

The v4 branch, at each gate site: **offset-model vehicles pass through
to normal sync pickup; everything else keeps the v3 shadow behaviour.**
Peds (Lamar, Simeon, Jimmy, cops) + recording-driven vehicles
(`police3`, tanker, chase traffic) are not in the offset set, so they
take the existing v3 path unchanged.

`DELETE_ALLOWED` is UNCHANGED: deletion is still only for rogue local
missions (`!SharedMissionActive && LocalMissionActive &&
!IsMissionHost`, plus the grace period). Parallel mode does not widen
deletion anywhere. The two cleanup-site guards below are explicitness
only — while a shared mission is active `IsDeleteAllowed` is already
false, so nothing there could delete an offset vehicle — but the
exemption documents that offset models always pass through, at every
gate site.

The per-entity parallel decisions inside the gate itself live in
`MissionGateV3.cs` (also patched for v4, both copies — the Draythianna
tree file and the `StorySync/Client/` prototype copy, kept identical):
`TryShadowAtPickup` returns false without recording the entity for
offset models, and `Sweep` un-shadows offset models shadowed before
parallel mode activated and drops them from the unmatched set.

---

## 2. The patch (4 gate sites + 1 comment)

| Site (line, after patch) | Change |
|---|---|
| Ped pickup filter, ~L548 | Outer `if` gains `&& !MissionGateV3.IsParallelOffsetModel(p.Model.Hash)` — the whole v3 block is skipped for offset models, which fall through to `Add()` and sync normally. Peds are never in the offset set, so this changes nothing for them; the guard is identical at both pickup sites for symmetry. |
| Vehicle pickup filter, ~L704 | Same guard with `veh.Model.Hash` — this is the decisive site: the repo cars / tow truck pass through to sync instead of being shadowed. |
| Already-synced ped cleanup, ~L635 | Condition gains `&& !MissionGateV3.IsParallelOffsetModel(c.MainPed.Model.Hash)` (explicitness only — see §1). |
| Already-synced vehicle cleanup, ~L805 | Condition gains `&& !MissionGateV3.IsParallelOffsetModel(v.MainVehicle.Model.Hash)` (explicitness only — see §1). |
| Shadow sweep call, ~L878 | Comment only — the call is UNCHANGED. The parallel decisions inside the sweep live in `MissionGateV3.Sweep` (v4). |

No other line of `EntityPool.cs` was changed. `RemovePed` /
`RemoveVehicle` still delete the game entity (no detach path — the
v3 DETACH-GAP stands). `IsMissionEntity` is unchanged.
`BuildHostRemoteSnapshots` is unchanged. The `IsMissionHostByEitherGate`
host guard is unchanged (the host's own mission vehicles were never
gated and still are not).

---

## 3. What was verified by reading

- Each guard calls only `MissionGateV3.IsParallelOffsetModel(int)`,
  which exists in the patched `MissionGateV3.cs` (public static, never
  throws, returns false when parallel mode is off — so with
  `ParallelActive == false` every guard is a no-op and v3 behaviour
  is bit-identical).
- `p.Model.Hash` / `veh.Model.Hash` / `c.MainPed.Model.Hash` /
  `v.MainVehicle.Model.Hash` are the same property reads the
  surrounding v3 code already makes (`LocalCandidate` construction at
  the pickup sites reads `p.Model.Hash` / `veh.Model.Hash`), so no new
  member is referenced.
- The pickup-site guards sit on the OUTER `if` (not inside the v3
  branches), so skipping the block falls through to the existing
  `Add(new SyncedPed(p))` / `Add(new SyncedVehicle(veh))` — the
  vehicle is picked up for sync on the same tick the offset enforcer
  moves it. The soft-limit checks below the gate still apply.
- The cleanup-site guards sit on the outer condition, so an exempt
  entity skips the whole cleanup block and falls through to the normal
  outgoing sync below — identical to the v3 shared-mode fall-through.
- The sweep call site is a comment only; no code path changed there.
- No `using` added, no new type referenced, no signature changed.

## 4. What is deliberately NOT changed in EntityPool.cs

- The v3 shadow matcher, the grace period, and the DETACH-GAP
  (pre-lock locals left syncing) are untouched.
- Ambient / proximity spawning is untouched: the v4 guards only ever
  run on mission-flagged handles, same as v3.
- No server change is needed for the gate (same as v3).
- No new EntityPool helper was needed: the offset set is consulted
  through `MissionGateV3.IsParallelOffsetModel`, which reads the state
  `ParallelMissionClient` pushes via `UpdateParallelState`.

---

## 5. Windows test notes (for the F5/F6/F13 tests)

- F5 (offsetting): with the patch, the non-host's repo cars must
  appear in the host's game (synced) at the offset position (~5 m
  lateral), NOT hidden. If a repo car is invisible on the host, the
  v4 guard is not firing (check `MissionGateV3.ParallelActive` and
  the offset hashes in the log) — or the v3 matcher shadowed it
  before parallel mode activated (check the Sweep un-shadow path).
- F6 (ped shadowing): Lamar / Simeon / Jimmy must still be hidden
  locally on the non-host (v3 path, unchanged). If a ped is visible
  twice, the v4 guard is over-firing (a ped model hash colliding
  with the offset set — the offset set is vehicle models only, so
  this would mean a hash bug, not a logic bug).
- The 1-frame overlap question (FULL-INTEGRATION §5.2 item 5) is
  unchanged by this patch: the pickup filter and the offset enforcer
  both run on the tick, so the window is still ~1 frame. The patch
  does not close it; test F5 decides whether it matters.
- Lamar's car during the chase: it is an offset-model vehicle that
  becomes recording-driven. The enforcer stops touching it (driver
  seat occupied) and this patch passes it through to sync, so the
  chase shows TWO Lamar cars ~5 m apart following the same
  recording. That is the v4 letter (offset models pass through);
  test F13 decides whether it needs a choice-aware shadow rule.
