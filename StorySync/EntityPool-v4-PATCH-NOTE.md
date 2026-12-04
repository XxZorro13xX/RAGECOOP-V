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

---

## 6. v4.2 addendum — protected parked personal car (2026-12-03)

The parked personal car is now marked a mission entity by
SpawnParking (so the game will not ambient-despawn it within seconds
of spawn — Dec 3 test 2, rig's car vanished from the street slot).
A mission-flagged car would normally be gate-deleted / shadowed /
soft-limit-deleted, so three guard sites in this file now skip
handles registered as protected in `MissionGateV3`
(`ProtectVehicle` / `IsProtectedVehicle`, registered by SpawnParking
after the parking pass and on respawn, unregistered on disconnect):

1. **Vehicle pickup, gate-delete branch** (the
   `!IsMissionHostByEitherGate && IsMissionEntity(...)` block): after
   the SharedMissionActive shadow branch, a protected handle
   `continue`s — never deleted by the gate, never synced either.
   (During a rogue local mission this is the only case
   `IsDeleteAllowed` is true, so without this the gate would delete
   the player's own parked car while the rogue guard terminates the
   mission.)
2. **Vehicle pickup, soft-limit branch** (`WorldVehicleSoftLimit`,
   RandomAmbient / RandomParked): a protected handle is exempt from
   the count-based delete.
3. **Already-synced cleanup** (the `SharedMissionActive ||
   LocalMissionActive` block): a protected handle is exempt from the
   condition, so a car that was picked up before it was flagged
   (between connect and the parking pass) keeps syncing instead of
   being removed when a local mission goes active.

`MissionGateV3.TryShadowAtPickup` and the sweep refuse protected
handles too (see `MissionGateV3.cs`), and `WorldThread.ChangeTraffic`
skips them in its traffic-off vehicle sweep. All four guards are
condition additions only, using the new `MissionGateV3`
registry methods; nothing else in this file was touched.

**REVIEW-VERIFIED ONLY — NOT COMPILED** (same as the v4 patch
above): `RageCoop.Client.dll` cannot be built on this Linux VM.
The first Windows build of `RageCoop.Client.dll` must confirm these
three sites compile. Do NOT claim they compile until that build
passes.

## 7. v4.3 addendum — remote offset-model vehicles have no visible entity (2026-12-03)

Not an EntityPool change — it lives in
`RageCoop.Client/Sync/Entities/Vehicle/SyncedVehicle.cs`
(`Update()`), recorded here because it is the same parallel-mode
duplication problem the gate sites above address. Dec 3 test 3 run 1:
the rig saw a SECOND tow truck at the impound — his local one
(offset 5 m, which he drives) plus the host's synced one. The
local tow truck is an offset model, so the gate never shadows it;
the remote one is a normal synced vehicle, so `Update()` created
a `MainVehicle` for it. Fix: `Update()` returns early (no
`MainVehicle` created, no `DisplayVehicle()`) for a REMOTE vehicle
(`!IsLocal`) whose model is a parallel offset model
(`MissionGateV3.IsParallelOffsetModel(Model.Hash)`). The
`SyncedVehicle` stays in the pool (position updates still flow, so
the gate's remote snapshots still see it). If a `MainVehicle` was
already created (e.g. before parallel mode activated) it is hidden
(`IsVisible = false`) and restored when the filter stops applying
(new `_parallelOffsetHidden` flag). Symmetric both directions
(also hides the rig's truck on the host; applies to armenian1's
offset cars). KNOWN LIMITATION: the attached target car is still
synced (vehicle sync carries no attachment parent), so the host's
towed car may still be visible on the rig behind the hidden truck.

**REVIEW-VERIFIED ONLY — NOT COMPILED** (same as the v4 / v4.2
edits above): `RageCoop.Client.dll` cannot be built on this Linux
VM. The first Windows build of `RageCoop.Client.dll` must confirm
this compiles. Do NOT claim it compiles until that build passes.
Windows gate: PARALLEL-MODE.md §5 test D-24 (one tow truck at the
impound, both machines).
