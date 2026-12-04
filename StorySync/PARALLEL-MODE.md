# StorySync v4 — Parallel Instances: wire, director, profiles

**Status: server side + profiles built 2026-12-03. Local only, nothing
pushed. Client build NOT done here — see "What the client still needs".**

Parallel instances (FULL-INTEGRATION-RESEARCH.md §2): both players run
the same mission script locally via `START_NEW_SCRIPT`. Each instance
is real — objectives, blips, pass/fail, and save progression are all
local and genuine. The mod's job is to keep the two instances in step:
synchronised start, spawn offsetting for player-driven vehicles,
shadowing for peds and recording-driven vehicles, and a server-side
mission director that relays stage/fail/car-choice and re-syncs a
lagging instance through the game's own checkpoint-restart mechanism.

Ghost mode (v3) stays as the fallback for missions with no parallel
profile. The host-based MissionBlock path is NOT built and NOT wanted.

## 1. Wire (v4 events)

All in `Shared/StorySyncEvents.cs`, in the marked
`// v4: parallel instances` section. Nothing above that section changed
(except a stale v3 comment, corrected — see §5). New event name strings
use the `"StorySync...."` prefix; hashes via `CustomEvents.Hash`.
Payloads are append-only extensions of the v3 layouts, so v2/v3
clients/servers keep working (readers must check `e.Args.Length`).

### New events

| Event | Direction | Payload (in order) |
|---|---|---|
| `StageUpdate` | client → server, relayed unchanged to other clients | `(string username, int missionId, int stageIndex, int checkpointIndex, string blipSignature)` |
| `MissionFailed` | client → server, relayed to other clients | `(string username, int missionId, int failCode, int checkpointIndex)` |
| `CarChoice` | client → server, relayed to other clients | `(string username, int missionId, int carChoice)` |
| `CheckpointResync` | server → ONE client | `(string targetUsername, int missionId, int checkpointIndex)` |

- `stageIndex` -1 = unknown. `checkpointIndex` is the index into the
  profile's `Checkpoints` array (armenian1: 0=`CHOOSE_CAR`,
  1=`CHASE_MID_POINT`, 2=`LOSE_COPS`, 3=`GO_TO_HOUSE`), -1 = unknown.
- `blipSignature` is `""` when unknown, else the compact
  `"sprite:type:x,y,z:model"` signature of the mission-objective blip
  (FULL-INTEGRATION-RESEARCH.md §4.2). The blip is a *proxy* for stage,
  not the stage itself — the stage variable is a script local no mod
  can read.
- `failCode` -1 = unknown; `checkpointIndex` on `MissionFailed` is the
  reporter's last known checkpoint, -1 = unknown.
- `carChoice` is the RAW `Global_98895` value for armenian1. The exact
  values are UNVERIFIED in-game — the client relays/writes the raw
  value, it must not interpret it.
- `CheckpointResync.targetUsername` is the recipient's own username,
  so the client can check the resync is for it.

### Extended events (append-only)

- `MissionEnded` (client → server): `(string username, int missionId,
  int passedState)` — args 1-2 are new. A 1-arg (v2/v3) payload still
  works and means unknown mission / `PassedUnknown`. `passedState`
  uses the existing `PassedUnknown` (-1) / `PassedFailed` (0) /
  `PassedPassed` (1) constants. The server relays the REPORTED value
  in `MissionEndedBroadcast` instead of always sending `PassedUnknown`.
- `MissionStartRequest` (client → server, host only): arg 6 (int
  `parallelCapable`) — 1 when the host client has a parallel profile
  for this mission, else 0. A 6-arg (v3) request still works and means 0.
- `MissionStarted` (server → other clients): arg 6 (int
  `parallelCapable`), stored by the server with the mission state.
  Convenience constants `ParallelCapableNo` (0) / `ParallelCapableYes`
  (1) are defined in `StorySyncEvents.cs`; the wire carries a plain int.

## 2. Director logic (`Server/MissionDirector.cs`)

Partial class `MissionSyncServer`, same namespace `StorySync.Server`.
Handlers registered in `MissionSyncServer.OnStart` (three
`RegisterCustomEventHandler` lines, next to the v2 ones).

- **OnStageUpdate**: validates args, stores per-client last
  stage/checkpoint + timestamp (keyed by `Client.Player.ID`), relays
  the same payload to all other clients. When the HOST reports a known
  checkpoint (`checkpointIndex >= 0`), runs the resync check.
- **OnMissionFailed**: relays to the other clients so both instances
  fail/restart together. The director does NOT end the mission itself
  — the lock stays held until the host's own `MissionEnded` (or abort).
  The receiving client restarts from the checkpoint via its own game's
  retry path.
- **OnCarChoice**: relays unchanged. The non-host writes the same raw
  value to its car-choice global before the choice point.
- **Resync** (`CheckResyncLocked`, called only on a host stage report):
  for each non-host client whose last reported checkpoint is behind by
  MORE than one checkpoint (`checkpoint < hostCheckpoint - 1`) AND
  whose last update is within 60 s, send `CheckpointResync(missionId,
  hostCheckpoint)` to that client only. Rate-limited to at most one
  resync per client per 30 s. A client one checkpoint behind catches
  up by playing; a stale client (no report in 60 s) is never yanked.
- **State hygiene**: entries are removed on disconnect
  (`NoteDirectorDisconnectLocked`, called from `OnPlayerDisconnected`)
  and cleared when the mission ends or the server stops
  (`ClearDirectorStateLocked`). All handlers take `_lock`, validate
  args, and try/catch everything (network-thread discipline, same as
  the main file).

### Server changes in `MissionSyncServer.cs` (v4)

- `_parallelCapable` field, set from `MissionStartRequest` arg 6,
  cleared on end/stop. `MissionStarted` broadcasts it as arg 6.
- The "Don't trigger a mission" chat message adapts when
  `parallelCapable == 1`: *"Parallel mode: join the same mission
  yourself (your own instance), don't start a different one."*
- `OnMissionEnded` reads args 1-2 defensively and passes the reported
  `passedState` to `EndMissionLocked(reason, passedState)` (default
  `PassedUnknown` for abort / host-left, so those call sites are
  unchanged). `MissionEndedBroadcast` now carries the reported value.
- `/mission status` (active mission) appends the director line from
  `DirectorStatusLineLocked()`: parallel yes/no + each reporting
  client's last stage/checkpoint, e.g.
  `Parallel: yes. Director: Cole stage 3/cp 1; Bert stage 2/cp 0;`

### What the director does NOT do

- It cannot set a client's script stage (script local, unreachable).
  Re-sync is checkpoint-restart only: the client terminates its
  script, sets the game's own retry values (`Global_102486 = 10` /
  `.f_2 = checkpoint`), and `START_NEW_SCRIPT`s the mission.
- It does not force a pass, and never writes a client's pass globals.
  Each instance passes/fails on its own and writes its own save state.
- Non-host `MissionEnded` is still ignored (the mission belongs to the
  session host) — a non-host finishing first is normal; the director
  shows "host finished — finish up" via the broadcast, it does not end
  the non-host's game.

## 3. Profile table (as it stands)

`Shared/MissionProfiles.cs` — data only (no GTA types, no RAGECOOP
refs; compiles into BOTH DLLs). Lookup: `ByScript(string)` /
`HasParallelProfile(string)`. Only these six missions have parallel
profiles; everything else falls back to ghost mode (v3) or host-only.

| Script | Class | Id | Trigger | Cutscenes | Checkpoints | Offset | Shadow peds | Shadow vehicles |
|---|---|---|---|---|---|---|---|---|
| `armenian1` | Story | 0 | Simeon's (-34.09, -1095.22, 25.42) | `armenian_1_int`, `armenian_1_mcs_1`, `arm_1_mcs_2_concat` | CHOOSE_CAR, CHASE_MID_POINT, LOSE_COPS, GO_TO_HOUSE | ninef2, rapidgt2, buffalo† | ig_lamardavis†, ig_simeonyetarian†, ig_jimmydesanta†, s_m_y_cop_01 | police3 |
| `tonya1` | S&F | 58 | Tonya (-14.39, -1472.69, 29.58) | `tonya_mcs_1` | — | towtruck | ig_tonya | — |
| `tonya2` | S&F | 59 | Tonya (-14.39, -1472.69, 29.58) | `tonya_mcs_2` | — | towtruck | ig_tonya | — |
| `tonya3` | S&F | 60 | phone call (0,0,0 — no map trigger) | — (none) | — | towtruck | — (no Tonya ped) | — |
| `tonya4` | S&F | 61 | phone call (0,0,0 — no map trigger) | — (none) | — | towtruck | — (no Tonya ped) | — |
| `tonya5` | S&F | 62 | Tonya (-14.39, -1472.69, 29.58) | `tonya_mcs_3` | — | towtruck | ig_tonya | — |

† = UNVERIFIED (see below). All six: Franklin-only.

### Pass / fail records (per profile)

- **armenian1**: pass = slot-table bit 4 (`Global_93213`, slot scan);
  fail = bit 5 + `Global_102486` 9/10, `.f_2` = checkpoint index.
  Car choice global `Global_98895`. Pass function `func_4`,
  fail function `func_888`.
- **tonya1–5**: pass = packed-stat bool + `Global_80586` bit 1, in
  `Global_114050` at the S&F index. Fail = `Global_114050[idx].f_6
  = 1` — **never set `f_6` on a pass** (it is the fail marker).
  Pass function `func_5` (all five); fail functions: tonya1/2/5
  `func_749`, tonya3 `func_674`, tonya4 `func_673`.

| Script | S&F index | Packed-stat bool | Activity id (func_209) | Tow job id |
|---|---|---|---|---|
| tonya1 | 58 | 1099 (891+208) | 103 | 12 |
| tonya2 | 59 | 1100 (891+209) | — none | 18 |
| tonya3 | 60 | 1101 (891+210) | — none | 51 (may fall back to f_9 / 28) |
| tonya4 | 61 | 1102 (891+211) | — none | dynamic (from `Global_114963.f_19982.f_9`) |
| tonya5 | 62 | 1103 (891+212) | — none | 52 |

- **Only tonya1 has the stats-table activity write** (`func_209(103,
  1, 1)`). VERIFIED: tonya2–5 contain zero `Global_10205` writes —
  their `func_5` calls `func_6(N, 1)` only (tonya2/5 also start
  `ambient_TonyaCall2` / `ambient_TonyaCall5` after the pass).
- **Tow truck**: spawn = impound delivery point `(401.637, -1633.3,
  28.2928)` in all five files. **The attached target car is NEVER
  offset or shadowed** — tow attachment is engine-side (no
  `ATTACH_VEHICLE_TO_TOW_TRUCK` in any tonya file; the script only
  polls `IS_VEHICLE_ATTACHED_TO_TOW_TRUCK` and detaches). The target
  car moves with the truck.
- **Target-car pickup coords are NOT in the profiles**: they come from
  the shared tow-job table (`Global_114963.f_19982`, job id above)
  via the 17-scene `Local_1930` table, which is byte-identical in all
  five tonya files. The client must read the pickup live (blip /
  entity), not from the profile.

### UNVERIFIED values (do not treat as verified)

- `armenian1` "buffalo" (Franklin's car): model comes from a global
  table (`func_291`/`func_289`), not resolvable from `armenian1.c`;
  gameplay says white Bravado Buffalo.
- `armenian1` shadow-ped models `ig_lamardavis` / `ig_simeonyetarian`
  / `ig_jimmydesanta`: from `Global_2349[19/18/14]`, a global table —
  gameplay-consistent inferences, not hashes read from the file.
- `armenian1` `Global_98895` car-choice VALUES: the global is
  VERIFIED (read on restart), the exact values per car are not.
- `Global_93213` / `Global_102486` / `Global_98895` indices hold on
  Legacy 3889: indices come from decompiled scripts (build not
  stated); validate in-game (test D-3 below).
- `tonya3`/`tonya4` have no cutscene and no Tonya ped (VERIFIED by
  absence: zero `REQUEST_CUTSCENE`, zero `ig_tonya` in those files) —
  the client must not expect a cutscene broadcast or a Tonya entity
  for them. Their S&F indices (60/61) are confirmed by the shared
  `func_166` case table, not by a per-file `func_724(N)` literal
  (only tonya1 calls `func_724(58)` literally).

### Research corrections found while building (not papered over)

1. **Stale v3 comment in `StorySyncEvents.cs`**: it claimed
   `MissionSyncServer.cs` "does not yet populate or relay the v3
   fields — it still sends the v2 arg counts". Wrong: the server
   already read args 2-5, stored the identity, broadcast it in
   `MissionStarted`, carried it in `MissionState`, and sent the
   mission id in `MissionEndedBroadcast` (with `PassedUnknown`). The
   comment is corrected in place; the only part that was half-true
   was the pass state (always `PassedUnknown`), which v4 now fixes by
   relaying the client's reported value.
2. **Tonya missions are NOT identical to tonya1** (verified per file,
   not assumed): tonya2–5 have no `func_209` activity-id write;
   tonya3/tonya4 have no cutscene, no Tonya ped, and no map trigger
   (phone-call starts); tonya3's fail handler is `func_674`,
   tonya4's is `func_673` (not `func_749`); tonya4's tow job is
   dynamic (carried in `Global_114963.f_19982.f_9`); tonya2's entry
   does not call `func_724(N)` with a literal. The profiles record
   each mission's own values.
3. **Profile vs. research note on Simeon/Jimmy**: D-armenian1 §3 /
   FULL-INTEGRATION-RESEARCH.md §7.3 said "leave alone" for Simeon
   and Jimmy (showroom-only, ~1 min). The v4 task lists them as
   shadow peds, so the profile shadows them. The difference is
   cosmetic either way; the profile follows the task.

## 4. What the client still needs

(The client builder owns this; the wire + profiles above are the
contract. Nothing below is built in this pass.)

1. **Send `StageUpdate`** on stage/blip change (throttled, on change
   only): enumerate objective blips (`GET_FIRST_BLIP_INFO_ID` /
   `GET_NEXT_BLIP_INFO_ID`), build the `sprite:type:x,y,z:model`
   signature, map it to the profile's stage/checkpoint list.
2. **Send `MissionFailed`** when the local instance fails (watch
   `Global_102486` → 9/10 or the slot-table bit 5 for story;
   `Global_114050[idx].f_6` for S&F) with the fail code where known
   and the last known checkpoint.
3. **Send `CarChoice`** (armenian1): read `Global_98895` when the
   choice is made and relay the raw value; on receiving it, write the
   same raw value to `Global_98895` before the choice point.
4. **Handle `CheckpointResync`**: terminate the mission script, set
   `Global_102486 = 10` / `.f_2 = checkpoint`, `START_NEW_SCRIPT`.
   (armenian1 only for now — tonya profiles have no checkpoints, so
   resync does not apply to them; fail propagation is their only
   re-sync lever.)
5. **Handle `MissionStarted` arg 6**: when `parallelCapable == 1`
   and a profile exists (`MissionProfiles.HasParallelProfile`), join
   in parallel — protagonist match, agree car choice, teleport to the
   trigger/host, `REQUEST_SCRIPT` → guard
   (`GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` == 0)
   → `START_NEW_SCRIPT(name, 1828)` → `SET_SCRIPT_AS_NO_LONGER_NEEDED`.
   When 0 or no profile, fall back to ghost mode (v3) / host-only.
   Send `parallelCapable` as `MissionStartRequest` arg 6 (host only).
6. **Send `MissionEnded` with args 1-2** (`missionId`, `passedState`
   from the §4.3 signals: slot-table bit 4 / `Global_80586` bit 1 for
   story, packed-stat bool for S&F). 1-arg sends still work but lose
   the pass signal.
7. **Offset/shadow pass** (client, per tick): offset the profile's
   `OffsetModels` (re-applied every tick — the script teleports them
   at stage boundaries; pause during cutscenes); shadow the profile's
   `ShadowPedModels` / `ShadowVehicleModels` (hide, keep alive, never
   delete, never move). Never offset the attached tow target car.
   Never touch the player ped / player-occupied vehicle.
8. **Cutscene handling**: tonya3/tonya4 have NO cutscene — do not wait
   for one. (v2 cutscene broadcast covers the missions that do.)

## 5. Ordered Windows test list (director)

Run on Legacy, SHVDN3 .188, both players on the same build. Test
mission: `armenian1`, both as Franklin, at Simeon's dealership.
Ghost mode stays available as the fallback at every step.

| # | Test | Settles |
|---|---|---|
| D-1 | Host starts armenian1; non-host receives `MissionStarted` with `parallelCapable == 1` and the "Parallel mode" chat line (not "Don't trigger a mission"); `/mission status` shows `Parallel: yes` + director line | v4 start handshake + status |
| D-2 | Non-host joins in parallel (START_NEW_SCRIPT); both repo cars exist, offset ~4–6 m lateral, re-applied per tick; no stacking, no explosion at Simeon's (the T-R1 go/no-go: 1 frame of overlap) | §5 offsetting |
| D-3 | Poll `Global_93213` bits + `Global_102486` on a pass and on a fail; confirm the indices hold on Legacy 3889 and the bits flip promptly | §4.3 pass/fail signals + global-index validation |
| D-4 | Host advances a checkpoint; non-host's client receives the relayed `StageUpdate` and displays the host's stage; both clients' `/mission status` director lines agree | Stage relay |
| D-5 | Host picks a car; non-host receives `CarChoice` with the same raw `Global_98895` value and its instance runs the same car | Car-choice relay |
| D-6 | Non-host fails while host passes (or vice versa); the other client receives `MissionFailed` and restarts from the checkpoint together | Fail propagation |
| D-7 | Non-host lags by two checkpoints (e.g. stays at CHOOSE_CAR while host reaches LOSE_COPS); director sends `CheckpointResync` to the non-host only, at most once per 30 s; the non-host's instance restarts at the host's checkpoint | Checkpoint resync + rate limit |
| D-8 | Full playthrough, both players: stage alignment, both pass, both saves advance (next mission unlocks for both) | The whole architecture |
| D-9 | Towing series: tonya1 first, then tonya2–5 in order. Tow truck offsets; attached target car moves with the truck on both clients (Q-T3: does RAGECOOP sync the attached vehicle as part of the tow truck's state, or drop it?); tonya3/tonya4 start by phone with no cutscene and no Tonya ped; each pass writes its own packed-stat bool (1099–1103) and the next Tonya mission triggers | Tonya profiles + attach sync |
| D-10 | Stale-client guard: a client that stops reporting stage (e.g. alt-tabs / crashes) receives NO resync after 60 s of silence | Resync freshness rule |

### v4.1 checks (Dec 3 playtest fixes — run these before D-9)

The Dec 3 tonya1 playtest showed the non-host's local tonya1
auto-triggering on walk-up, a skipped save backup, a black screen
after the join teleport gave up, and no intro-cutscene broadcast.
The v4.1 batch fixes all four; verify each on Windows:

| # | Test | Settles |
|---|---|---|
| D-11 | **Rogue-guard test (the priority):** non-host walks up to Tonya alone (host idle, no relay). The mission must NOT start locally — the client terminates the rogue `tonya1` thread and shows "Mission starts with the host — hold on." Then the host starts tonya1; the relay starts it cleanly on both machines (the double-start guard — "already running locally — joining that instance" — still applies to the relay case). Solo play (not on a server) and the host are unaffected. | Fix 1: non-host local-start guard |
| D-12 | **Backup-on-connect:** non-host connects and spawns; a `StorySyncBackup\<timestamp>\` folder appears under the GTA V profile BEFORE either player reaches a mission trigger. Join a mission later — no second backup, no mid-mission backup. (The old join-time backup is gone: by join time the local mission was often already active and the backup refused.) | Fix 4: SaveGuard ordering |
| D-13 | **Fade-in on abandon + 120 s cutscene wait:** non-host joins tonya1 while the ~76 s intro cutscene is playing. The join teleport waits for the cutscene (no ~10 s give-up). If the teleport is ever abandoned, the screen fades back in at once — it must never stay black. | Fix 3: black-screen fix |
| D-14 | **Intro-cutscene broadcast:** host walks up to Tonya; the intro cutscene starts BEFORE the mission flag goes true. The non-host still receives the broadcast (name unknown → notify-only) and the host's screen is not double-played. | Fix 5: broadcast gate |
| D-15 | **Server log file:** after a session, `RageCoop.Server.log` exists next to the server exe with the session's lines; the console still prints them too. The client log (`Scripts\RageCoop\Data\RageCoop.Client.log`) is unchanged (file only). | Fix 2: server log file |

### v4.2 checks (Dec 3 test 2 crash + parked-car despawn — run these before D-9)

| # | Test | Covers |
|---|------|--------|
| D-16 | **Non-host triggers first, host joins:** non-host walks up to Tonya and lets the intro cutscene play; host then starts tonya1. The rig must NOT crash — the mission must continue into the driving phase on both machines (the adopt path: "already running locally — joining that instance", no second `REQUEST_SCRIPT` / `START_NEW_SCRIPT`). The rig's screen must not stay black through the cutscene (no fade-out on the adopt path) and the join teleport must not yank the rig's player (skipped — already in the mission). | Fix 1 + 3: adopt-before-request, skip teleport |
| D-17 | **Adopt path — no REQUEST_SCRIPT on a running script:** same setup as D-16, but watch the rig's client log. It must contain "already running locally — joining that instance" and must NOT contain "requesting local instance" for `tonya1` after the join. If the thread-count native reads 0 during the cutscene, the `_rogueScript` record and the mission flag must still trigger the adopt. | Fix 1: adopt-before-request |
| D-18 | **Parked car survives spawn:** the rig's car must still be at its street slot a few seconds after the rig spawns in (BEFORE any mission) — check both cars, host's too. If it vanishes at spawn, watch the log: it should come back within ~5 s ("parked car was despawned — respawned at the street slot", fast first re-check) and then stay put; if it keeps vanishing and respawning in a loop, the mission-entity flag is not holding — report it. Also check the rig's `RageCoop.Client.Settings.xml` for `DisableTraffic` (if true, that is a second suspect — the traffic-off sweep — and should be turned off). The car must still be at its slot after the tonya1 intro as well. If it is present before the mission starts but gone *after* it starts, that is mission-area cleanup, not ambient despawn — report it (the re-check deliberately does not respawn mid-mission). | Fix 4: parked-car flag + protected registry + fast re-check |

### v4.3 checks (Dec 3 test 3 run 2 black screen + seamless start + the four fixes — run these before D-9)

The v4.3 batch locks down the SEAMLESS START (Cole's quality gate,
Dec 3 ~21:26 CST): trigger → cutscene → join → local instance →
teleport must work for the host AND the non-host, in BOTH orders.
Run 1 (rig-first) worked on v4.2; run 2 (host-first) froze the rig
black for 119 s. Both orders must work now.

| # | Test | Covers |
|---|---|---|
| D-19 | **Seamless start, HOST-first (the run-2 order — the priority):** host walks up to Tonya and triggers first; the rig walks up ~1 s later (same as run 2). BOTH intro cutscenes must play cleanly (each ~35 s, screen shows the scene, not black). The rig's client log must show the adopt ("already running locally — joining that instance", via the cutscene signal) and must NOT show "requesting local instance" for `tonya1` after the join. The rig's screen must never stay black: no fade-out over the cutscene (adopt path / NoFade), and the join teleport must be skipped (already in the mission). The host's cutscene broadcast must NOT interrupt the rig's local cutscene (no black screen, no cutscene stop on the rig). Both reach the tow-truck stage and play the mission. | Fix 1 + 2: cutscene-signal adopt, adopt before the cutscene wait, NoFade on cutscene, broadcast race closed |
| D-20 | **Seamless start, RIG-first (the run-1 order — regression):** rig walks up to Tonya first and lets the intro cutscene play; host then starts tonya1. Same expectations as D-19 (adopt, no crash, no black screen, both reach the tow-truck stage). Run 1 worked on v4.2 — it must still work. | Fix 1: seamless start, both orders |
| D-21 | **Stuck-cutscene watchdog (safety net only):** if a cutscene ever stalls (time not advancing), it must be stopped within ~10 s and the screen faded back in — the join must proceed, never wait 120 s. Hard to force on demand: if no stall happens naturally, this test is opportunistic (note it as not-triggered, not failed). If a stall DOES happen, the rig log must show "cutscene stuck (time not advancing for 10000ms …) — stopping it and fading the screen back in" and the screen must come back within ~10 s of the stall. The watchdog is NOT the fix for the start — D-19/D-20 are. | Fix 3: watchdog |
| D-22 | **Tonya flicker:** non-host walks up to Tonya BEFORE the mission flag flips (during the walk-up + the first ~29 s of the intro cutscene). Tonya must stay visible the whole time — no disappearing in and out as the non-host approaches. Once the mission is underway (flag true), the gate shadows her normally (the rig sees the host's Tonya, not a duplicate). | Fix 4: no ped shadowing in the interaction phase |
| D-23 | **Parked cars at the curb + host car not moved:** after both spawn in, the rig's car must be at the CURB in front of the house (Y≈-1458 for the tonya house, NOT mid-road Y≈-1460 as in test 3), on the house side of the road. The HOST's car must NOT have moved at all — it stays in the driveway where it spawned (check the host log: "host (slot 0) — car stays in the driveway"). If the rig's car despawns, it must respawn at its curb slot within ~5 s (re-check net). | Fix 5 + 6: curb offset + house side, don't move the host's car |
| D-24 | **Duplicate tow truck:** at the impound, the rig must see only ONE tow truck — his own local one, which he drives. The host's synced tow truck must be hidden (no second truck 5 m away). Same on the host (only one truck). NOTE the known limitation: the host's towed car may still be visible on the rig behind the hidden truck (the attached car is still synced) — report it if so, but it does not fail this test. | Fix 7: remote offset-model filter |
| D-25 | **Progress-flag relay:** host gets in the tow truck (the "wait for Tonya" prompt). The rig's game must catch up: the rig's player is warped into his local tow truck (if within 100 m of it) and/or Tonya gets in, and the rig's mission advances to the same stage (the "wait for Tonya" condition clears on both). Then the host attaches a car to the tow truck; the rig's local car must attach too (or the rig attaches it manually — if the rig's car is not near his truck, he drives it in and the retry attaches it). Check the logs for "sent progress flag" (host) and "host progress" (rig). | Fix 8: progress-flag relay |
| D-26 | **Host-car despawn note:** the host's car stays in the driveway through the whole session (never teleported to a street slot). If it despawns in the driveway, that is the game's ambient cleanup, not a StorySync move — report it (the mission-entity flag is NOT a guarantee: run 2 despawned at ~65 s despite the flag). The rig's re-check / respawn net still applies to the rig's car only. | Fix 6: host-car rule + despawn note |

## 6. Files

- `Shared/StorySyncEvents.cs` — v4 section added; stale v3 NOTE
  corrected. Nothing above the v4 section changed otherwise.
- `Server/MissionDirector.cs` — NEW. Director handlers + resync +
  director-state helpers (partial class `MissionSyncServer`).
- `Server/MissionSyncServer.cs` — v4 edits only: handler
  registration, `_parallelCapable`, `MissionEnded` extension,
  `EndMissionLocked(reason, passedState)`, adapted chat message,
  director line in `/mission status`, disconnect cleanup.
- `Shared/MissionProfiles.cs` — NEW. Six profiles (armenian1 +
  tonya1–5), data only.
- `Server/StorySync.Server.csproj` — added `MissionDirector.cs`;
  linked `MissionProfiles.cs`.
- `Client/StorySync.Client.csproj` — linked `MissionProfiles.cs`
  (only change; client Compile lines are the client builder's).
- This file (`StorySync/PARALLEL-MODE.md`).

## 7. Build status (this pass)

- Server: `~/.dotnet/dotnet build Server/StorySync.Server.csproj
  -c Release` → **0 errors, 1 warning** (MSB3277 SharpZipLib
  version conflict, pre-existing — from the RAGECOOP references, not
  this change).
- Client: NOT built in this pass (client builder's job). NOTE: the
  client project does not currently build on this Linux VM at all —
  20 errors / 1 warning, all in pre-existing client files
  (`CustomEventReceivedArgs` not found — the `RageCoop.Client`
  reference does not resolve here), identical with and without the
  new `MissionProfiles.cs` link. Zero errors in `MissionProfiles.cs`
  or `StorySyncEvents.cs`; the shared files compile clean into the
  server DLL, and `MissionProfiles.cs` uses only C# ≤ 7.3 syntax.
- Windows in-game verification: none yet — tests D-1–D-10 above are
  all still to run.

## 8. v4.1 fix batch (Dec 3, 2026 — staged as fork-push19, NOT pushed)

Five fixes from the Dec 3 tonya1 playtest diagnosis (see TESTING.md
§0 and the D-11–D-15 checks above). No wire, profile, or mission-logic
changes.

1. **Non-host local-start guard** (`Client/ParallelMissionClient.cs`):
   per-tick poll over the 6 profiles via the existing
   `IdentifyRunningParallelMission()`; a profile script running with no
   parallel session and no local instance starting/running is
   terminated (`TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME`, hash
   `0x9DC711BC69C548DF` verified by reflection against SHVDN3.188) and
   the player is notified once ("Mission starts with the host — hold
   on."). Deferred while a cutscene is active, then terminated before
   gameplay. Never fires solo, as host, while parallel-joined, or for
   our own instance. 5 s cooldown after leaving a mission (and after a
   guard terminate) so a dying thread is not re-terminated / re-notified.
   `AbortLocalInstance()` now shares the `TerminateScript` helper.
   Session-host state reaches the client via new `NoteSessionHost()` +
   `OnDisconnected()`, driven from `MissionSyncClient.OnTick` /
   `!IsOnServer`.
2. **Server log file** (`RageCoop.Core/Logger.cs`): `Flush()` now writes
   console AND file independently (was either/or — the server never
   wrote its log). The logger thread always waits for `LogPath` and
   deletes the old file once (removed the `if (!UseConsole)` gate,
   file open guarded against null `LogPath`). Client logger unchanged
   (file only). A failed file write re-queues only when `UseConsole`
   is false, so console output is never duplicated.
3. **Fade-in on teleport abandon** (`Client/ParallelMissionClient.cs`,
   `Client/MissionParty.cs`): `TeleportRetryTimeoutMs` 10 s → 120 s
   (the tonya1 intro takes ~76 s wall); the abandon path calls
   `MissionParty.FadeIn()` at once; Tick's fade-in block does not mark
   `_fadeInDone` while a cutscene is active (retries after it ends);
   `FadeIn()` always issues `DO_SCREEN_FADE_IN` (dropped the
   `_isFadedOut` early return, so retries actually re-issue).
4. **SaveGuard backup ordering** (`Client/ParallelMissionClient.cs`,
   `Client/MissionSyncClient.cs`, `Client/SaveGuard.cs` header): new
   `TryBackupSaveOnConnect()` — once per session, non-host only, as
   soon as the session host is known and no mission is active. The
   join-time `BackupOnJoin` call in `EnterParallelMode` is removed
   (by join time the local mission was often already active and the
   backup refused). A refused attempt is NOT consumed — it retries
   after the mission ends. Never backs up mid-mission.
5. **Cutscene broadcast gate** (`Client/CutsceneSync.cs`):
   `OnWatcherCutsceneStarted` no longer returns early when the mission
   isn't active — intro cutscenes (which start before the flag goes
   true) are now reported, with the name left "" when unknown
   (notify-only); the server still only broadcasts the session host's
   reports. `Tick()` resets a tentative intro session once neither a
   mission nor a cutscene is active, so an ambient cutscene doesn't
   poison the next mission's cutscene order. `CutsceneWatcher.cs:645`
   needs no change (the watcher only sends when it knows the name;
   the CutsceneSync fallback is the sender in native-only mode).

Build status (this pass): server `~/.dotnet/dotnet build
Server/StorySync.Server.csproj -c Release` → **0 errors, 2 warnings**
(pre-existing MSB3277 SharpZipLib). Client compile-check (scratch
net48 project, LangVersion 7.3, real SHVDN3.188 + real
`RageCoop.Core.dll` built from source, stub `RageCoop.Client.dll`
declaring only the used API surface) → **0 errors, 34 warnings**
(33 pre-existing CS0618 obsolete-API calls + 1 stub-only CS0067;
the v4.1 edits added no new warnings). No in-game behaviour verified
— D-11–D-15 are the Windows gate for this batch.

## 9. v4.2 fix batch (Dec 3, 2026 — staged as fork-push20, NOT pushed)

Four fixes from the Dec 3 tonya1 test 2 crash (rig crashed at
20:14:19, the exact tick the intro cutscene ended; last rig log line
is the join teleport) and the parked-car despawn (rig's car vanished
from the street slot after parking, test 1 and test 2). No wire,
profile, or mission-logic changes.

1. **Adopt before request** (`Client/ParallelMissionClient.cs`):
   the join's `RequestLocalInstance` called `REQUEST_SCRIPT('tonya1')`
   on the already-running mission script — the 'already running'
   guard lived in `DriveLocalInstance`, which runs AFTER
   `RequestLocalInstance` in Tick, so the dangerous call happened
   before the check. Now the already-running check runs FIRST, in
   four places: `EnterParallelMode` (non-host, before the
   switch/teleport chain), `DriveTeleportRetry` (before moving the
   player), Tick's `_startPending` block (before
   `RequestLocalInstance`), and at the top of `RequestLocalInstance`
   itself (belt-and-braces, before `REQUEST_SCRIPT`). When it fires,
   `AdoptLocalInstance` adopts the running instance (`_localState =
   Running`, `_localThreadId = 0`, `_startPending = false`) and
   `REQUEST_SCRIPT` / `START_NEW_SCRIPT` are never called for it.
   The check is `IsProfileScriptRunningLocally`, three signals in
   order: (a) the v4.1 rogue guard's `_rogueScript` naming this
   script (in-memory, immune to the cutscene unreliability —
   `EnterParallelMode` deliberately does NOT clear it; the adopt
   consumes it); (b) the thread-count native; (c) the mission flag
   (`Game.IsMissionActive` while joining this profile — cannot
   distinguish a non-profile mission, so it does not fire when the
   rogue guard knows a DIFFERENT profile is running). Never true
   while `_restarting` (checkpoint restarts terminate first and
   `DriveLocalInstance`'s guard owns that case). The
   `DriveLocalInstance` guard stays as a second line of defence.
2. **Settle delay after the cutscene**
   (`Client/ParallelMissionClient.cs`): the join teleport waited out
   the cutscene and then landed on the exact tick it ended, while
   the mission script was doing post-cutscene setup. Now a teleport
   that waited out a cutscene waits a further 1500 ms
   (`PostCutsceneSettleMs`) after `Game.IsCutsceneActive` goes
   false before moving the player. A teleport that never waited on
   a cutscene lands at once. The fade-in block is unchanged (it
   already retries after the cutscene ends).
3. **Skip the teleport when already in the mission**
   (`Client/ParallelMissionClient.cs`, `Client/MissionParty.cs`):
   when the local instance is already running (the adopt case), the
   player is already at the mission — the join teleport is skipped
   (`_teleportDone = true`, no move) and the protagonist switch is
   skipped too (the player is already the mission's protagonist).
   The party banner still shows, via new
   `MissionParty.JoinPartyNoFade` (no fade-out — fading out would
   only black the screen over the mission's own cutscene);
   `JoinParty` is now a thin wrapper over a shared core.
4. **Parked car: mission-entity flag + protected registry +
   fast re-check / respawn** (`Client/SpawnParking.cs`,
   `Client/MissionGateV3.cs` (both copies),
   `RageCoop.Client/Sync/EntityPool.cs`,
   `RageCoop.Client/WorldThread.cs`): Cole corrected the timing
   (Dec 3 ~20:30 CST) — the car vanishes when the rig FIRST SPAWNS
   in, BEFORE anything is done, not at Tonya's and not when the
   mission starts. Cause investigation (code reads only, no game
   run): SpawnParking only moves the car (never deletes it); the
   personal vehicle is created engine-side at spawn (main.c has
   only 10 `CREATE_VEHICLE` calls, all mission-specific) and no
   script flags it a mission entity at spawn — main.c:98218 only
   marks the vehicle the player is IN, on a cleanup path.
   EntityPool's gate-delete needs a stable local mission flag
   (500 ms EdgeGuard — false at spawn) and its soft-limit delete
   only fires on the first pickup tick, before the parking move
   the logs prove happened, so neither fits the move-then-vanish
   timing; WorldThread's traffic-off delete runs at connect
   (before the move) and only when `DisableTraffic` is true
   (default false). Net: the despawn is the game's own ambient
   cleanup of an unflagged, unoccupied car within seconds of
   spawn. The fix stops it at the source AND keeps a safety net:
   (a) right after parking (and on every respawn) the car is
   marked a mission entity (`SET_ENTITY_AS_MISSION_ENTITY`,
   (handle, true, true)) so the game will not ambient-despawn
   it; (b) its handle is registered as protected in
   `MissionGateV3` (`ProtectVehicle` / `UnprotectVehicle` /
   `IsProtectedVehicle`) — `TryShadowAtPickup` and the sweep
   refuse protected handles, EntityPool's gate-delete, soft-limit
   and already-synced-cleanup paths skip them, and WorldThread's
   traffic-off vehicle sweep skips them — so the flag does NOT
   make the gate shadow the player's own car (the conflict that
   blocked the flag before; `IsExcluded` still does not cover an
   unoccupied parked car, the registry is what closes it).
   Handles are per-session: unregistered on respawn (old handle)
   and on disconnect. (c) The re-check + respawn stays as the
   safety net: after a successful parking pass, the car's model,
   street-slot position, heading, colour indices
   (`GET_VEHICLE_COLOURS`) and plate
   (`GET_VEHICLE_NUMBER_PLATE_TEXT`) are recorded per
   protagonist; the FIRST re-check runs ~5 s after parking
   (`FirstRecheckDelayMs`) — the despawn happens within seconds,
   so the car should come back almost at once — then ~30 s
   periodic (host and non-host alike). A respawn logs "parked
   car was despawned — respawned at the street slot". Never
   respawns mid-mission (the mission may be using the car as a
   mission vehicle), while the player is in a vehicle, or during
   a cutscene. Colours and plate go through natives — SHVDN3.188
   has no `Vehicle.PrimaryColor` / `NumberPlate` properties
   (verified by reflection). Custom RGB is NOT restored (no
   `IS_VEHICLE_*_COLOUR_CUSTOM` in the .188 Hash enum to tell
   whether the paint is custom) — a custom-painted personal car
   respawns with its standard colour indices (cosmetic only).
   The EntityPool / WorldThread / MissionGateV3 (RageCoop.Client
   copy) edits are REVIEW-VERIFIED ONLY, NOT compiled — the
   first full Windows build of `RageCoop.Client.dll` is their
   gate (see `EntityPool-v4-PATCH-NOTE.md` §6).

Build status (this pass, verified): server
`~/.dotnet/dotnet build Server/StorySync.Server.csproj -c Release`
→ **0 errors, 1 warning** (pre-existing MSB3277 SharpZipLib).
Client compile-check (scratch net48 project, LangVersion 7.3, real
SHVDN3.188 + real `RageCoop.Core.dll` built from source, stub
`RageCoop.Client.dll` declaring only the used API surface, incl.
the new `MissionGateV3.ProtectVehicle` / `UnprotectVehicle` /
`IsProtectedVehicle` — scratch kept at `/tmp/storysync-check42/`)
→ **0 errors, 34 warnings** (33 pre-existing CS0618 obsolete-API
calls + 1 stub-only CS0067; the v4.2 edits added no new warnings).
The EntityPool / WorldThread / MissionGateV3 (RageCoop.Client copy)
edits are review-verified only, NOT compiled — see fix 4 above.
No in-game behaviour verified — D-16–D-18 are the Windows gate
for this batch.

## 10. v4.3 fix batch (Dec 3, 2026 — staged as fork-push21, NOT pushed)

Seven items from the Dec 3 tonya1 test 3 runs (run 1: no crash,
mission played ~4.5 min to the impound, both ended passedState 0 —
a QUIT artifact, Cole shut both rigs off mid-mission at the tow-truck
stage, NOT a genuine fail; the pass/fail inference is UNCHANGED) plus
Cole's direction (Dec 3 ~21:26 CST) that the stuck-cutscene watchdog
is a safety net ONLY — the seamless start must be locked down before
this build launches. The v4.3 wire adds one event (`ProgressFlag`).

### Root cause: the run-2 black screen (host-first order)

The rig's locally-triggered `tonya_mcs_1` froze at
`cutsceneTimeMs=0` for 119 s (START 21:15:29, END 21:17:28, time
never advanced) and the screen stayed black until the host closed
the game. Established from the rig log (`rig-logs4`) + `tonya1.c` +
the code — three suspects ruled OUT, one StorySync bug found:

- The broadcast did NOT freeze it. `HandleBroadcast` is notify-only
  on an empty name, and `AbandonCurrent` returns early when Idle
  (no `STOP_CUTSCENE_IMMEDIATELY`, no `REMOVE_CUTSCENE`) — the
  broadcast touched nothing. The host's broadcast arrived the same
  tick the rig's cutscene started, but it was a no-op.
- The join did NOT freeze it. The freeze predates the join by 15 s
  (cutscene 21:15:29, join 21:15:44).
- The freeze itself is a GAME-level cutscene-system stall (the
  cutscene asset loaded — `totalDurationMs=34833` was read — but
  playback never began; likely a streaming/asset-load race at the
  moment both players triggered within 1 s). The mission script
  itself advanced past it: the impound blip + tow truck appeared at
  21:16:23, which `tonya1.c` (`func_560` case 0) creates only after
  `HAS_CUTSCENE_FINISHED` — so the script and the cutscene system
  disagreed (script moved on, `IsCutsceneActive` / time stayed
  frozen). It is NOT reproducible from StorySync code alone, and
  the identical cutscene played fully in run 1 with the same
  concurrent trigger + broadcast.
- THE STORYSYNC BUG: a single stalled cutscene wedged the entire
  join. The join took the NORMAL path (not adopt) because the adopt
  check failed — the rogue guard had not fired yet (the join at 15 s
  beat the 16–18 s thread-count lag), the thread-count was 0, and
  the mission flag was false — and the check had NO signal for "a
  cutscene for this profile is currently active". The normal path
  faded out (`JoinParty`) and armed a teleport + `_startPending`;
  `DriveTeleportRetry` waits on `IsCutsceneActive` and the adopt
  check inside it sat AFTER the cutscene wait, so it was
  unreachable while a cutscene was active; `_startPending`
  requires `_teleportDone`, so `RequestLocalInstance` never ran.
  The join waited the full 120 s timeout; the mission ended at
  119 s, just before it, so the fade-in on abandon never ran.
- THE BROADCAST RACE (real, even though it was a no-op in run 2):
  the parallel-mode suppression checked `IsCutsceneActive` at
  broadcast arrival; the broadcast arrived the same tick the local
  cutscene started, so the check read false and the flow fell
  through to `AbandonCurrent` — a no-op that time ONLY because
  CutsceneSync happened to be Idle. Had it been Loading,
  `REMOVE_CUTSCENE` would have run against the just-starting
  local scene.

### Start model decision (Cole's quality gate)

Model (a) — the non-host must NOT trigger locally — is REJECTED:
the trigger is in the game's own `tonya1` script (proximity to
Tonya); there is no fast signal to prevent it (thread-count lags
16–18 s, the mission flag flips at ~29 s, the watcher fires only
after the cutscene starts), and preventing it would require
yanking the player away from Tonya. Model (b) — BOTH trigger
locally — is what the code and `tonya1.c` support: both players
walk up to Tonya, the game starts `tonya1` for each, each plays
their own cutscene, and the director joins them. v4.3 locks (b)
down so both orders work: the adopt fires during the intro
cutscene (fix 1), the broadcast can never touch a starting
cutscene (fix 2), and a stalled cutscene is bounded to ~10 s
and never blocks the join (fix 3, safety net).

1. **Seamless start — cutscene-signal adopt + adopt before the
   cutscene wait + no fade over a cutscene**
   (`Client/ParallelMissionClient.cs`): `IsProfileScriptRunningLocally`
   gains a FOURTH signal — a cutscene is active AND the player is
   within `CutsceneAdoptRadiusM` (150 m) of the profile's trigger
   (new `IsProfileCutsceneActiveLocally`; tonya1 stages the player
   at ~(81,-1479), ~95 m from Tonya's trigger (-14,-1473);
   armenian1 stages at Simeon's, ~0 m; tonya3/4 have no trigger
   and no cutscene, so the signal does not apply). This makes the
   join take the ADOPT path (no fade, no switch, no teleport) even
   when the thread-count native has not caught up — in run 2 it
   would have adopted at 21:15:44 instead of fading out over the
   stuck cutscene. `DriveTeleportRetry` now checks the adopt BEFORE
   the cutscene wait (in v4.2 it sat after it and was unreachable
   while a cutscene was active). `EnterParallelMode`'s non-adopt
   path uses `JoinPartyNoFade` when a cutscene is active (never
   fade out over a cutscene — the cutscene controls the fade).
2. **Broadcast race closed** (`Client/CutsceneSync.cs`):
   `HandleBroadcast` in parallel mode now returns at once (log +
   notify only) — it NEVER auto-plays a broadcast and NEVER calls
   `AbandonCurrent`. The parallel model is "each instance plays its
   own cutscene", so the broadcast auto-play path is dead code
   there, and the old "different name falls through to v2
   auto-play" was a ghost-mode holdover (in parallel mode the
   instances play the same mission, so a differing name means they
   have diverged, and interrupting the local scene is still
   wrong). This closes the same-tick race from run 2 regardless
   of CutsceneSync's state. Ghost mode (ParallelMode false) is
   unchanged — the v2 auto-play path still runs there.
3. **Stuck-cutscene watchdog — SAFETY NET ONLY**
   (`Client/CutsceneWatcher.cs`, `Client/CutsceneSync.cs`,
   `Client/MissionSyncClient.cs`): the watcher tracks the last
   time `GET_CUTSCENE_TIME` advanced; if a cutscene is active but
   its time has not advanced for `StuckCutsceneThresholdMs`
   (10 s), it stops it (`STOP_CUTSCENE_IMMEDIATELY`) and fades
   the screen back in (`DO_SCREEN_FADE_IN`, 500 ms) and logs it.
   Works for ANY cutscene, including one the local mission script
   started (not StorySync). Enabled by `MissionSyncClient` while
   on a server (the watcher only ticks there). New
   `CutsceneWatcher.IsCutsceneStuck()` + `CutsceneSync.IsCutsceneStuck()`
   accessors; `DriveTeleportRetry` treats a stuck cutscene as
   ended (proceeds with the join instead of waiting the 120 s
   timeout — and clears the post-cutscene settle, since a stuck
   cutscene never really played). This bounds any game-level
   stall to ~10 s; it is NOT the fix for the start (fixes 1–2
   are). Hashes verified by reflection against SHVDN3.188:
   `STOP_CUTSCENE_IMMEDIATELY` 0xD220BDD222AC4A1E,
   `GET_CUTSCENE_TIME` 0xE625BEABBAFFDAB9.
4. **Tonya flicker** (`Client/MissionGateV3.cs`, BOTH copies —
   kept byte-identical): the gate no longer shadows mission peds
   during the interaction / trigger phase (`ParallelActive &&
   !LocalMissionActive` — new `IsInteractionPhase()`). Applied in
   `TryShadowAtPickup` (peds are recorded in `_unmatched` but not
   shadowed), in the sweep's re-validation step (a ped shadowed
   before the phase is un-hidden during it), and in the sweep's
   re-match step (peds are skipped while the phase lasts, and
   shadowed once the mission is underway). Vehicles are
   unaffected (the tow truck is an offset model and is never
   shadowed anyway); ghost mode is unaffected (`ParallelActive`
   is false there). The mission flag flips ~29 s into the tonya1
   cutscene, so the phase covers the walk-up + the first half of
   the intro. The `MissionGateV3` (RageCoop.Client copy) edit is
   REVIEW-VERIFIED ONLY, NOT compiled — the first full Windows
   build of `RageCoop.Client.dll` is its gate.
5. **Parked cars at the curb** (`Client/SpawnParking.cs`):
   `CurbOffsetM` 2.5 m → 4.5 m (a two-lane road is ~7 m wide, so
   the centreline-to-curb is ~3.5 m; a car centre at 4.5 m puts
   its road-side edge at the curb, fully off the road) AND the
   lateral direction is now TOWARD THE HOUSE instead of a fixed
   "right" (`ComputeSlotPosition` takes the player's position —
   the player spawns at the house — and flips the lateral vector
   when it points away from the player). Dec 3 test 3 put both
   cars at Y≈-1460, mid-road; the fix puts them at Y≈-1458, at
   the curb in front of the house. The re-check / respawn uses
   the recorded slot position, so respawns land at the curb too.
6. **Do NOT move the host's car** (`Client/SpawnParking.cs` —
   NEW RULE, Cole Dec 3 ~21:19 CST): the parking pass skips the
   host entirely (slot 0) — only non-host (joining) players'
   cars are parked; the host's car stays in the driveway where
   it spawned. Guarded by `_slotAssigned` (set in `SetSlot`):
   until it runs, `_slot` 0 is just the default, not "host".
   This also sidesteps the host-car despawn. DESPAWN NOTE: the
   mission-entity flag is NOT a guarantee — in run 2 the host's
   car despawned at 21:14:53 (~65 s after parking) DESPITE the
   flag (in run 1 it held); the re-check / respawn net is what
   saved it (new handle 194051). The net stays for the rig's
   car; the flag is documented as unreliable, not a fix.
7. **Duplicate tow truck** (`RageCoop.Client/Sync/Entities/Vehicle/SyncedVehicle.cs` —
   REVIEW-VERIFIED ONLY, NOT compiled): `Update()` now skips
   creating `MainVehicle` for a REMOTE vehicle whose model is a
   parallel offset model while `MissionGateV3.IsParallelOffsetModel`
   (the other player's tow truck / repo car) — each player drives
   their own local copy, and the remote copy would be a duplicate
   (Dec 3 test 3 run 1: the rig saw a second tow truck at the
   impound). The `SyncedVehicle` stays in the pool (position
   updates still flow, so the gate's remote snapshots still see
   it); if a `MainVehicle` was already created (e.g. before
   parallel mode activated) it is hidden (`IsVisible = false`)
   and restored (`_parallelOffsetHidden` flag) when the filter
   stops applying. Symmetric both directions (also hides the
   rig's truck on the host; applies to armenian1's offset cars).
   KNOWN LIMITATION: the attached target car is still synced
   (vehicle sync carries no attachment parent), so the host's
   towed car may still be visible on the rig behind the hidden
   truck.
8. **Progress-flag relay** (`Shared/StorySyncEvents.cs`,
   `Server/MissionDirector.cs`, `Server/MissionSyncServer.cs`,
   `Client/MissionSyncClient.cs`, `Client/ParallelMissionClient.cs`):
   new wire event `ProgressFlag` (username, missionId, flagId,
   value) + flag ids 1 = player in tow truck, 2 = Tonya in tow
   truck, 3 = car attached; the director relays it unchanged
   (`OnProgressFlag`, like `CarChoice`); the client routes it to
   `ParallelMissionClient.HandleProgressFlag`. The host POLLS its
   local conditions every tick (`PollProgressFlags`, tonya
   profiles only) and SENDS on change; the non-host RECORDS the
   host flags and APPLIES them every tick while the local
   condition is not met (so a player who drives to the impound
   later still catches up). The apply is CONDITION-REPLICATION,
   not a flag write — the stage is a script local (tonya1
   `iLocal_3335` in `func_560`, verified in `tonya1.c`) and is
   not writable from SHVDN: the non-host warps its player into
   its local tow truck (`Ped.SetIntoVehicle`, Driver seat) when
   within `ProgressWarpRadiusM` (100 m — else it notifies "drive
   to the impound" and retries on arrival), warps Tonya in
   (Passenger seat, no distance gate — she is an NPC), and
   attaches the nearest mission-flagged vehicle within
   `ProgressAttachRadiusM` (15 m) of the truck
   (`ATTACH_VEHICLE_TO_TOW_TRUCK`, hash 0x29A16F8D621C4508
   verified by reflection; never attaches a tow truck or random
   traffic — the target must be a mission entity and not an
   offset model). Condition reads use
   `GET_ENTITY_ATTACHED_TO_TOW_TRUCK` (0xEFEA18DCF10F8F75) and
   `Ped.CurrentVehicle`. The local tow truck is found as a
   mission-flagged offset-model vehicle; Tonya as a
   mission-flagged `ig_tonya` ped. Generic where it falls out
   (any tonya profile with a tow-truck spawn); armenian1 has no
   tow truck, so the poll is a no-op there.

Build status (this pass, verified): server
`~/.dotnet/dotnet build Server/StorySync.Server.csproj -c Release`
→ **0 errors, 1 warning** (pre-existing MSB3277 SharpZipLib).
Client compile-check (scratch net48 project, LangVersion 7.3, real
SHVDN3.188 + real `RageCoop.Core.dll` built from source, stub
`RageCoop.Client.dll` declaring only the used API surface — scratch
kept at `/tmp/storysync-check43/`) → **0 errors, 33 warnings**
(all pre-existing CS0618 obsolete-API calls; the v4.3 edits added
no new warnings). The `MissionGateV3` (RageCoop.Client copy) and
`SyncedVehicle` edits are review-verified only, NOT compiled —
the first full Windows build of `RageCoop.Client.dll` is their
gate (see `EntityPool-v4-PATCH-NOTE.md` §7). No in-game behaviour
verified — D-19–D-26 are the Windows gate for this batch.
**v4.3 is a NIGHTLY** (Cole, Dec 3 ~20:54 CST — the nightly split
takes effect from this build; it needs the two workflow drafts
committed via GitHub Desktop before the push, or it lands on
Legacy a third time).
