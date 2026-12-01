# StorySync v3 — Shared Missions: design

**Status: design + prototype. Local only, nothing pushed. Supersedes part of
v2's Piece B (the MissionGate cleanup).**

**Date: 2026-12-01. Base: StorySync v2 (host role, host-only mission lock,
host cutscene broadcast, street parking). Legacy only.**

## 0. Verdict up front

Three research findings, all from 2026-12-01 (full reports in
`research/A-mission-start.md`, `research/B-duplicate-suppression.md`,
`research/C-completion-push.md`):

1. **There is no native that joins a player to another game's running script
   thread.** The only way to get a real mission instance into a non-host's
   game is `START_NEW_SCRIPT` with the mission's script name — and that
   creates a *second, independent* instance (own entities, objectives,
   pass/fail), which is the duplication v2 was built to suppress. So the v3
   primary path is **ghost mode**: the non-host does *not* run the mission
   script — it sets the mission flag, teleports to the host, and plays inside
   the host's already-synced mission entities, with mission identity and
   outcome relayed from the host. No duplicates by construction.
2. **Duplicate suppression can be made safe.** On a non-host, a
   mission-flagged entity can only have been spawned locally (RAGECOOP never
   marks anything a mission entity — VERIFIED-HERE by grep), and
   host-synced entities are already in the pool by handle. In shared mode the
   rule is **never delete**: a local copy matching a host-synced one (same
   model, ≤3 m ped / ≤5 m vehicle, heading within 45°/90°, one-to-one) is
   *shadowed* — not synced, hidden locally, kept alive, re-evaluated on a
   ~0.5 s sweep. A false positive costs a temporarily invisible ped/car,
   never a failed mission. The load-bearing assumption (the mission flag is
   false on RAGECOOP-created remote representations) is NEEDS-WINDOWS-TEST.
3. **Stats alone cannot push a real mission completion.** There is no
   per-mission "completed" stat, and mission unlocking is driven by the
   mission scripts' own saved state (script globals in the save file), not by
   stats. A stat push changes pause-menu numbers only — it does not unlock
   the next mission. What *is* possible: cosmetic counters
   (`MISSIONS_PASSED`, `PERCENT_STORY_MISSIONS`) plus a direct achievement
   award via `GIVE_ACHIEVEMENT_TO_PLAYER` (native verified; the
   index→achievement-name mapping is NOT verified). **Real progression still
   requires the non-host to actually complete the mission in their own
   game.** That is the hard limit of v3, and it must be stated to the user,
   not hidden.

**The central tension, stated plainly:** ghost mode gives a shared
environment (one mission, no duplicates) but the non-host's save does not
advance. A local instance (`START_NEW_SCRIPT`) gives real progression but is
a parallel mission, not the host's. v3 ships ghost mode as the default and
keeps the local-instance path as an opt-in experiment. There is no mechanism
known on this VM that gives both at once.

---

## 1. What v3 changes from v2

| v2 behaviour | v3 behaviour |
|---|---|
| Only the host can start a mission; non-hosts are locked out entirely. | The host still starts the mission — but non-hosts **join it in ghost
mode** instead of being locked out. |
| Non-host mission entities are **deleted locally** while a mission is
active (`MissionGate`: `MissionActive && !IsMissionHost`). | **Deletion is gated off during a shared mission.** It applies only to a
*rogue* local mission: `!SharedMissionActive && LocalMissionActive &&
!IsMissionHost`. In shared mode, duplicates are shadowed (hidden, not
synced, kept alive), never deleted. |
| `MissionEnded` carries only a username; pass vs. fail is unknown. | `MissionEnded` is extended with mission id + pass/fail (pass/fail is
**inferred, not native-verified** — see §5). |
| No shared save progress; host's save advances. | Still true. Plus a **cosmetic-only** stat push and an optional direct
achievement award, both clearly labelled display-only. |

Unchanged: session host (first to join), host-only mission lock, host
cutscene broadcast, street parking, ambient/proximity spawning distributed
for everyone, per-protagonist handling throughout.

---

## 2. Finding A — entering the host's mission

Full report: `research/A-mission-start.md`.

### 2.1 Verified natives (VERIFIED-HERE, reflected from bundled SHVDN3 3.7.0.188)

| Native | Hash |
|---|---|
| `START_NEW_SCRIPT` | `0xE81651AD79516E48` |
| `START_NEW_SCRIPT_WITH_ARGS` | `0xB8BA7F44DF1575E1` |
| `START_NEW_SCRIPT_WITH_NAME_HASH` | `0xEB1C67C3A5333A92` |
| `START_NEW_SCRIPT_WITH_NAME_HASH_AND_ARGS` | `0xC4BB298BD441BE78` |
| `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` | `0x2C83A9DA6BFFC4F9` |
| `DOES_SCRIPT_EXIST` | `0xFC04745FBE67C19A` |
| `REQUEST_SCRIPT` / `REQUEST_SCRIPT_WITH_NAME_HASH` | — (verified present) |
| `HAS_SCRIPT_LOADED` | `0xE6CC9F3BA0FB9EF1` |
| `SET_SCRIPT_AS_NO_LONGER_NEEDED` | `0xC90D2DCACD56184C` |
| `TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME` | `0x9DC711BC69C548DF` |
| `IS_THREAD_ACTIVE` | `0x46E9AE36D8FA6417` |
| `SET_MISSION_FLAG` | `0xC4301E5121A0ED73` |
| `GET_MISSION_FLAG` | `0xA33CDCCDA663159E` |
| `SET_MISSION_NAME` | `0x5F28ECF5FC84772F` |
| `IS_ENTITY_A_MISSION_ENTITY` | `0xA7B270912999B3C` |

Not in the enum: `IS_MISSION_ACTIVE`, `START_NEW_STREAMED_SCRIPT(_WITH_ARGS)`,
`FORCE_START_NEW_SCRIPT`. `Game` has only `IsMissionActive { get; set; }` — no
`MissionFlag` property. No native joins a player to another game's script
thread.

### 2.2 Mission script names — 13 verified, 3 lower-confidence

From `Shared/CutsceneMap.json` (verified by the v2 team against decompiled
scripts + autosplitter + cutscene list):

| missionId | Script name | Display name | Protagonist |
|---|---|---|---|
| 53 | `prologue1` | Prologue | Michael, Trevor |
| 0 | `armenian1` | Franklin and Lamar | Franklin |
| 1 | `armenian2` | Repossession | Franklin |
| 40 | `franklin0` | Chop | Franklin |
| 2 | `armenian3` | Complications | Franklin |
| 17 | `family1` | Father/Son | Michael |
| 19 | `family3` | Marriage Counseling | Michael |
| 18 | `family2` | Daddy's Little Girl | Michael |
| 44 | `lester1` | Friend Request | Michael |
| 86 | `jewelry_setup1` | Casing the Jewel Store | Michael |
| 90 | `jewelry_heist` | The Jewel Store Job | Michael, Franklin |
| 62 | `trevor1` | Mr. Philips | Trevor |
| 63 | `trevor2` | Nervous Ron | Trevor |

Lower confidence (from `CUTSCENE-MAP.md`, same procedure, not re-verified):
`franklin1` = Hood Safari (41), `lamar1` = The Long Stretch (43),
`trevor3` = Trevor Philips Industries (12). ~70 more story-shaped script
names are confirmed to *exist* in the game's script list, but their mapping
to display names is NOT verified. Completing the mapping needs
`standard_global_init.c` from the decompiled-scripts repo (one fetch failed
at the network layer in research; retry it) or per-script `.c` fetches.

### 2.3 Ranked mechanisms

1. **Ghost mode (v3 primary).** Non-host sets the mission flag
   (`SET_MISSION_FLAG` / `Game.IsMissionActive = true`), optionally sets the
   mission name label (`SET_MISSION_NAME`), teleports next to the host, and
   plays in the host's synced mission entities. Objectives/pass-fail are
   relayed as data (see §4.3 for the honest limit: no native exposes the
   host's *current objective*). Every piece exists; the whole is
   NEEDS-WINDOWS-TEST (does a set flag with no local script stay stable?
   save-blocking is expected; wasted/busted handling may behave oddly).
2. **`START_NEW_SCRIPT` (opt-in experiment).** The only genuine local
   instance. Needs: script name (§2.2), stack size (only observed value is
   1828, for `mission_stat_watcher` — do NOT invent a number; the Windows
   test tries 1828 first, then the value from the script's metadata),
   request-first flow (`REQUEST_SCRIPT` → poll `HAS_SCRIPT_LOADED` →
   start → `SET_SCRIPT_AS_NO_LONGER_NEEDED`), protagonist match, and the
   MissionGate rework (§6). Even if it works it is a *parallel* mission —
   objectives drift the moment anything differs. Guard against double-start
   with `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH`; abort
   with `TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME` (leftovers NEEDS-WINDOWS-TEST).
3. **Teleport onto the trigger.** Same instance problem as (2), plus save /
   protagonist / already-completed gates. Control test only.
4. **Memory/global editing.** Ruled out: no SHVDN API for script globals,
   build-fragile. Do not pursue without an explicit decision.

---

## 3. Finding B — duplicate suppression without deleting what the mission needs

Full report: `research/B-duplicate-suppression.md`.

### 3.1 Signals, ranked by reliability

1. **Pool membership by handle** (`PedsByHandle` / `VehiclesByHandle`) —
   exact. A host-synced entity's local representation is registered the
   moment it arrives (`Receive.cs:313,366`), so the pickup loop can never
   mistake it for a new local entity.
2. **`IS_ENTITY_A_MISSION_ENTITY`** — exact on a non-host *if* the
   load-bearing assumption holds: only the local mission script can produce
   a mission-flagged handle on a non-host, because RAGECOOP never calls
   `SET_ENTITY_AS_MISSION_ENTITY` (VERIFIED-HERE by grep — zero hits).
   **NEEDS-WINDOWS-TEST (go/no-go T1).**
3. **`OwnerID` / `IsLocal`** — exact for "who syncs it", mutable (driver
   takeover reassigns `OwnerID`), never proof of spawn origin.
4. **Spawn origin by construction** — RAGECOOP creates remote representations
   with plain `CREATE_PED` / `CREATE_VEHICLE`.
5. **`EntityPopulationType.Mission` (= 7)** — corroboration only.
6. **Model + position + heading + velocity** — heuristic, for duplicate
   matching only.
7. **Not signals:** `SyncedEntity.ID` (client-random), handle ranges
   (opaque), Rockstar network owner (`NETWORK_GET_ENTITY_OWNER` is not in
   the SHVDN enum, and RAGECOOP doesn't use Rockstar networking).

### 3.2 The suppression rule (shared mode, non-host)

For a local mission-flagged handle not in the pool, try to match it against
remote host-owned entities (`OwnerID == mission host id`, `!IsPlayer`):

- **Same model hash**, **position within R** (3 m peds / 5 m vehicles,
  starting values — tune in testing), **heading within H** (45° vehicles /
  90° peds), **one-to-one** (each remote matches at most one local, nearest
  wins). If the remote model is unknown (full sync hasn't arrived yet, up to
  ~1 s), **defer, don't decide** — the sweep retries.
- **Matched → shadowed:** do not add to `EntityPool` (never synced); hide
  locally (`IsVisible = false`, possibly `IsCollisionEnabled = false` —
  whether collision-off is safe is NEEDS-WINDOWS-TEST); **keep it alive**,
  do not freeze it (freezing can stall the local script's tasks); track it
  in a shadow set (handle → matched remote ID); **re-evaluate on a ~0.5 s
  sweep** — un-hide if the remote match disappears.
- **Unmatched → visible and unsynced.** Safe direction: unmatched means
  visible, never deleted, in shared mode.
- **Fallback if hiding proves unsafe:** sync-suppress only — leave copies
  visible. Visual doubling remains, but no mission can fail from our actions.

Matching runs at **pickup time** (in the `DoSync` loops, where the v2 filter
sits) **and** as a **periodic sweep** (~0.5 s, mission-flagged entities only),
because arrival order is a race and the remote model only arrives on the
first full sync. Streaming-range caveat: the server relays NPC sync only
within `NpcStreamingDistance` (default 500 m) — a non-host further away
receives no remotes, so no match is possible and locals stay visible +
unsynced until they drive into range.

**Hard exclusions — never hide, never delete:** the local player ped; any
vehicle the player is in/entering/was last in; any ped in the player's
vehicle; anything whose `IsMissionEntity` check threw (fail open).

**False positives:** bounded to mission entities only (ambient entities are
excluded by the mission-flag precondition). Worst realistic cases are
identical convoy cars (harmless — one-to-one pairing handles it) and a
genuinely-needed local entity coincidentally near a same-model remote
(consequence: temporary invisibility, self-healing when the remote goes
away — never a failed mission).

### 3.3 Gap found in v2

`EntityPool` has **no detach-without-delete** — `RemovePed` /
`RemoveVehicle` always delete the game entity. v3 needs a new detach path
for entities picked up *before* the shared mission started. Safe interim:
leave pre-lock locals in the pool (they keep syncing — a minor duplication
leak) rather than deleting them.

---

## 4. Shared mission start flow (ghost mode, v3 primary)

1. Host triggers a mission normally. Host client detects the flag edge
   (existing `PollMissionFlag`) and sends `MissionStartRequest` as today.
2. Server grants the lock as today, and broadcasts `MissionStarted` —
   **extended** with `missionId` (autosplitter id, when known),
   `missionScript` (script name, when known — §2.2 table), `displayName`,
   and `protagonist`. Mission identity comes from the host client: it
   identifies the running mission script via
   `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` over the known
   script names, or falls back to the cutscene map / unknown. **Mission
   identity detection itself is NEEDS-WINDOWS-TEST** — the host client has
   no direct "which mission am I in?" native.
3. Each non-host, on `MissionStarted`: enters **ghost mode** —
   a. Set the mission flag (`Game.IsMissionActive = true`, i.e.
      `SET_MISSION_FLAG(true)`) and the mission name label
      (`SET_MISSION_NAME`, effect NEEDS-WINDOWS-TEST).
   b. Teleport next to the host (existing position tech; reuse the
      cutscene-switch snapshot discipline — do not teleport mid-cutscene).
   c. Mark itself as ghost-joined. **Critical:** the client's own flag edge
      must NOT be mistaken for a mission start — ghost flag state is
      tracked separately from "my own trigger" (a protocol detail: the
      client knows it is ghost-joined, so its `PollMissionFlag` must not
      send a `MissionStartRequest` while ghost-joined).
   d. MissionGate switches to shared mode (§6): deletion off, shadow
      matching on.
4. During the mission, non-hosts fight/drive in the host's synced entities.
   Their own locally spawned mission copies are shadowed (§3.2).
5. Host mission ends → server broadcasts extended `MissionEnded` (§5) →
   each non-host clears the flag, un-hides all shadows, leaves ghost mode,
   and (if enabled) runs the cosmetic completion push (§5.3).

**Objectives relay — honest limit:** no native exposes the host's current
objective string. The practical v3 version relays mission *stage* from
observable host state (mission start/end, cutscene names via the existing
watcher) plus hand-authored per-mission objective text for the 13 mapped
missions (a data task, not in this prototype). Live objective strings from
the game are NOT available.

**Protagonist:** mission scripts are written for a specific protagonist
(§2.2 table). Ghost mode reuses the v2 cutscene-switch discipline
(snapshot model/position/health, `Game.Player.ChangeModel`, restore after)
when the non-host's current protagonist doesn't match the mission's. The
local-instance path needs protagonist match first (test wrong-protagonist
second).

---

## 5. Finding C — completion push

Full report: `research/C-completion-push.md`.

### 5.1 What is verified

Stat natives, all VERIFIED-HERE by reflection (bundled SHVDN3 .188):

| Native | Hash |
|---|---|
| `STAT_SET_INT` | `0xB3271D7AB655B441` |
| `STAT_SET_BOOL` | `0x4B33C4243DE0C432` |
| `STAT_SET_FLOAT` | `0x4851997F37FE9B3C` |
| `STAT_GET_INT` | `0x767FBC2AC802EF3D` |
| `STAT_GET_BOOL` | `0x11B5E6D2AE73F48E` |
| `STAT_GET_FLOAT` | `0xD7AE6C9C9C6AC54C` |
| `STAT_SAVE` | `0xE07BCA305B82D2FD` |
| `STAT_LOAD` / `STAT_LOAD_PENDING` / `STAT_SAVE_PENDING` | — (verified present) |
| `STAT_SET_BLOCK_SAVES` / `STAT_GET_BLOCK_SAVES` | — (verified present) |
| `GIVE_ACHIEVEMENT_TO_PLAYER` | `0xBEC7076D64130195` |
| `HAS_ACHIEVEMENT_BEEN_PASSED` | `0x867365E111A3B6EB` |
| `SET_ACHIEVEMENT_PROGRESS` / `GET_ACHIEVEMENT_PROGRESS` | — (verified present) |

Not in the enum: `STAT_CLEAR_SLOT`, `STAT_SET_PROFILE_SETTING`,
`STAT_GET_PROFILE_SETTING`, `STAT_GET_SAVE_COUNT`, `GIVE_ACHIEVEMENT`,
`AWARD_ACHIEVEMENT`. No SHVDN3 Stats/Achievement wrapper class — calls go
through `Function.Call(Hash.XXX, ...)` with the stat name hashed via
`Game.GenerateHash(...)` (joaat).

Story-progress stats (SOURCED-WEB — Rockstar's own
`common.rpf/data/spstatssetup.xml`): `MISSIONS_PASSED` (int, per-character,
"Number of missions passed"), `PERCENT_STORY_MISSIONS` (int, "Total Story
Missions Done", one of the six 100% Checklist counters),
`LAST_MISSION_NAME` / `SP_LAST_MISSION_NAME` (labels, display only).
Per-mission `MS_*` stats (e.g. `MS_FRA1_TIME`) are **gold-medal challenge
metrics, not completion flags**. **No per-mission completion stat exists.**

### 5.2 Why stats alone cannot do it

Mission unlocking is driven by the mission scripts' own saved state (script
globals in the save file), not by stats. Setting `MISSIONS_PASSED` /
`PERCENT_STORY_MISSIONS` higher changes the pause-menu numbers, but the next
mission trigger still checks the mission script's own passed-flag, which was
never set. `STAT_SET_INT` has its own `save` bool; `STAT_SAVE`'s parameter
meanings in single-player are undocumented (NEEDS-WINDOWS-TEST). Save-file
editing is out of scope for a script mod (a script cannot rewrite its own
save file's globals section).

### 5.3 What v3 ships instead (cosmetic-only, labelled as such)

Prerequisite: the protocol must carry mission identity + outcome — see §7.
On an extended `MissionEnded` with `passed == true`, a non-host client may
(all off by default / opt-in, and labelled in the notification):

1. Read `MISSIONS_PASSED` and `PERCENT_STORY_MISSIONS` with `STAT_GET_INT`,
   increment by 1, write back with `STAT_SET_INT(..., save: true)`; set
   `LAST_MISSION_NAME` / `SP_LAST_MISSION_NAME` to the mission's label;
   optionally call `STAT_SAVE` and wait on `STAT_SAVE_PENDING() == false`.
2. For milestone achievements only, once the index mapping is verified
   (NEEDS-WINDOWS-TEST T5): check `HAS_ACHIEVEMENT_BEEN_PASSED`, then
   `GIVE_ACHIEVEMENT_TO_PLAYER(id)`. The index→name mapping is **not
   verified** — do not guess it; it must come from decompiled scripts that
   call this native. Awarding the platform achievement does not advance
   in-game story. Most story missions have no achievement of their own.
3. Notify the player: "StorySync: marked [mission] complete in your stats.
   Your next mission is NOT unlocked — play it yourself or wait for the
   host."

**Pass/fail detection — unproven.** No native reports "mission passed" vs
"mission failed" (v2 already records this). Inference candidates: host flag
edge + subsequent `mission_stat_watcher` state, or the "Mission Passed"
screen the autosplitter reads. Until one is proven, `passed` in
`MissionEnded` is best-effort/nullable and the cosmetic push must not run on
an unconfirmed pass. **Real progression remains: the non-host actually
completes the mission locally** (the local-instance path, §2.3 item 2), with
the host's entities synced — the only mechanism that advances story
progression for real.

---

## 6. How v3 changes v2's MissionGate (exact)

`RageCoop.Client/MissionGate.cs` gains the split v2's two bools collapse:

- `SharedMissionActive` — a mission is locked by *another* player (the
  session host). Source: `MissionSyncClient._missionLocked` (already set by
  `OnMissionStarted`, `OnMissionState`, `OnMissionHostTransferred`, cleared
  by `OnMissionEnded`).
- `IsMissionHost` — unchanged (`_amMissionHost`).
- `LocalMissionActive` — *this* client's own `Game.IsMissionActive`.
  Source: `MissionSyncClient._wasMissionActive`, already polled every tick
  by `PollMissionFlag()` — it only needs mirroring into the gate.
- Mission host player id — `MissionSyncClient._lockedHostId` already keeps
  it; expose it to the matching code alongside the gate (for scoping the
  remote match set to host-owned entities).

**New deletion condition (replaces v2's
`MissionActive && !IsMissionHost`):**

```
DELETE_ALLOWED = !SharedMissionActive && LocalMissionActive && !IsMissionHost
```

Gate table (non-host; the host is never gated):

| Shared | Local | Meaning | Action on local mission entities |
|---|---|---|---|
| false | false | No mission anywhere | Nothing (leave stray mission-flagged handles alone). |
| false | true | **Rogue local mission** | v2 behaviour: never sync + delete locally. |
| true | false | Shared mission, just watching | Nothing; pickup filter stays as a safety net (don't sync a stray mission-flagged handle; don't delete it). |
| true | true | **Shared mission, I'm in it too** | **Never delete.** Match-and-hide duplicates (§3.2); leave unmatched visible + unsynced; sweep re-evaluates. |

The pickup filter's *don't-sync* half stays on for non-hosts in both rogue
and shared modes — non-hosts never sync mission entities, period (unchanged
from v2). The already-synced cleanup sweep must apply match-and-hide in
shared mode instead of deleting (subject to the detach gap in §3.3).

**Edge cases:**
- **Host transfer mid-mission:** clear the shadow set, un-hide everything,
  let normal pickup sync the local mission entities — they are now the
  source of truth. Old host's remotes disappear via existing disconnect
  cleanup.
- **Late joiner mid-mission:** `MissionState` on `OnPlayerReady` sets
  `SharedMissionActive`; matching applies from the moment they trigger.
- **Shared mission ends while my local mission still runs:** the row flips
  to rogue, so deletion would resume immediately — but the host's flag going
  false may just mean the host passed/failed seconds ahead of my local copy.
  **Grace period of 5–10 s after `MissionEndedBroadcast` before rogue
  deletion resumes** (design point; tune in testing); un-hide shadows
  immediately at mission end.
- **Rogue-during-shared** (non-host triggers a *different* mission while the
  shared one runs): deletion stays off — the gate cannot distinguish mission
  B entities from unmatched mission A entities, and guessing wrong would
  fail a mission. Mission B entities stay local, unsynced, visible; the
  host never sees them. Accepted degradation.
- **Non-host in a mission vehicle when the lock starts:** covered by the
  §3.2 hard exclusions.

**No server change and no new wire event is required for the gate/matching**
— every input already arrives over the existing protocol. The only new
state is client-side `MissionGate` flags.

---

## 7. Protocol changes

- `MissionStarted` — extended with `missionId` (int, autosplitter id, -1 if
  unknown), `missionScript` (string, empty if unknown), `displayName`,
  `protagonist`. Backwards-compatible: new fields appended; old clients
  ignore them.
- `MissionEnded` — extended with `missionId` and `passed` (nullable /
  best-effort — see §5.3). `MissionEnded` currently carries only a username.
- No new event types for ghost join/leave (client-side state driven by the
  extended `MissionStarted` / `MissionEnded`). A future `ObjectiveUpdate`
  event is reserved but not specified — there is no live objective source
  (§4).
- `MissionState` (late-join) — carries the same extended fields so a
  late joiner learns the mission identity.

---

## 8. Per-protagonist notes

- Mission script names are per-protagonist (§2.2 table); ghost mode and the
  local-instance path both resolve the mission's protagonist and handle
  mismatch via the v2 cutscene-switch discipline (snapshot/restore +
  `Game.Player.ChangeModel`).
- Street parking (§v2) and cutscene switching already resolve per
  protagonist; the shared-mission flow must do the same — never hardcode
  Franklin's house, mission, or spawn.
- Stat counters `MISSIONS_PASSED` / `LAST_MISSION_NAME` are per-character
  (`characterStat="true"` in `spstatssetup.xml`) — the cosmetic push must
  apply to the *current* protagonist's slot, not a fixed one.

---

## 9. Prototype (what was built here)

Files under `~/workspace/ragecoop-fork/StorySync/` (local only, nothing
pushed; see `PROTOTYPE.md` in the v3 prototype notes for the file list and
build status):

- `Shared/MissionScripts.cs` — the 13 verified mission script names
  (§2.2) as data; the 3 lower-confidence mappings marked as such; unmapped
  missions absent (not guessed).
- `Client/SharedMissionClient.cs` — ghost-mode join/leave (flag set/clear,
  mission-name label, teleport-to-host, ghost state tracking that keeps
  `PollMissionFlag` from reporting a ghost flag as a mission start), plus
  the `START_NEW_SCRIPT` local-instance path behind an off-by-default flag
  (request → guard → start → terminate abort path).
- `Client/CompletionPush.cs` — cosmetic stat push (`STAT_GET_INT` /
  `STAT_SET_INT(save: true)` / `STAT_SAVE` + pending poll) and the guarded
  direct-achievement call (data-driven, no verified index shipped, so it
  does nothing until a mapping is verified).
- `Client/MissionGateV3.cs` (prototype note) — the v3 gate fields and
  `DELETE_ALLOWED` condition; `EntityPool` shadow-matching (pickup-time +
  ~0.5 s sweep, match rule §3.2, shadow set, un-hide on remote loss,
  hard exclusions). The detach gap (§3.3) is marked in code: pre-lock
  locals are left syncing until a detach path exists.
- `Shared/StorySyncEvents.cs` — extended `MissionStarted` / `MissionEnded`
  / `MissionState` payloads (§7).

Verification status of the prototype is in `PROTOTYPE.md`: the server
builds here (0 errors, same as v2); the client pieces were compile-checked
the way v2 did (against real SHVDN3 .188, stubbing only the
`RageCoop.Client` API surface copied from real source). `EntityPool.cs`
was review-verified only, not compiled — the full client still needs
Windows. **No in-game behaviour is verified.**

---

## 10. What is NOT verified — Windows test plan (consolidated)

Go/no-go gates first; the rest is tuning.

| Gate | Test | Settles |
|---|---|---|
| **GO/NO-GO 1** | B-T1: on a non-host in a live shared mission, log `IS_ENTITY_A_MISSION_ENTITY` for (a) a host-synced remote ped/vehicle and (b) a locally spawned mission ped/vehicle. Also when the flag appears on locals (at spawn vs later). | The load-bearing assumption behind all of §3. If the game *does* flag RAGECOOP-created remotes, the identity in §3.1 collapses — fall back to §10.1 ladder item 3. |
| **GO/NO-GO 2** | B-T5: hide a local mission ped/vehicle (`IsVisible=false`, with and without `IsCollisionEnabled=false`) mid-mission — does the local mission still progress/pass? Does a cutscene/objective referencing it break? | Whether hide (+no-collision) is safe; whether to fall back to sync-suppress-only. Also: do not freeze by default. |
| **GO/NO-GO 3** | A-T6: ghost mode. Host triggers normally; non-host sets the flag and teleports next to the host, no local script. Stability? Save blocked (expected)? Flag flip confuse StorySync (must not treat non-host as mission host)? Can the non-host damage/enter host mission entities? Clear the flag after the host finishes — anything else needed to return to normal? | Whether ghost mode is viable at all. |
| **GO/NO-GO 4** | A-T1: solo, off-server, fresh save: `REQUEST_SCRIPT("armenian1")` → `HAS_SCRIPT_LOADED` → `START_NEW_SCRIPT("armenian1", 1828)`; record thread id, flag flip, intro cutscene, objectives, teleport. Then terminate and record leftovers. | Whether the local-instance path exists at all. |
| — | C-T3: set `PERCENT_STORY_MISSIONS` to 69 and `MISSIONS_PASSED` high on a fresh save, save + reload; check (a) does any later mission trigger become available? (b) does "Career Criminal" pop? | The core claim of §5.2. Expect (a) no, (b) unknown. |
| — | C-T1/T2: stat write/read round-trip + `STAT_SAVE` persistence and parameter meanings. | Whether the cosmetic push persists. |
| — | C-T5: achievement index mapping (grep decompiled scripts for `GIVE_ACHIEVEMENT_TO_PLAYER` call sites) + Steam/Rockstar pop check. | Whether the direct award works on Legacy PC and which index is which. |
| — | A-T2/T3/T4: `START_NEW_SCRIPT` from the trigger vs elsewhere; wrong protagonist; already-completed save. | Local-instance robustness. |
| — | A-T5: both instances at once (duplication check + gate effect). | What parallel instances actually look like. |
| — | A-T7/T8: abort path leftovers; guard natives (`GET_NUMBER_OF_THREADS…`, `IS_THREAD_ACTIVE`). | Abort + guard reliability. |
| — | B-T3/T4: local spawn → first sync → model known (sweep interval); distance/heading drift over 60 s (tune R/H). | Sweep + match tuning. |
| — | B-T6/T7/T8: un-hide on remote loss; host-transfer shadow clear; grace period after mission end. | Shadow lifecycle + transfer + grace. |
| — | B-T9/T10/T11: rogue-during-shared; identical convoy cars; >500 m then drive into range. | Edge cases. |
| — | C-T4: find the real completion flag (decompiled `standard_global_init.c` / mission scripts, or save diff). | The exact unlock mechanism (informational — does not change the v3 design). |
| — | C-T6: end-to-end cosmetic push (only if C-T1–T3 pass). | The push as a whole. |

Test mission for A/B: `armenian1` (Franklin and Lamar, missionId 0) — short,
Franklin-only, script name verified. Both players as Franklin, standing
together at Simeon's dealership. Run A-T1–T4 off-server (v2's MissionGate is
inert there). Do not run T1–T5 with MissionGate in v2 form and expect a
working local mission — the gate will delete the non-host's mission entities.

### 10.1 Fallback ladder (if a go/no-go gate fails)

1. **If hiding breaks the local mission (B-T5 fails):** sync-suppress only —
   never add local mission entities to the pool in shared mode, leave them
   visible. Visual doubling remains; no mission can fail from our actions.
2. **If matching proves too noisy:** in shared mode, suppress sync of *all*
   local mission entities and delete nothing — rely entirely on host-only
   sync. Same as (1) without attempting the match.
3. **If B-T1 fails** (the game flags RAGECOOP-created remotes, or locals
   aren't flagged until late): the identity in §3.1 collapses. Fall back to
   (2) plus a new distinguishing signal to be found in testing (e.g.
   `EntityPopulationType.Mission` if it separates the two kinds, or
   spawn-time ordering — weak, last resort).
4. **If ghost mode fails (A-T6):** the floor is pure spectator — the
   non-host watches the host's synced entities with no flag and no
   objectives (v2 behaviour, plus the MissionGate v3 fix so nothing of
   theirs is deleted).
5. **If the local-instance path fails (A-T1):** real progression for
   non-hosts stays impossible in-game; the cosmetic push + achievement
   award is the only progression-adjacent feature, and it must be sold as
   display-only.

---

## 11. Open decisions for Cole

1. **Ghost mode as the default join** (recommended) vs. local-instance as
   the default (real progression, parallel mission, duplication risk).
2. **Cosmetic stat push: ship it?** It changes pause-menu numbers only and
   must be labelled as not unlocking anything. Opt-in or on by default?
3. **Direct achievement awards** once the index mapping is verified — in
   scope, or skip it?
4. **Grace period** after mission end before rogue deletion resumes (5–10 s
   proposed) — tune in testing.
5. **Completing the mission-script-name mapping** (53 unmapped missions) —
   worth the decompiled-script work now, or map missions as they are tested
   (starting with `armenian1`)?

## 12. Sources

- `research/A-mission-start.md` (natives, script names, ghost mode,
  tests A-T0–T8), `research/B-duplicate-suppression.md` (signals, match
  rule, gate condition, tests B-T1–T11),
  `research/C-completion-push.md` (stat natives, `spstatssetup.xml`,
  achievements, tests C-T1–T6).
- `README.md` (v2 design), `Shared/CutsceneMap.json` (13 verified mission
  script names), `RageCoop.Client/MissionGate.cs`,
  `RageCoop.Client/Sync/EntityPool.cs`.
