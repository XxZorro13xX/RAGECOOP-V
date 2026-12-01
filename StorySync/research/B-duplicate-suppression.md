# B — Suppressing duplicate local mission entities without deleting the ones the mission needs

Research for StorySync v3 (shared missions). Design only — no prototype code was written,
nothing was pushed. Conventions used below:

- **VERIFIED-HERE** — read in the code (or by reflection against the bundled SHVDN3 3.7.0.188)
  during this research.
- **NEEDS-WINDOWS-TEST** — a claim that can only be settled by a live Legacy playtest; the
  exact test is named where it matters.

Files read: `StorySync/README.md`, `StorySync/Shared/StorySyncEvents.cs`,
`StorySync/Client/MissionSyncClient.cs`, `StorySync/Server/MissionSyncServer.cs`,
`RageCoop.Client/MissionGate.cs`, `RageCoop.Client/Sync/EntityPool.cs`,
`RageCoop.Client/Sync/Entities/SyncedEntity.cs`,
`RageCoop.Client/Sync/Entities/Ped/SyncedPed.cs` (+ `SyncedPed.Members.cs`),
`RageCoop.Client/Sync/Entities/Vehicle/SyncedVehicle.cs`,
`RageCoop.Client/Networking/Receive.cs` (PedSync/VehicleSync),
`RageCoop.Client/Networking/Send.cs`, `RageCoop.Client/Util/Util.cs`,
`RageCoop.Core/Packets/PedSync.cs`, `RageCoop.Core/Packets/VehicleSync.cs`,
`RageCoop.Server/Networking/Server.EntitySync.cs`,
`RageCoop.Server/Scripting/ServerEntities.cs`, `RageCoop.Server/Settings.cs`,
`RageCoop.Client/Main.cs` (tick path). SHVDN surface verified by reflection against
`RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll`.

## Verdict up front

The distinction **can** be made reliably for the partition that matters — *locally spawned*
vs *host-synced* — using signals already in the code. The *duplicate* judgement itself (is
this local entity a copy of that remote one?) is **heuristic** (model + position + heading),
but its failure mode can be made harmless: in shared-mission mode the action is never
deletion, only *don't-sync + hide*, and hiding is reversible — if the matched remote copy
goes away, the local copy is un-hidden. So a false positive costs a temporarily invisible
ped/car, never a failed mission.

The load-bearing assumption is one native behaviour: on a non-host,
`IS_ENTITY_A_MISSION_ENTITY == true` implies "spawned by the local mission script, not a
host-synced copy", because RAGECOOP never marks anything as a mission entity.
**NEEDS-WINDOWS-TEST** (test T1 below) — everything else in this design stands on it.

## 1. Identity: what distinguishes host-synced from locally spawned

### 1.1 The partition that already exists

`EntityPool.DoSync()` runs every script tick (`Main.OnTick` → `EntityPool.DoSync()`,
VERIFIED-HERE `RageCoop.Client/Main.cs:140`) and scans `World.GetAllPeds()` /
`World.GetAllVehicles()`. Every entity in the world falls into exactly one of two buckets:

- **Handle already in the pool** (`PedsByHandle` / `VehiclesByHandle`) — it is already
  owned by sync, either remote (arrived over the network) or local (picked up earlier).
  The pickup loop skips it. This is the primary, exact partition.
- **Handle not in the pool** — a brand-new local game entity the sync layer has never
  seen. It can only have been spawned locally (by the game's population/mission systems
  or by RAGECOOP itself — and RAGECOOP-created entities are added to the pool the moment
  they are created, so a *new* unseen handle is never a RAGECOOP remote representation).

### 1.2 Signals, ranked by reliability

| # | Signal | Where it lives | Reliability | Notes |
|---|--------|----------------|-------------|-------|
| 1 | **Pool membership by handle** (`PedsByHandle` / `VehiclesByHandle`) | `EntityPool.cs`, pickup loops | **Reliable** | Exact. A remote entity's local representation is registered here the moment `Receive.PedSync` / `VehicleSync` creates it (`new SyncedPed(packet.ID)` / `new SyncedVehicle(packet.ID)`, VERIFIED-HERE `Receive.cs:313,366`), so the pickup loop can never mistake it for a new local entity. |
| 2 | **`IS_ENTITY_A_MISSION_ENTITY`** (native `0xA7B270912999B3C`, VERIFIED-HERE in SHVDN enum) | `EntityPool.IsMissionEntity()` wrapper, already used by v2 | **Reliable, given §1.3** | Answers "is this a mission entity". On a non-host it can only be true for entities the local mission script owns (see §1.3). Fail-open on native error (v2 wrapper returns false). |
| 3 | **`SyncedEntity.OwnerID` / `IsLocal`** (`IsLocal` ⇔ `OwnerID == Main.LocalPlayerID`, VERIFIED-HERE `SyncedEntity.cs`) | `SyncedEntity.cs`, packets (`PedSync.OwnerID`, `VehicleSync.OwnerID`) | **Reliable for "who syncs it", NOT for spawn origin** | Remote entities carry the host's player ID; local pickups carry `LocalPlayerID`. But ownership is mutable: `Send.cs` reassigns `veh.OwnerID = Main.LocalPlayerID` when a local ped drives a remote vehicle (driver takeover). So `IsLocal` can flip after the fact — never use it as proof of where an entity came from. |
| 4 | **Spawn origin (RAGECOOP-created vs script-created)** | `Util.CreatePed` / `Util.CreateVehicle` (`Util.cs`) | **Reliable by construction** | Remote representations are created with plain `CREATE_PED` (ped type 26) / `CREATE_VEHICLE` natives. Nothing in the client or StorySync code ever calls `SET_ENTITY_AS_MISSION_ENTITY` (VERIFIED-HERE by grep — zero hits). So a RAGECOOP-created entity is never mission-flagged *by RAGECOOP*. Whether the game auto-flags it is test T1. |
| 5 | **`EntityPopulationType.Mission` (= 7)** | SHVDN enum + `Entity.PopulationType` property + native `GET_ENTITY_POPULATION_TYPE` (`0xF6F5161F4534EDFF`) — all VERIFIED-HERE by reflection | **Heuristic / corroboration only** | Probably correlates with mission entities, but equivalence with `IS_ENTITY_A_MISSION_ENTITY` is unverified — the population type is set at spawn, the mission flag by the script. Use only as a second opinion, never as the gate. Test T3. |
| 6 | **Model hash + position + heading + velocity** | Remote side: `SyncedPed.Model` (full-sync only), `.Position`, `.Heading`, `.Velocity`; `SyncedVehicle.Model`, `.Position`, `.Quaternion`, `.Velocity`. Local side: `Entity.Model.Hash`, `.Position`, `.Heading`, `.Velocity` (all VERIFIED-HERE properties) | **Heuristic** | The only content available for *duplicate matching* (§2). No identity value on its own. |
| 7 | **`SyncedEntity.ID`** | `EntityPool.RequestNewID()` | **Not a signal** | Client-assigned random int (RNG), not a game network ID. The server only relays it and records `Owner = sender` (`ServerEntities.Update`, VERIFIED-HERE). Carries no spawn information. |
| 8 | **Entity handle ranges** | — | **No signal** | Handles are opaque ints assigned by the game. No documented range separates script-spawned from mod-spawned entities. Do not use. |
| 9 | **Rockstar network owner** (`NETWORK_GET_ENTITY_OWNER`) | — | **Not available — rejected** | Absent from the SHVDN `Hash` enum (VERIFIED-HERE by reflection), and RAGECOOP doesn't use Rockstar networking at all (Lidgren), so script-spawned entities have no meaningful Rockstar network owner anyway. |
| 10 | **`Game.IsMissionActive` (local flag)** | Polled by `MissionSyncClient.PollMissionFlag()` | **State, not identity** | Tells you a mission runs locally, not which entities belong to it. Needed for the rogue gate (§4), not for identifying entities. |

### 1.3 Why signal #2 works on a non-host (and the one thing to test)

On the **host**, the mission script spawns mission entities, they are mission-flagged,
the host's `EntityPool` picks them up and syncs them (v2 lets the host sync mission
entities). On a **non-host**, those same entities arrive as `PedSync`/`VehicleSync`
packets, `Receive` creates a `SyncedPed(id)` / `SyncedVehicle(id)` with
`OwnerID = host's player ID`, and `Update()` spawns the local representation via
`Util.CreatePed` / `Util.CreateVehicle` — plain `CREATE_*` calls that never set the
mission flag. Therefore, on a non-host:

> `IS_ENTITY_A_MISSION_ENTITY(handle) == true` ⟹ the handle is **not** a host-synced
> representation ⟹ it was spawned by the local game, i.e. by the local mission script.

Combined with signal #1 (not in the pool ⇒ not synced yet), the pickup loop can say,
for each new handle: *local mission entity, never synced, never seen before*. That is the
complete identity answer — no other signal is needed to tell the two kinds apart. The
remaining problem is only §2: *which* remote entity, if any, is this local one a copy of.

**T1 (load-bearing, NEEDS-WINDOWS-TEST):** confirm `IS_ENTITY_A_MISSION_ENTITY` returns
false for a RAGECOOP-created remote ped/vehicle, and true for a locally spawned mission
entity, on the non-host, in a live mission. Also check *when* the flag appears on a local
mission entity — at spawn, or only once the script starts driving it (affects §3).

### 1.4 What the server knows (and doesn't need to)

The server tracks entities only as `(ID → Owner client, last position)` in
`ServerEntities.Peds` / `.Vehicles` (`ServerEntities.Update`, VERIFIED-HERE) and relays
sync packets to other clients within streaming distance. It does **not** assign IDs
(clients assign random ones), does not know which entities are mission entities, and
does not need to for this design: matching is purely client-side, using the `OwnerID`
already on every packet to scope the candidate set to the mission host. **No server
change and no new wire event is required by §2–§4.** The only new state is client-side
`MissionGate` flags (§4).

## 2. The duplicate case: matching a local copy to a host-synced one

### 2.1 Candidate sets

- **Local candidate:** a handle not in `PedsByHandle`/`VehiclesByHandle`, with
  `IS_ENTITY_A_MISSION_ENTITY == true`, seen while in shared-mission mode as a non-host.
  (The mission-flag precondition is what keeps ambient same-model entities out of the
  matching entirely — an ambient car is never mission-flagged, so it can never be
  falsely matched.)
- **Remote candidate set:** remote `SyncedPed`/`SyncedVehicle` entries in the pool with
  `OwnerID == <mission host player id>` (known to the client from the
  `MissionStarted` / `MissionState` / `MissionHostTransferred` payloads — the
  `_lockedHostId` `MissionSyncClient` already keeps) and `!IsPlayer`. In v2 only the
  host ever syncs mission entities, so remote mission entities can only come from the
  host; scoping by host `OwnerID` is exact and keeps other players' (ambient) entities
  out of the match set.

### 2.2 Proposed matching rule

A local candidate **matches** a remote candidate iff **all** of these hold:

1. **Same model hash** — local `Entity.Model.Hash == remote .Model` (int hash compare).
2. **Position within R** — local `Position.DistanceTo(remote .Position) ≤ R`, with
   **R = 3 m for peds, 5 m for vehicles** (starting values; tune in test T4). Rationale:
   both games spawn the same scripted entity at the same scripted spawn point, so
   coincidence is tightest at spawn and only loosens as the two scripts' timelines drift.
3. **Heading within H** — angular difference ≤ **45° for vehicles, 90° for peds**
   (peds turn fast; heading is a weak signal for them). Heading is a *supporting*
   condition, and a tiebreaker when several remotes satisfy (1)+(2): pick the nearest.
4. **One-to-one consumption** — each remote entity may match at most one local duplicate
   (nearest wins). This prevents one remote car from "claiming" two local copies and
   hiding a genuinely-needed second one.

Caveats that shape the rule:

- **Remote `Model` arrives late.** `Model` is only populated from full-sync packets
  (`Receive.PedSync` sets `c.Model` only under `IsFullSync`, VERIFIED-HERE). Full syncs
  are sent on a rotating window (`(i - pedStateIndex) < pedStatesPerFrame` in `DoSync`;
  `pedStatesPerFrame = allPeds.Length * 2 / FPS + 1`), i.e. roughly every ~0.5 s per
  entity at 60 FPS, and `SendPed`/`SendVehicle` are throttled to ≥30 ms (`SyncInterval`,
  VERIFIED-HERE `Send.cs`). So a remote entity may exist in the pool with unknown model
  for up to ~1 s. **If the remote model is unknown, the match is deferred, not decided:**
  treat as "no match yet" and let the periodic sweep (§3) retry. Never decide
  "not a duplicate" on missing data.
- **Occupant pairing (optional corroboration).** A remote ped with `Speed >= 4` carries
  `VehicleID` + `Seat`. If the local ped is in a vehicle that itself matched a remote
  vehicle, and the remote ped's `VehicleID` is that remote vehicle, the ped match is
  corroborated. Useful for convoys; not required for the base rule.
- **What the rule cannot see.** If the host's game hasn't spawned (or hasn't yet synced)
  a mission entity, there is no remote to match against — the local copy is left visible
  and unsynced, and the sweep retries. That is the safe direction: unmatched ⇒ visible,
  never deleted, in shared mode.

### 2.3 What "suppress" means (the action)

For a matched local duplicate, all of the following — and **no deletion**:

1. **Do not add it to `EntityPool`** — it is never synced to anyone. (This is the
   "suppression" that matters for the other players: they only ever see the host's copy.)
2. **Hide it locally** — `Entity.IsVisible = false` (property VERIFIED-HERE; native
   `SET_ENTITY_VISIBLE 0xEA1C610A04DB6BBB` exists in the SHVDN enum). The non-host then
   sees only the host's synced copy at that spot. This is the part that removes the
   *visual* duplication.
3. **Optionally disable collision** — `Entity.IsCollisionEnabled = false` (property
   VERIFIED-HERE; native `SET_ENTITY_COLLISION` exists) so the invisible ghost doesn't
   physically shove the host's synced copy standing in the same place. Whether this is
   needed, and whether it disturbs the local script, is test T5.
4. **Track it in a shadow set** (handle → matched remote ID) and **keep it alive**.
   The local mission script still owns it and still drives it; hiding does not touch the
   script's tasks. **Do not freeze it** (`IsPositionFrozen` exists but freezing can stall
   the local script's tasks — the local mission needs its entities to move to progress;
   test T5 covers this; default is *don't freeze*).
5. **Re-evaluate continuously** (§3): if the matched remote disappears (host despawn,
   `IsOutOfSync` removal after 200 ticks without an update, VERIFIED-HERE
   `SyncedEntity.IsOutOfSync`), **un-hide** the local copy — it may now be the only copy
   — and re-run matching. Suppression is dynamic state, not a one-time decision.

**Fallback if hiding proves unsafe** (test T5 fails — e.g. hiding breaks the local
mission's progression or a cutscene that references the entity): drop steps 2–3 and keep
only step 1 (sync-suppress, leave visible). Visual doubling remains (copies overlap at
spawn and drift apart slowly) but no mission can ever fail because of our actions. This
is strictly better than v2's deletion and is the safe floor for the whole design.

### 2.4 False-positive risks

| Risk | How likely / why | Consequence | Mitigation already in the rule |
|------|------------------|-------------|-------------------------------|
| Two legitimately identical mission entities (convoy of same-model cars, parked pair) | Real — missions do this | Each local copy matches *a* remote copy; one-to-one pairing assigns them off. Harmless: both are duplicates anyway. | One-to-one consumption, nearest wins. |
| A local mission entity that is **not** a duplicate (different mission stage, or an entity the host's game never spawned) sitting within R of a same-model remote | Low but nonzero — e.g. same-model enemy cars in a chase, or a rogue mission B entity near a host mission A entity | It gets hidden. The local script still runs it (it's alive, just invisible); the player can't see/interact with it until the remote match goes away, at which point it is un-hidden. | Tight R; heading check; one-to-one consumption; reversibility (un-hide on remote loss); §2.5 exclusions. **Crucially, the consequence is invisibility, not deletion — self-healing and non-destructive.** |
| Ambient same-model entity near a remote mission entity | ~Zero | Can't happen: the local candidate must be mission-flagged, and ambient entities aren't. | Mission-flag precondition. |
| Rogue mission running *during* a shared mission (non-host triggers mission B while host runs mission A) | Possible if the player ignores the warning | Mission B entities are unmatched (no same-model/position remote), so they stay visible and unsynced. A coincidental match would only hide one, not delete it. The host never sees mission B entities. Degraded but safe. | Deletion stays off in shared mode (§4); matching is the only action. |
| Player-occupied entity | Must never happen | Hiding the car the player is driving, or the player ped, would be immediately visible and confusing. | **Hard exclusions (§2.5).** |

### 2.5 Hard exclusions — never hide, never delete

- The local player ped (`IsPlayer`, and the main-character-model exclusion the pickup
  loop already applies).
- Any vehicle the local player is in, entering, or was last in (check
  `Game.Player.Character.CurrentVehicle` / `VehicleTryingToEnter` / `LastVehicle` —
  the same accessors `Send.cs` already uses).
- Any ped currently in the player's vehicle (occupant of an excluded vehicle).
- Anything whose `IsMissionEntity` check threw (fail open — v2's existing rule).

## 3. Timing: when copies appear, and when suppression must run

- **Pickup cadence allows per-frame detection.** `DoSync()` runs every script tick and
  re-scans `World.GetAllPeds()` / `World.GetAllVehicles()` each tick (VERIFIED-HERE
  `EntityPool.DoSync()` + `Main.cs:140`). A newly spawned local mission entity is seen
  on the next frame after it spawns. There is no polling-delay problem.
- **Arrival order is a race — three cases, all must be handled:**
  1. *Remote first* (non-host triggers late / joins mid-mission): the remote copy is
     already in the pool when the local copy spawns → **pickup-time matching** catches it.
  2. *Local first* (non-host triggers before the host's lock/sync arrives, or both
     trigger simultaneously): the local copy exists with no remote to match → it is left
     visible + unsynced, and the **periodic sweep** matches it once the remote arrives.
  3. *Simultaneous*: either of the above, within ~100–500 ms of each other.
- **Therefore suppression needs two moments, not one:**
  - **At pickup time** (in the `DoSync` ped/vehicle loops, where the v2 filter sits):
    mission-flagged new handle → try to match against remote host entities → matched =
    shadow (don't add to pool, hide); unmatched = leave visible, don't add to pool,
    record as "unmatched local mission entity" for the sweep.
  - **As a periodic sweep** over the unmatched set (e.g. every 30 ticks / ~0.5 s, only
    while a shared mission is active — cheap because the set is mission-flagged entities
    only): re-run matching as remotes arrive, as full-sync models land, and as positions
    converge; and re-validate shadows (un-hide if the remote match is gone).
- **Remote-arrival latency.** Host pickup (next tick after spawn) → send (≥30 ms
  throttle) → server relay (`UnreliableSequenced`) → `Receive` creates the
  `SyncedPed(id)` → next `DoSync` tick `Update()` → `CreateCharacter()` spawns the
  local representation. Total is ~a few frames plus network latency, plus up to ~1 s
  for the first full sync carrying the model. The sweep exists precisely to absorb this.
- **Streaming-range caveat.** The server relays NPC sync only within
  `NpcStreamingDistance` (default **500 m**, VERIFIED-HERE `Settings.cs:78`) of the
  receiving client. A non-host more than 500 m from the host's mission receives no remote
  copies, so no match is possible and local copies stay visible + unsynced — correct
  behaviour, not a bug. When the non-host drives into range, remotes pop in and the
  sweep matches them then.
- **Already-synced locals (pre-lock).** v2's "already synced cleanup" sweep handles
  entities picked up *before* the lock started. In shared mode that sweep must **not
  delete**; instead it must apply the same match-and-hide logic, or *detach* the entity
  from the pool without deleting the game entity. **Gap found (VERIFIED-HERE):**
  `EntityPool` has no detach-without-delete — `RemovePed` / `RemoveVehicle` always call
  `p.Delete()` / `veh.Delete()` on the game entity. v3 needs a new detach path (design
  note, not code). Until it exists, the safe interim is: leave pre-lock locals in the
  pool (they keep syncing — a minor duplication leak) rather than deleting them.

## 4. The rogue-mission case and the exact gate condition

### 4.1 What `MissionGate` needs to know

Today `MissionGate` has two bools (`MissionActive`, `IsMissionHost`), set by
`MissionSyncClient.UpdateMissionGate()` from `_missionLocked || _amMissionHost` and
`_amMissionHost` (VERIFIED-HERE `MissionSyncClient.cs`). v3 needs the split that the
current two bools collapse:

- **`SharedMissionActive`** — a mission is locked by *another* player (the session
  host). Source: `MissionSyncClient._missionLocked`, set by `OnMissionStarted`,
  `OnMissionState` (state `"Active"`), `OnMissionHostTransferred`, and cleared by
  `OnMissionEnded`. (Note: `MissionActive` as defined today is
  `SharedMissionActive || IAmMissionHost` — the gate below needs the components, not
  the OR.)
- **`IsMissionHost`** — unchanged (`_amMissionHost`).
- **`LocalMissionActive`** — *this* client's own `Game.IsMissionActive`. Source:
  `MissionSyncClient._wasMissionActive`, already polled every tick by `PollMissionFlag()`
  (with its 500 ms edge guard) — it only needs mirroring into the gate, same as the
  other two flags, from `OnTick` / `UpdateMissionGate()`.
- **Mission host player id** (for scoping the match set, §2.1) — `MissionSyncClient`
  already keeps it as `_lockedHostId`; it needs exposing to the matching code alongside
  the gate (or as a third gate field).

No new wire event is needed: every input above already arrives over the existing
protocol (`MissionStarted`, `MissionState`, `MissionHostTransferred`,
`MissionEndedBroadcast`, `HostAssigned`/`HostChanged`).

### 4.2 The gate table (non-host; the host is never gated)

| `SharedMissionActive` | `LocalMissionActive` | Meaning | Action on local mission entities |
|---|---|---|---|
| false | false | No mission anywhere | Nothing. (A stray mission-flagged handle, e.g. left over from a previous mission, is left alone — deleting it serves nothing.) |
| false | true | **Rogue local mission** — I'm in a mission nobody else shares | **v2 behaviour: never sync + delete locally** (existing pickup filter + already-synced cleanup, both unchanged). |
| true | false | Shared mission active, I'm just watching | Nothing to do — I have no local mission entities. Keep the pickup filter as a safety net (don't sync a stray mission-flagged handle if one appears; don't delete it). |
| true | true | **Shared mission, I'm in it too** | **Never delete.** Match-and-hide duplicates (§2); leave unmatched visible + unsynced; sweep re-evaluates (§3). |

### 4.3 Exact gate condition (replaces the v2 deletion condition)

v2 deletes when `MissionGate.MissionActive && !MissionGate.IsMissionHost`
(VERIFIED-HERE `EntityPool.cs`, pickup filter + already-synced cleanup). v3 deletes
**only** when:

```
DELETE_ALLOWED = !MissionGate.SharedMissionActive
              &&  MissionGate.LocalMissionActive
              && !MissionGate.IsMissionHost
```

i.e. *no shared mission is active, I have a local mission running, and I am not the
host.* In every other state deletion is off. The pickup filter's *don't-sync* half stays
on for non-hosts in both rogue and shared modes — non-hosts never sync mission entities,
period (unchanged from v2).

### 4.4 Edge cases the gate must handle

- **Host transfer mid-mission.** The new host was a non-host participant with shadowed
  duplicates. On transfer (`MissionHostTransferred`, `IsMissionHost` flips true): clear
  the shadow set, **un-hide everything**, and let normal pickup sync the local mission
  entities — they are now the source of truth. The old host's remote copies disappear
  via the existing disconnect cleanup (`RemoveAllFromPlayer` on disconnect). Test T7.
- **Late joiner mid-mission.** `MissionState` on `OnPlayerReady` sets
  `SharedMissionActive`; local flag is false until they trigger; if they trigger, §2
  matching applies from that moment.
- **Shared mission ends while my local mission is still running.** The row flips from
  (true, true) to (false, true) = rogue, so deletion would resume immediately — but the
  host's flag going false may just mean the host passed/failed seconds ahead of my local
  copy of the same mission. **Propose a grace period (e.g. 5–10 s) after
  `MissionEndedBroadcast` before rogue deletion resumes**, letting the local mission end
  on its own; un-hide shadows immediately at mission end. Design point; tune in test T8.
- **Rogue-during-shared** (non-host triggers a *different* mission while the shared one
  runs): deletion stays off — the gate cannot distinguish "my mission B entities" from
  "my mission A entities that haven't matched yet", and guessing wrong would fail a
  mission. Mission B entities stay local, unsynced, visible; the host never sees them.
  Accepted degradation; see §2.4.
- **Non-host sitting in a mission vehicle when the lock starts.** Covered by §2.5
  exclusions (never hide/delete an occupied-by-player vehicle) and by v2's existing
  player-ped exclusion.

## 5. If the distinction could not be made reliably — verdict and fallback ladder

It **can** be made reliably for the partition that matters (§1), and the duplicate match
is heuristic but bounded, reversible, and non-destructive (§2). So no fallback is needed
as the primary design. If live testing refutes a piece of it, the fallback ladder is:

1. **If hiding breaks the local mission script (T5 fails):** sync-suppress only — never
   add local mission entities to the pool in shared mode, leave them visible. Visual
   doubling remains; no mission can fail from our actions.
2. **If matching itself proves too noisy:** in shared mode, suppress sync of *all* local
   mission entities and delete nothing — rely entirely on host-only sync. Same as (1)
   but without even attempting the match. This is the "suppress nothing and rely on the
   host-only sync" floor.
3. **If T1 fails** (the game *does* flag RAGECOOP-created remote representations as
   mission entities, or local mission entities aren't flagged until late): the identity
   in §1.3 collapses. Then the only safe design is (2) plus a new distinguishing signal
   to be found in testing — e.g. `EntityPopulationType.Mission` (§1.2 #5) if it turns out
   to separate the two kinds, or spawn-time ordering (a remote representation is always
   created *after* its first sync packet, so an entity that appears with no preceding
   packet is local — weak, timing-dependent, last resort).

## 6. What needs a Windows test (checklist)

| # | Test | What it settles |
|---|------|-----------------|
| T1 | Non-host in a live shared mission: log `IS_ENTITY_A_MISSION_ENTITY` for (a) a host-synced remote ped/vehicle and (b) a locally spawned mission ped/vehicle. | The load-bearing assumption (§1.3). Also *when* the flag appears on locals (at spawn vs later). |
| T2 | Same, for `Entity.PopulationType == Mission` on both kinds. | Whether signal #5 corroborates or contradicts the mission flag. |
| T3 | Measure: local spawn → first `PedSync`/`VehicleSync` arrival → `Model` known (first full sync). | Sweep interval and the "defer on unknown model" rule (§2.2, §3). |
| T4 | At mission start, log distance + heading between each local copy and its remote twin over 60 s. | Tune R (3 m / 5 m) and H (45° / 90°); check drift rate. |
| T5 | Hide a local mission ped/vehicle (`IsVisible=false`, with and without `IsCollisionEnabled=false`) mid-mission: does the local mission still progress/pass? Does a cutscene or objective that references it break? | Whether hide (+no-collision) is safe; whether to fall back to sync-suppress-only. Also: does *not* freezing matter (do not freeze by default)? |
| T6 | Kill/despawn the host's copy while a shadow exists: does the un-hide fire, and does the local copy resume visibly without a pop? | Shadow re-evaluation (§2.3 step 5). |
| T7 | Host disconnects mid-mission → transfer to the new host: shadows clear, un-hide works, new host's entities sync, no duplicate storm. | Transfer edge case (§4.4). |
| T8 | Host ends mission while non-host's local copy is still running: does the grace period before rogue deletion matter, or does the local mission end on its own first? | Grace-period design point (§4.4). |
| T9 | Non-host triggers a *different* mission during a shared one: entities stay local/unsynced, host sees nothing extra, no crash. | Rogue-during-shared (§2.4, §4.4). |
| T10 | Two identical mission vehicles parked together + a chase with same-model enemy cars. | False-positive behaviour of the matcher in the worst realistic case. |
| T11 | Non-host >500 m from the host's mission, then drives into range. | Streaming-range behaviour (§3): locals stay visible until remotes arrive, then the sweep matches. |

## Summary for the parent

- **Signals, ranked:** (1) pool membership by handle — exact; (2) `IS_ENTITY_A_MISSION_ENTITY`
  — exact on a non-host *if* T1 holds; (3) `OwnerID`/`IsLocal` — exact for sync ownership,
  mutable, not spawn proof; (4) spawn origin by construction (RAGECOOP never calls
  `SET_ENTITY_AS_MISSION_ENTITY`); (5) `PopulationType.Mission` — corroboration only;
  (6) model+position+heading — heuristic, for matching only. Handle ranges and Rockstar
  network owner are not signals (the latter isn't even in the SHVDN enum).
- **Proposed suppression rule:** in shared mode as a non-host, never delete. At pickup and
  on a ~0.5 s sweep, a local mission-flagged entity matching a host-owned remote entity
  (same model, ≤3 m ped / ≤5 m vehicle, heading ≤45° vehicle / ≤90° ped, one-to-one) is
  *shadowed*: not added to the pool, hidden (`IsVisible=false`, maybe collision off),
  kept alive, re-evaluated until its remote match disappears. Unmatched locals stay
  visible and unsynced.
- **Exact gate condition for deletion:** `!SharedMissionActive && LocalMissionActive &&
  !IsMissionHost` — deletion only for a rogue local mission with no shared mission
  active. Requires one new `MissionGate` flag (`LocalMissionActive`, mirrored from the
  already-polled `_wasMissionActive`) plus the shared/host split and the host player id.
  No server change, no new wire event.
- **False positives:** bounded to mission entities only (ambient excluded by the flag
  precondition); consequence is temporary invisibility, never a failed mission; reversible
  on remote loss; hard exclusions for the player and player-occupied vehicles.
- **Needs Windows tests:** T1–T11 above; T1 and T5 are the go/no-go gates for the design.
- **Gap found:** `EntityPool` has no detach-without-delete (`RemovePed`/`RemoveVehicle`
  always delete the game entity) — v3 needs one for pre-lock locals in shared mode;
  interim is to leave them syncing rather than delete them.
