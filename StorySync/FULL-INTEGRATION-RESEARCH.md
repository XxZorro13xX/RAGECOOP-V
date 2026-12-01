# Full integration of a non-host player into the host's story mission

**StorySync research — background, not urgent. Date: 2026-12-01. Local only,
nothing pushed. This may supersede the ghost-mode v3 design later.**

**Status: COMPLETE. All three research threads are resolved (one blocked —
see §9).**

## 0. The goal, in the user's words (Nov 30 ~21:09 CST)

> The most ideal way would be the other player able to integrate fully into
> the host's mission. Duplicate cars would be permitted so both could play
> but the spawning would have to be changed so that they did not spawn on
> each other. Even if it had to be perfected per mission.

Restated as requirements:

1. **Full integration, not ghost/observer.** The non-host actually plays the
   mission — objectives, blips, pass/fail — in their own game, and their
   save advances when they complete it.
2. **Duplicate cars permitted.** Each player drives their own mission
   vehicle. Duplication of vehicles is acceptable.
3. **No stacking.** Entities must not spawn on top of each other. Spawn
   positions have to be changed/offset.
4. **Per-mission perfection is acceptable.** Hand-authored, per-mission
   tuning is fine — the solution may be built mission by mission, not as one
   generic mechanism.

## 1. Where this starts from (prior findings)

Full reports: `research/A-mission-start.md`, `research/B-duplicate-suppression.md`,
`research/C-completion-push.md`; design: `SHARED-MISSION-DESIGN.md`.

| Finding | Status |
|---|---|
| No native joins a player to another game's running script thread. | VERIFIED-HERE (research A, reflected SHVDN3 .188) |
| `START_NEW_SCRIPT` with a mission script name creates a second, independent mission instance (own entities, objectives, pass/fail). | VERIFIED-HERE (native exists, `0xE81651AD79516E48`); instance independence is the engine's script-thread model |
| Objectives cannot be relayed live — no native exposes the host's current objective *string*. | VERIFIED-HERE (research A) — **but see §4.2: blips are observable, which is new** |
| Stats alone cannot push a real mission completion. No per-mission completion stat exists; unlocking is driven by mission scripts' saved state. | VERIFIED-HERE (research C, `spstatssetup.xml`) — **corroborated at script level in this pass: armenian1's pass path writes globals only, no `STAT_SET_INT` for completion (§7.4)** |
| Real progression requires the non-host to actually complete the mission in their own game. | Consequence of the above — this is exactly why full integration is the ideal |
| Duplicate suppression can be made safe by *shadowing* (hide, never delete) local copies matching host-synced ones. | Design in research B; load-bearing assumption NEEDS-WINDOWS-TEST |
| `EntityPool` has no detach-without-delete; the non-host mission-entity filter sits at the pickup loops. | VERIFIED-HERE (research B; re-confirmed in this pass — see §5) |
| Stack size for `START_NEW_SCRIPT` of a mission script is unknown (only observed value: 1828, for `mission_stat_watcher`). | UNVERIFIED — empirical Windows test path already exists (research A, test T1) |

### 1.1 Correction to prior research (this pass)

**Research A stated that SHVDN exposes no script-global read/write API.
That is wrong.** `GTA.Native.GlobalVariable` exists in the bundled SHVDN3
.188, verified by reflection on this VM (2026-12-01):

- `GlobalVariable.Get(int)` — get a global by index
- `Read<T>()` / `Write<T>(T)` — read/write values
- `WriteString(string, int)`, `SetBit(int)`, `ClearBit(int)`,
  `IsBitSet(int)`
- `GetStructField(int)`, `GetArray(int)`, `GetArrayItem(int, int)` —
  struct/array navigation
- `MemoryAddress` property

This re-opens levers research A had ruled out: the mod **can** read the
mission-flow globals (fail/checkpoint state, passed/failed bits, car
choice) and write the car-choice global and the checkpoint-restart global.
**Caveat (build fragility):** global indices shift between game builds.
The indices in §7 come from the decompiled scripts (calamity-inc repo,
branch `senpai` — target build not stated there), so every index must be
validated on Legacy 3889 before use — by reading the global in-game and
sanity-checking its value (e.g. the passed-bit is 0 before the mission and
1 after a known pass). Do not hardcode indices without that check.

## 2. Recommended solution: parallel instances + spawn offsetting + server director

### 2.1 The shape

Both players run the **same mission script locally** (`START_NEW_SCRIPT`
with the mission's script name). Each instance is real: objectives, blips,
pass/fail, and save progression are all local and genuine. The mod's job is
to make the two parallel instances *feel like one shared mission*:

1. **Synchronised start (§3).** Host triggers normally; the server
   broadcasts mission identity (script name, protagonist); each non-host
   starts the same script (request → guard → start), with protagonist
   match, the **same car choice** as the host, and a teleport to the
   trigger/host first.
2. **Spawn offsetting (§5).** The non-host's mission entities are handled
   per entity type and per driving mode: **player-driven mission vehicles
   are duplicated, offset (re-applied every tick), and synced** — each
   player drives their own car; **recording-driven vehicles and all mission
   peds are shadowed** (hidden, kept alive, never deleted, never moved) so
   the player sees only the host's copy while their local script still
   drives its own.
3. **Mission director (§4).** The server relays mission identity, stage
   (via blip signatures), fail, and outcome, and re-syncs a lagging
   instance via the game's own checkpoint-restart mechanism. It does not —
   and cannot — force the non-host's script to a stage.
4. **Outcome handling (§6).** Each instance passes/fails on its own. The
   host's outcome is relayed; a fail is propagated so both instances
   restart together. The non-host keeps playing until their own instance
   ends; their own save advances when they pass.

### 2.2 Why this is the recommendation (and what it is not)

- It is the **only** architecture in which the non-host's save genuinely
  advances: their own mission script records the pass in their own save
  (research C §6, alternative 1; now confirmed at script level for
  armenian1 — §7.4). Ghost mode cannot do this; stat pushes cannot do
  this; achievements cannot do this.
- It accepts the engine's constraint instead of fighting it: script threads
  are local to one game, so "one shared instance" is not something the
  engine offers. Two instances, kept in step, is the achievable form of
  "the same mission".
- It is **not** a networked script: it does not use Rockstar networking at
  all (RAGECOOP uses its own Lidgren relay; prior research B verified
  RAGECOOP never touches Rockstar network ownership). Nothing here depends
  on a Rockstar session.
- It is **not** generic: it is per-mission by design, per the user's
  instruction. Each mission gets an authored profile (§7).

### 2.3 What it requires from v2/v3 (changes, not rewrites)

- **MissionGate: a third mode ("parallel").** v2 deletes non-host mission
  entities; v3 (ghost) shadows them and never deletes. Full integration
  needs: non-host mission **vehicles that the player drives** are picked up
  and synced (after offsetting); non-host mission **peds and
  recording-driven vehicles** are shadowed (not synced, hidden). Deletion
  stays off in all shared-mission states. The gate sites are the same three
  places research B identified (ped pickup, vehicle pickup, already-synced
  cleanup) — a per-type branch at each, not a redesign. The v3
  `DELETE_ALLOWED` condition
  (`!SharedMissionActive && LocalMissionActive && !IsMissionHost`) is
  unchanged: deletion still applies only to rogue local missions.
- **A spawn-offsetting pass** in the client (new): persistent per-tick
  enforcement of the authored offset on the non-host's player-driven
  mission vehicles (§5).
- **A mission director** on the server + client (new): mission identity,
  stage (blip signatures), fail propagation, checkpoint-restart re-sync,
  outcome relay (§4).
- **A relationship-group fix** on synced mission peds (new, §5.4):
  RAGECOOP issue #88 shows mission NPCs read as enemies (red dots) on
  other clients because relationship groups are per-game.
- **Per-mission data** (§7): script name, protagonist, trigger/starting
  position, spawn inventory with per-entity rules and offsets, stage list,
  blip→stage map, checkpoint names.

## 3. Synchronised start

1. Host triggers the mission normally (walk into the trigger). Host client
   detects the flag edge (existing `PollMissionFlag`) and sends
   `MissionStartRequest` as today; server grants the lock and broadcasts
   `MissionStarted` extended with mission id/script/display name/protagonist
   (v3 protocol extension, already prototyped).
2. Each non-host, on `MissionStarted`:
   a. Resolves the mission's protagonist; if it doesn't match the current
      character, switch via the v2 cutscene-switch discipline
      (snapshot/restore + `Game.Player.ChangeModel`).
   b. **Agree the car choice.** Where the mission offers a vehicle choice
      (armenian1: `ninef2` vs `rapidgt2`), the choice is persisted in a
      global (`Global_98895` for armenian1, read on restart — VERIFIED in
      the decompiled script) and the two instances run different
      choreography (different recordings per car) if they disagree. The
      director relays the host's choice; the non-host writes it to the
      global **before** the choice point (NEEDS-WINDOWS-TEST that writing
      it pre-choice works — §7.5).
   c. Teleports to the trigger area / next to the host, so the script's
      expectations about player position hold (prior research A: whether a
      directly-started script teleports the player or expects them in place
      is UNVERIFIED — starting from the trigger is the safe assumption).
   d. `REQUEST_SCRIPT(name)` → poll `HAS_SCRIPT_LOADED` → guard with
      `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` (must be 0)
      → `START_NEW_SCRIPT(name, stackSize)` → `SET_SCRIPT_AS_NO_LONGER_NEEDED`.
      Stack size: try 1828 first (the only observed value, research A),
      then the value from the script's metadata — UNVERIFIED, Windows test
      T1 in research A settles it.
   e. The client's own flag edge must not be mistaken for a mission start
      (same protocol detail as ghost mode: track "I started this because
      the host did" separately from "my own trigger").
3. Abort path: `TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME` (verified native,
   `0x9DC711BC69C548DF`); leftovers NEEDS-WINDOWS-TEST (research A, T7).

## 4. The mission director: what can be observed and relayed

The director's job is awareness, coordination, and re-sync — not control.
It cannot set the non-host's script stage directly (the stage variable is
a script local, unreachable — §7.3). What it *can* do is observe the
host's game, relay it, and pull a lagging instance forward through the
game's own checkpoint-restart mechanism.

### 4.1 Mission identity

- Host client identifies the running mission script via
  `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` over the known
  script names (v3 design §4 step 2) — NEEDS-WINDOWS-TEST.
- **Post-hoc confirmation via replay stats.** After a mission ends, the
  replay/medal system holds the mission id:
  `GET_REPLAY_STAT_MISSION_ID` / `GET_REPLAY_STAT_MISSION_TYPE`
  (VERIFIED-HERE — present in the SHVDN3 .188 `Hash` enum; semantics
  SOURCED-WEB, RageMP/native DB listings of the replay-stats family:
  `BEGIN_REPLAY_STATS` / `END_REPLAY_STATS` / `ADD_REPLAY_STAT_VALUE` /
  `GET_REPLAY_STAT_AT_INDEX` / `HAVE_REPLAY_STATS_BEEN_STORED`). Use:
  after the host's mission ends, read the replay-stat mission id to
  *confirm* which mission just ran (for the completion relay and the
  per-mission profile lookup). NEEDS-WINDOWS-TEST — whether the replay
  stats are populated for a story mission played normally, and when.

### 4.2 Stage / objectives — blip enumeration (new in this pass)

Prior research concluded "no native exposes the host's current objective".
That is true for the objective *text string*. But the objective **marker**
is observable: mission objectives are shown as blips, and blips can be
enumerated from any script:

- VERIFIED-HERE (reflected SHVDN3 .188 `Hash` enum): `GET_FIRST_BLIP_INFO_ID`,
  `GET_NEXT_BLIP_INFO_ID`, `GET_BLIP_INFO_ID_TYPE`,
  `GET_BLIP_INFO_ID_ENTITY_INDEX`, `GET_BLIP_INFO_ID_DISPLAY`,
  `GET_BLIP_INFO_ID_PICKUP_INDEX`, `GET_BLIP_COORDS`,
  `GET_NUMBER_OF_ACTIVE_BLIPS`, `GET_BLIP_FROM_ENTITY`, `DOES_BLIP_EXIST`,
  `GET_BLIP_SPRITE`, `SET_THIS_SCRIPT_CAN_REMOVE_BLIPS_CREATED_BY_ANY_SCRIPT`.
- SOURCED-WEB (Cfx.re forum, 2017, "Remove player blips without disabling
  scripthook", https://forum.cfx.re/t/remove-player-blips-without-disabling-scripthook/43917):
  the documented pattern is `GetBlipInfoIdIterator` /
  `GetFirstBlipInfoId(sprite)` → `GetNextBlipInfoId(sprite)` while
  `DoesBlipExist`, reading entity index / type / coords per blip. This is
  established community practice for enumerating blips from a script that
  did not create them.
- **What this gives the director:** the host's client can enumerate the
  active blips each tick (or on change), identify the mission-objective
  blip(s) — by sprite/type and by attachment to a mission entity — and
  relay a compact signature: `(sprite, type, coords, attached entity
  model)`. The non-host's client compares that signature with its own
  blips: same signature ⇒ same stage; different ⇒ the director shows the
  host's stage (hand-authored text per mission, keyed by blip signature).
- **Why this matters more now:** the armenian1 study proves the stage
  variable itself (`iLocal_3152`) is a script local no mod can read
  (§7.3). Blip signatures are therefore the *only* observable proxy for
  stage available to a mod. (The other proxy is the mission's own
  cutscene names, which the v2 watcher already relays.)
- **Limits (state plainly):** the blip signature is a *proxy* for stage,
  not the stage itself; two stages can share a blip signature, and the
  blip text (the objective wording) is not readable — the hand-authored
  stage text is still needed. Whether blips created by the mission script
  are visible to `GET_FIRST_BLIP_INFO_ID` from another script thread is
  NEEDS-WINDOWS-TEST (the Cfx.re examples enumerate blips created by
  other resources, which is encouraging but not proof for .ysc mission
  scripts). The `GET_FIRST_BLIP_INFO_ID` int parameter is a sprite filter,
  so enumeration must iterate the sprite ids used for mission objectives —
  which sprite ids those are is a per-mission data point to record in
  testing.
- **Blips and moved entities:** entity blips (`ADD_BLIP_FOR_ENTITY`)
  follow a moved entity automatically; coordinate blips
  (`ADD_BLIP_FOR_COORD`) do **not** — they keep pointing at the old spawn.
  Per-mission check needed (§7): if a mission's objective marker is a
  coord blip on a vehicle we relocated, the marker will be wrong. (SOURCED
  from thread D-hooks §3.4.)

### 4.3 Pass/fail detection — globals first (new in this pass)

Prior research: "no native reports mission passed vs failed" — still true
as a direct native. But the mission's own bookkeeping globals are readable
via `GlobalVariable` (§1.1), and armenian1's fail/pass paths write them
(§7.4). Ranked signals:

1. **Mission-slot table (primary).** `Global_93213[slot].f_1`: bit 2 =
   active, **bit 4 = passed, bit 5 = failed** (VERIFIED in the decompiled
   script: `func_5` sets bit 4 on pass; `func_892` sets bit 5 on fail).
   The host's client polls this after the mission flag clears: bit 4 ⇒
   passed, bit 5 ⇒ failed. NEEDS-WINDOWS-TEST: confirm the global index
   (93213) is correct on Legacy 3889 and that the bits flip promptly.
   Also readable: `Global_97486` (1 when the outro cutscene starts, 3 on
   fail/restart paths) and `Global_80602`/`Global_80603` (last-completed
   mission id + game timer, written on pass).
2. **`IS_MISSION_COMPLETE_PLAYING`** (AUDIO namespace). VERIFIED-HERE —
   present in the SHVDN3 .188 `Hash` enum. SOURCED-WEB (Grove native docs,
   https://docs.grove.mp/natives/client/Audio): "Checks whether mission
   complete playing." The mission-complete jingle/UI plays on a pass, not
   on a fail — so polling this after the mission flag clears is a plausible
   pass signal. NEEDS-WINDOWS-TEST. Sibling native
   `IS_MISSION_COMPLETE_READY_FOR_UI` (same source) is a second candidate.
3. **`MISSIONS_PASSED` delta.** The host's client reads
   `STAT_GET_INT(Game.GenerateHash("MISSIONS_PASSED"))` before the mission
   starts and after the flag clears; an increment means the host's game
   recorded a pass (research C verified the stat exists and is incremented
   by mission scripts). NEEDS-WINDOWS-TEST: confirm the increment lands
   promptly on pass and never on fail.
4. **Replay stats** (§4.1) as a post-hoc confirmation.

Until the primary signal is proven on 3889, `passed` in `MissionEnded`
stays best-effort/nullable (v3 design §5.3) and the cosmetic completion
push must not run on an unconfirmed pass.

### 4.4 Fail propagation and checkpoint-restart re-sync (new in this pass)

- **Fail sync is required.** armenian1's main loop fails the mission the
  instant Lamar is injured or a repo car is undriveable *in that game*
  (22 fail codes, §7.4). If the host's Lamar dies but the non-host's
  doesn't, one instance fails and the other continues. The director must
  propagate fail: watch `Global_102486` (goes to 9/10 on fail — VERIFIED
  in the decompiled script) or the `Global_93213` bit 5, and
  fail/restart the other instance to match. NEEDS-WINDOWS-TEST for the
  exact global transitions on 3889.
- **Checkpoint restart is the only verified re-sync lever.** The stage
  variable `iLocal_3152` is unreachable from a mod (§7.3). But the game's
  own retry works through `Global_102486` (9/10 = failed, `.f_2` =
  checkpoint index) + terminate + `START_NEW_SCRIPT`, resuming at named
  checkpoints (`CHOOSE_CAR`, `CHASE_MID_POINT`, `LOSE_COPS`, `GO_TO_HOUSE`
  for armenian1, via `func_951` — VERIFIED in the decompiled script).
  Pattern: host broadcasts its stage (blip signature, §4.2) → if the
  non-host is behind by more than one checkpoint, terminate `armenian1`
  on the non-host, set `Global_102486 = 10` / `.f_2 = <checkpoint>` (the
  game's own retry values), and `START_NEW_SCRIPT("armenian1")` — the
  script resumes at the checkpoint. Finer-grained sync (same stage, not
  just same checkpoint) is **not** achievable by this lever; it requires
  the lagging player to catch up through normal play. Whether writing
  `Global_102486` pre-restart works from SHVDN is NEEDS-WINDOWS-TEST
  (the API exists — §1.1 — but the index and the exact values must be
  validated on 3889).
- **What the director relays (protocol):**
  - `MissionStarted` (extended, v3): mission id, script name, display
    name, protagonist.
  - `StageUpdate`: blip signature + stage index (host's current stage, as
    observed) — new event, throttled (on change only).
  - `MissionFailed` / `MissionEnded` (extended, v3): mission id +
    `passed` (nullable, best-effort until §4.3 is proven) + fail code
    where known.
  - Cutscenes continue via the v2 broadcast (already built).

## 5. Spawn offsetting: how duplicates stop stacking

### 5.1 The rule, per entity type (non-host, parallel mode)

| Entity type | Action | Synced? | Why |
|---|---|---|---|
| Mission **vehicle the player drives** (e.g. the repo cars) | **Relocate, re-applied every tick** to the authored offset, then sync | Yes — after offset | User permits duplicate cars; each player drives their own. Syncing lets the host see the non-host driving. |
| Mission **vehicle the script drives** (recording-driven chase cars, police) | **Shadow** (hide, keep alive, never delete, never move) | No | Moving it fights its recording/pathing; the player sees the host's copy. |
| Mission **ped** (Lamar, Simeon, Jimmy, cops) | **Shadow** (hide, keep alive, never delete, never move) | No | The local script still drives the hidden ped, so local objectives/blips (which track it) stay correct; the player sees only the host's synced copy. |
| Mission **object/prop** (cutscene props, showroom dressing) | Shadow (hide) or leave | No | Fixed to interiors/cutscene framing; moving them breaks the shot. |
| Player ped / player-occupied vehicle | Never hide, never move, never delete | — | Hard exclusions from research B §2.5, unchanged. |

### 5.2 How relocation works (SHVDN-only path)

1. The pickup scan (`EntityPool.DoSync`, every tick) sees a new local
   mission-flagged vehicle not in the pool — the same detection point
   research B used for shadowing (VERIFIED-HERE: `DoSync` re-scans
   `World.GetAllPeds()` / `World.GetAllVehicles()` every tick).
2. Before it is added to the pool for sync, set its position/heading to the
   authored offset: `Vehicle.Position` / `Vehicle.Heading` setters
   (VERIFIED-HERE — properties exist on the SHVDN `Vehicle` type; v2's
   `SpawnParking` moves vehicles this way).
3. **The offset must be re-applied every tick, not once.** armenian1
   teleports the repo cars at stage boundaries (`SET_ENTITY_COORDS`, e.g.
   lines 42188, 46384, 54682), overwriting any one-time move. The
   relocation is therefore a persistent enforcement — "keep this vehicle at
   its offset" — applied per frame after the script's teleports, for as
   long as the mission runs. A one-time move is undone at the next stage
   transition (VERIFIED in the decompiled script).
4. Offsets are **per mission, per spawn** (§7): a lateral offset along the
   road/street direction at the spawn point (the same street-finding
   technique v2's `SpawnParking` already uses — nearest-road natives), or a
   fixed authored vector where the spawn is a fixed coordinate. Starting
   value: one car-length lateral (≈ 4–6 m) from the scripted spot, on the
   same road, same heading, same Z, zero velocity — tune per mission in
   testing. The script's "get in" proximity checks tolerate a few metres
   (armenian1's radius is ~2 m — the offset must keep the car reachable;
   NEEDS-WINDOWS-TEST for the exact radius the script tolerates).
5. **Timing:** detection is at most one tick after spawn, relocation on the
   same tick. The window in which the host's synced copy and the local copy
   overlap is ~1 frame, and the local copy is not yet synced, so no other
   player ever sees the stack. **Whether 1 frame of overlap still explodes
   is the go/no-go test (T-R1, §11):** RAGECOOP #35 shows duplicated Simeon
   cars clipping and exploding when they coexist — the question is whether
   a ~1-frame overlap before relocation is enough to trigger it.
6. **Recording conflict (chase phases):** during a recording-driven phase
   the recording steers the car along its path; a per-tick lateral offset
   fights the recording. Resolution per entity: the *player-driven* car is
   offset (the player steers it; the recording only applies to Lamar's
   car); the *recording-driven* car is shadowed, not offset (§5.1). If a
   mission has the player car on a recording for part of a stage, that
   phase uses shadowing, not offsetting — a per-mission, per-phase rule.
7. **Never relocate during a cutscene or synchronised scene.** Cutscenes
   freeze the player, teleport entities, and register them by name; moving
   an entity mid-cutscene breaks framing and registration. The offset
   enforcement pauses while a cutscene is active (`IS_CUTSCENE_ACTIVE`)
   and resumes after.

### 5.3 What was considered and not chosen for offsetting

- **SHVDN cannot intercept spawns — proven, not assumed** (thread
  D-hooks §1). A C# `Script` gets exactly three events — `Tick`,
  `KeyUp`, `KeyDown` — plus `Aborted` (SHVDN wiki, "Getting Started").
  There is no entity-created event and no native-hook registration. The
  public ScriptHookV SDK exports 23 functions (script lifecycle, native
  invocation, rendering, input, world queries, game state) — none returns
  a native handler address or notifies on native invocation. SHVDN is
  itself an ASI that *calls* natives; a mission script's `CREATE_PED`
  goes from the script VM straight to the native handler, and SHVDN is
  never in that path.
- **Native hooking (custom .asi + MinHook) — possible in principle,
  rabbit hole in practice** (thread D-hooks §2). Precedents are real
  (MPGH native-hooking recipe; Menyoo vendors MinHook; SHVDN Enhanced has
  internal `Hooking.cs`/MinHook — but its own release notes say it is
  "currently for internal use only" and not exposed, and StorySync targets
  stock SHVDN3 .188). Cost: a second, C++, build-fragile component with
  per-build pattern-scan/crossmap maintenance and NativeContext parsing,
  for a gain over detect-and-relocate measured in a single frame — and it
  can only apply blunt rules at hook time, since the mission flag is set
  *after* creation. **Do not start unless detect-and-relocate fails in a
  way only pre-spawn interception can fix.**
- **Patching the mission script (.ysc) — not feasible as recompilation**
  (thread D-hooks §4). **No public .ysc compiler exists.** Decompilers
  exist (Sainan's, yubie-re, a 2026 .NET 10 YscDecomp) — all one-way, no
  compile command. The only real patch route is **binary patching of float
  constants inside the original .ysc**, loaded via OpenIV's `mods` folder
  mirrored `script_rel.rpf` — per-mission, per-build hand work, static
  per-player variants, and distributable only as a patcher the user runs on
  their own copy (not as a modified Rockstar file). SHVDN cannot load a
  loose custom `.ysc`. **Do not pursue as recompilation.**
- **Ghost mode (v3):** the fallback if parallel instances prove unworkable
  in testing — already built and prototyped.

### 5.4 Relationship groups — the failure mode after duplication is solved

RAGECOOP issue #88 (read directly, 2026-12-01): mission NPCs like Lamar
and Ron read as **enemies (red dots)** on other clients because
relationship groups are per-game. On the host, Lamar is a friendly mission
NPC; on the non-host, the synced copy resolves against the non-host's own
relationship table, where the mission NPCs read as hostiles — so enemy AI
engages them and the player sees red dots. **This is the failure mode
*after* duplication is solved:** even with one canonical copy of each
mission NPC, the non-host's game must be told that copy is friendly, or
its local AI will treat mission allies as targets. Fix (proposed):
`SET_RELATIONSHIP_BETWEEN_GROUPS` / `SET_PED_RELATIONSHIP_GROUP_HASH` on
synced mission peds (natives exist in the SHVDN enum per the reflection
method used in research A/B; the exact group mapping to apply is
NEEDS-WINDOWS-TEST, test T-D3 in thread D-hooks). **This must ship
alongside any spawn fix** — solving duplication without it just moves the
breakage one step later.

## 6. Outcome handling and progression

- Each instance passes/fails independently, on its own game's terms.
- **What "pass" actually writes (armenian1, VERIFIED in the decompiled
  script, §7.4):** bit 4 (passed) in `Global_93213[slot].f_1`; bit 1 of
  `Global_80586`; `Global_80602`/`Global_80603` = mission id + game timer;
  `func_15(5,1)` unlocks Franklin's house as a save point;
  `func_12(2,1)` sets `Global_79127[2]`; `SPECIAL_ABILITY_UNLOCK` unlocks
  Franklin's driving-focus ability; `func_8(6,0,1)` sets a
  story-progression flag. **No `STAT_SET_INT` for completion exists in the
  pass path** — progression is all globals, and each instance writes its
  own. This is the script-level proof of research C's conclusion, and the
  reason parallel instances are the only architecture that advances the
  non-host's save.
- Host passes → director relays `MissionEnded(passed=true)`; the non-host
  keeps playing until their own instance ends. If the non-host then passes,
  their own save advances — that is the payoff.
- **Fail is propagated** (§4.4): if one instance fails, the director fails
  the other to match (via the global transitions), and both restart from
  the checkpoint together. A non-host who fails alone retries via mission
  replay; no forced pass is attempted (there is no mechanism to force a
  script to pass, and a forced pass would not write the save state anyway).
- The cosmetic stat push (v3, off by default) stays as a display-only
  companion and must not run on an unconfirmed pass (§4.3).
- **Outcome mismatch is expected and acceptable:** the host finishing 30 s
  before the non-host is normal; the director shows "host finished — finish
  up" rather than ending the non-host's game.

## 7. Per-mission work plan ("perfected per mission") + armenian1 worked example

### 7.1 The profile (per mission)

| Field | Source | Status |
|---|---|---|
| `missionId` (autosplitter id), display name, protagonist | Autosplitter table (research A §4b) | SOURCED-WEB |
| `missionScript` (script name) | CutsceneMap / mapping work (in progress by the parent's mapping push) | 13 VERIFIED; rest in progress |
| Trigger / starting position (where the player must stand; where to teleport the non-host) | In-game observation during testing | NEEDS-WINDOWS-TEST per mission |
| Intro cutscene(s) | CutsceneMap (62 cutscenes mapped) | VERIFIED (v2) |
| Stage list (hand-authored objective text per stage, keyed by blip signature §4.2) | Playthrough observation + blip logging | NEEDS-WINDOWS-TEST per mission |
| Spawn inventory: every mission entity, model, spawn coords, type (vehicle/ped/object), driven-by (player/recording/script) | Decompiled script + in-game spawn logging | armenian1 VERIFIED below; others per mission |
| Per-entity rule: offset (player-driven vehicles) / shadow (peds, recording-driven vehicles) / don't touch (cutscene actors) | Judgement from the spawn inventory + testing | armenian1 below; others per mission |
| Offset per relocatable spawn (lateral vector, ≈ 4–6 m starting value) | Tuning in testing | Per mission |
| Blip→stage map (which blip sprite/type/coords correspond to which stage) | Blip logging during a playthrough | NEEDS-WINDOWS-TEST per mission |
| Checkpoint names (for the §4.4 re-sync lever) | Decompiled script (`func_951` equivalents) | armenian1 VERIFIED below |
| Known hazards: mid-mission cutscenes, protagonist switches, script-driven vehicles, fail conditions that depend on entity positions, coord-blip markers (§4.2) | Playthrough observation | Per mission |

**How a mission is perfected (the repeatable procedure):**
1. Read the decompiled script (source: calamity-inc/GTA-V-Decompiled-Scripts,
   branch `senpai`, `decompiled_scripts/<name>.c` — note: the brief's
   Sainan/master URL is dead; the repo moved) for the stage machine,
   spawn inventory, pass/fail paths, and checkpoint names.
2. Play the mission solo with a logging script (SHVDN scratch script, not
   StorySync): on each tick, log every mission-flagged entity's model,
   position, heading, and whether the player is in/near it; log blips
   (sprite/type/coords/entity) on change; log the mission flag,
   `Global_93213` bits, and `IS_MISSION_COMPLETE_PLAYING` on end. This
   produces the spawn inventory and the blip→stage map empirically, and
   validates the global indices on the target build.
3. Author the profile from the log + the script read (spawn inventory +
   rules + offsets + stage text + checkpoints).
4. Two-player test with the profile: host triggers, non-host joins in
   parallel mode; check: no stacking, no explosions, both players can
   drive, objectives track, both pass, both saves advance.
5. Record the tuning (offset distances, any entities moved to the shadow
   list) back into the profile.

**Order:** `armenian1` first (done below), then `family1`, then
`jewelry_heist` (multi-protagonist — the hard case), then the rest in story
order.

### 7.2 armenian1 — stage flow (VERIFIED, from `armenian1.c`, 132,216 lines)

Source: local sparse clone at
`~/workspace/ragecoop-fork/StorySync/research/gta-scripts/` (calamity-inc,
branch `senpai`). Full analysis: `research/D-armenian1.md`.

Entry (`__EntryFunction__`, L596) sets the mission flag
(`MISC::SET_MISSION_FLAG(true)`, L736 — the only such call in the file),
registers the `ARM1` text, suppresses the repo-car models from ambient
traffic, and handles fail-restart via `Global_102486`. A single local,
`iLocal_3152` (0–11), drives the stage machine; objectives are local
`AR1_*` help/objective text (confirming they cannot be relayed live).

| Stage | What happens |
|---|---|
| 0 | Intro. Player teleported to Vespucci Beach (-1907.35, -577.2352, 19.1223); intro cutscene `armenian_1_int`; → 1 |
| 1–2 | Repo lot, beach. Spawns Lamar and the two repo cars at home positions; player chooses a car (`iLocal_2631` = player's, `iLocal_2632` = Lamar's); objectives `AR1_CHOOSE` / `AR1_WAIT`; → 2, then get-in / drive-off, → 3 |
| 3–4 | The chase / drive to the dealership, on pre-recorded paths (recordings 330–333, 993, tanker); → 4, → 5 |
| 5 | Cops join. Spawns `police3` + 2 cops; objective `AR1_GOGARAGE`; → 6 |
| 6 | Lose the cops / arrive at dealership; → 7 |
| 7–8 | Dealership approach. Re-spawns repo cars at dealership coords; park in the showroom; → 8, → 9 |
| 9 | Dealership cutscene `armenian_1_mcs_1`. Lamar + Simeon + Jimmy placed at showroom coords; → 10 |
| 10 | Lead-out. Synchronised scenes for Simeon and Jimmy; Lamar gets in Franklin's car; drive-home objective `AR1_HOME` / `AR1_WAIT`; on completion deletes both repo cars; → 11 |
| 11 | Outro. Player + Lamar teleported to Franklin's house; outro cutscene `arm_1_mcs_2_concat`; on cutscene end → **mission pass** (§7.4) |

Fail is monitored every tick in the main loop (Lamar/Simeon/Jimmy injured,
either repo car undriveable, stuck, cops, etc. → `func_888` with 22 fail
codes).

**Stage sync note:** `iLocal_3152` is a script local — a mod cannot read or
write it. The stage machine is therefore unobservable directly; the
director must use blip signatures (§4.2) and cutscene names, and re-sync
via checkpoint restart (§4.4).

### 7.3 armenian1 — spawn inventory (VERIFIED, fixed coordinates stack in both instances)

Every fixed-coordinate spawn below is created at the **same literal
coordinates in both instances** — two `ninef2`s at (34.0424, -638.7692,
30.6252), two Lamars at (-42, -1095.5, 25.43), etc. The only relative spawn
is the tanker (10 m behind a chase vehicle). The two repo cars also share
the same number plates (`5912FL34`, `2603AM56`).

**Vehicles**

| # | Model | Spawn coords | Notes |
|---|---|---|---|
| V1 | `ninef2` (Obey 9F Cabrio), white, plate `5912FL34` | Dealership (34.0424, -638.7692, 30.6252) or beach home (-1878.579, -579.5922, 10.777), hdg 320.30 | One of the two repo cars. Player's or Lamar's depending on choice. Teleported by script at stage boundaries; deleted at end of stage 10. |
| V2 | `rapidgt2` (Dewbauchee Rapid GT), plate `2603AM56` | Dealership (44.0424, -638.7692, 30.6252) or beach home (-1881.198, -577.008, 10.769), hdg 319.75 | Other repo car. Same teleport/delete behaviour as V1. |
| V3 | Franklin's personal car (model via a global table — **UNVERIFIED** hash; gameplay: white Bravado Buffalo) | Dealership (-16.1017, -1079.592, 25.6721) or Franklin's house (-24.9598, -1437.647, 29.6552) | Lamar is tasked into it (stage 10); script teleports it. |
| V4–V7 | `ninef`, `bjxl`, `ninef`, `bjxl` (showroom dressing) | Inside Simeon's showroom | Static, frozen. |
| V8 | `blista` | (-8.6907, -1082.098, 25.6721), outside showroom | Static dressing. |
| V9 | `police3` (+ 2× `s_m_y_cop_01` inside) | Stage 5: (7.542, -578.0831, 36.6983); stage 6: (87.5619, -588.9714, 30.599) | Police chase car, recording-driven (recording 300). |
| V10 | `tanker` (trailer) | **Relative:** 10 m behind chase vehicle 15, then attached as trailer | Chase set piece; position derives from another entity. |
| V11/V12 | Chase-traffic vehicles (array-driven, recordings 330–333 / 993) | Array literal coords | On-rails chase traffic. |
| V13 | Vehicles with a ped driver inside | Via params | Ambient traffic helper. |
| V14 | `jetmax` (boat) | (-1657.1, -1174, 0.5), Del Perro pier water | Beach ambience. |

**Peds**

| # | Model | Spawn coords | Notes |
|---|---|---|---|
| P1 | **Lamar** — model index 19 → `Global_2349[19]`; almost certainly `ig_lamardavis` (**UNVERIFIED** hash — the table lives in globals) | Showroom (-42, -1095.5, 25.43); beach (-1899.216, -593.5246, 10.8973); Franklin's house (-17.8292, -1458.012, 29.4598) | **The** critical ped. Blip "LAMAR". Tasked into vehicles; registered into cutscenes as "Lamar"; fail if injured. Teleported by script at every stage boundary. |
| P2 | **Simeon** — model index 18 (**UNVERIFIED** hash; gameplay: `ig_simeonyetarian`) | Showroom (-43.98, -1095.47, 25.41) | Showroom only. Fail if injured. Synchronised scene (stage 10). |
| P3 | **Jimmy** — model index 14 (**UNVERIFIED** hash; gameplay: `ig_jimmydesanta`) | Showroom (-42.95, -1097.3, 25.41) | Showroom only. Fail if injured. Synchronised scene (stage 10). |
| P4 | `s_m_y_cop_01` ×2 | Inside V9 | Police chase crew. |
| P5 | `a_m_y_beach_02` | (-1886.833, -579.0045, 10.8163), beach repo lot | Beach ped by the repo cars. |
| P6 | `s_m_m_armoured_01` | (-73.6282, -676.848, 32.9306) | Security guard on the chase route. |
| P7 | Ped arrays (models from tables) | Array-driven; one entry at (19.3756, -730.0198, **-1161.135** — an interior far below the map) | Chase/movie-extra peds; roles not individually resolved. |
| P8 | Beach peds ×8 (`a_m_y_beachvesp_01`, `a_f_y_hipster_02`, …) | Del Perro Beach | Ambient. |
| P9 | Peds inside V13 vehicles | Via params | Ambient drivers. |
| P10 | `a_m_y_beach_01` | Inside V14 (`jetmax`) | Boat driver. |

**Objects:** cutscene props at Franklin's house only (`p_cs_shirt_01_s`,
`prop_ld_health_pack`, wardrobe doors) — outro cutscene, fixed to the
interior; moving them breaks framing.

**Per-entity rule for armenian1 (from the inventory):**

| Entity | Rule | Why |
|---|---|---|
| V1/V2 repo cars | **Offset, re-applied every tick** (≈ 4–6 m lateral, same heading/Z) | Only entities worth offsetting. Player-driven for most of the mission; the script's "get in" checks tolerate a few metres (~2 m radius). |
| V3 Franklin's car | **Offset, re-applied every tick** | Same as V1/V2; Lamar's `TASK_ENTER_VEHICLE` (40 s timeout) must still reach it. |
| V9 police car, V10 tanker, V11/V12 chase traffic | **Shadow, never move** | Recording-driven; moving them breaks the chase choreography. |
| V4–V8 showroom dressing, V14 boat | Leave alone | Static/ambient; harmless duplicates. |
| P1 Lamar | **Shadow, never move** | Teleported constantly, tasked into vehicles, cutscene-registered. Two Lamars in the same spot is the core ped-duplication problem — solved at the sync layer, not by offsetting. |
| P2 Simeon, P3 Jimmy | Leave alone | Showroom-only, synchronised-scene actors, ~1 minute of cutscene + lead-out. |
| P5/P6/P8 ambient peds | Leave alone | Trivially duplicable; a few metres either way changes nothing. |

### 7.4 armenian1 — pass / fail, concretely (VERIFIED)

**Fail** (`func_888`, 22 codes): clears prints/help, unfreezes repo cars,
makes Simeon/Jimmy flee, maps the code to a fail string (`AR1_FAILCAR`,
`AR1_FAILBUDDY`, `AR1_FAILSIMDEAD`, …), sets **bit 5 (failed)** in
`Global_93213[slot].f_1` and `Global_102522 = 0`, runs fail bookkeeping
(fail counter `Global_114963.f_9094.f_330[mission].f_1++`), waits for the
fail screen to be acknowledged, then cleanup. The game then offers retry
from the last checkpoint via the `Global_102486` path.

**Pass** (`func_4(0)`, called from stage 11 when the outro cutscene
finishes): `func_15(5,1)` unlocks Franklin's house as a save point;
`func_12(2,1)` sets `Global_79127[2]`; `SPECIAL_ABILITY_UNLOCK` unlocks
Franklin's driving-focus ability; `func_8(6,0,1)` sets a story-progression
flag; `func_5(0,0)` finds the active mission slot and sets **bit 4
(passed)** in `Global_93213[slot].f_1`, bit 1 of `Global_80586`, and
`Global_80602`/`Global_80603` = mission id + game timer; `func_969()`
cleanup, then `TERMINATE_THIS_THREAD()`. **No `STAT_SET_INT` for mission
completion exists in the pass path** — progression is all globals, each
instance writes its own.

**Checkpoints** (`func_951`): `CHOOSE_CAR` (stage < 4), `CHASE_MID_POINT`
(stages 4–5), `LOSE_COPS` (stages 6–9), `GO_TO_HOUSE` (stage ≥ 10).
`Global_102486` = 9/10 means failed/awaiting restart; `.f_2` = checkpoint
index. `Global_98895` persists the car choice and is re-read on restart.

### 7.5 armenian1 — what is still open (NEEDS-WINDOWS-TEST)

- Whether RAGECOOP syncs script-spawned mission entities at all — the
  single most important test. (Note: RAGECOOP #35's report of duplicated
  Simeon cars exploding on the other client is strong evidence that it
  does; a direct test is still worthwhile.)
- Does 1 frame of overlap at Simeon's still explode (T-R1)?
- Does writing `Global_98895` pre-choice steer the car choice?
- Do the `Global_93213` / `Global_102486` indices hold on Legacy 3889?
- Can two clients play `armenian_1_int` concurrently, and what does
  RAGECOOP do to a cutscene-registered ped the other client also
  registered?
- Do coord-blips in this mission point at relocated cars?

### 7.6 Next missions (grep-level only, not deep-read)

- `family1.c` ("Father/Son"): 13 `CREATE_VEHICLE`, 14 `CREATE_PED`,
  1 `SET_MISSION_FLAG`, 13 `STAT_SET_INT`; `__EntryFunction__` at line
  3149. Same single-flag pattern as armenian1.
- `jewelry_heist.c` ("The Jewel Store Job"): 44 `CREATE_VEHICLE`,
  33 `CREATE_PED`, 1 `SET_MISSION_FLAG`, 15 `STAT_SET_INT`;
  `__EntryFunction__` at line 2162. Larger spawn surface (crew + bikes +
  getaway cars) — expect more stacking, and a multi-stage heist structure
  rather than armenian1's linear chase. Not deep-read; treat as a pointer
  for a follow-up pass, not as findings.

## 8. What was investigated and ruled out (summary)

| Approach | Verdict | Why (one line) |
|---|---|---|
| Ghost mode (v3, built) | Fallback, not the ideal | Shared environment, but the non-host's save does not advance. |
| Stat push / achievement push for progression | Ruled out for progression | No per-mission completion stat; unlocks live in script globals — now confirmed at script level (§7.4). Cosmetic only. |
| Networked story script (make the mission script a Rockstar network script so the engine syncs it) | **Not evaluated in this pass** | The research thread covering GTA Online mission sync / FiveM patterns had its answer removed by safety classifiers; that line is not continued here. The architectural fact already established by prior research stands on its own: RAGECOOP does not use Rockstar networking (Lidgren relay only — research B §1.2 #9), so any solution depending on a Rockstar network session is outside this mod's architecture. |
| Native hooking (.asi + MinHook) to offset spawns at creation | Deferred, not first step | Real technique with precedents, but a second C++ component, per-build fragility, and it buys ~1 frame over detect-and-relocate (§5.3). |
| Patch-and-recompile (.ysc) | Not feasible as recompilation | No public .ysc compiler exists; only binary patching of float constants, per-build, distributed as a patcher (§5.3). |
| Hide-only (shadow) for vehicles | Fallback floor | Safe and reversible, but the local copy still physically sits at the spawn point and can collide/shove the host's copy unless collision is also disabled. |
| Parallel instances + offsetting + director (§2) | **Recommended** | Only architecture in which the non-host's save genuinely advances, using only mechanisms that exist in SHVDN/RAGECOOP today. |

**Counterpoint worth recording:** TwoPlayerMod (local split-screen) and the
Nov 2026 PS5 jailbreak co-op both work by being *one machine, one mission
instance* — the existence proof that "one instance, multiple players inside
it" is the shape that works. That is the argument for ghost mode over
parallel instances, and the reason ghost mode stays as the fallback if
parallel instances prove unworkable in testing. Parallel instances are
recommended *despite* this, because only they advance the non-host's save.

## 9. Research threads — status

- **Thread 1 — GTA Online mission sync + FiveM/OneSync patterns:** BLOCKED.
  Its answer was removed by safety classifiers; the line is not continued
  and no file was produced. §8 records this rather than the thread's
  findings.
- **Thread 2 — mission scripts / armenian1 worked example:** COMPLETE.
  File: `research/D-armenian1.md`. Source: `armenian1.c` (132,216 lines)
  from a local sparse clone of `calamity-inc/GTA-V-Decompiled-Scripts`
  (branch `senpai`, under `decompiled_scripts/`); the clone is kept at
  `~/workspace/ragecoop-fork/StorySync/research/gta-scripts/` for
  follow-up greps. Note: the brief's Sainan/master URL is dead; the repo
  moved. `family1`/`jewelry_heist` got grep-level counts only.
- **Thread 3 — spawn interception, script modification, other co-op mods:**
  COMPLETE. File: `research/D-hooks-scripts-mods.md` (873 lines). Includes
  the ranked feasibility table, the SHVDN interception proof, the .ysc
  compiler verdict, RAGECOOP issues #35/#88 read directly, GTACoop /
  TinyMP / TwoPlayerMod / FiveM / PS5 jailbreak survey, and tests
  T-R1–T-R7 / T-D1–T-D4.

## 10. Verification table (this pass)

| Claim | Status | Evidence |
|---|---|---|
| `GTA.Native.GlobalVariable` exists in SHVDN3 .188 with `Get` / `Read<T>` / `Write<T>` / `SetBit` / `ClearBit` / `IsBitSet` / `GetStructField` / `GetArray` / `GetArrayItem` / `MemoryAddress` | VERIFIED-HERE | Reflected `RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll` on this VM, 2026-12-01. **Corrects research A.** |
| `GTA.Script` exposes only Tick/KeyUp/KeyDown (+ Aborted) — no entity-created event, no cross-script control | VERIFIED-HERE | Reflected `GTA.Script` members; corroborated by SHVDN wiki "Getting Started" (SOURCED-WEB) |
| `GET_FIRST_BLIP_INFO_ID`, `GET_NEXT_BLIP_INFO_ID`, `GET_BLIP_INFO_ID_TYPE`, `GET_BLIP_INFO_ID_ENTITY_INDEX`, `GET_BLIP_INFO_ID_DISPLAY`, `GET_BLIP_COORDS`, `GET_NUMBER_OF_ACTIVE_BLIPS`, `GET_BLIP_FROM_ENTITY`, `DOES_BLIP_EXIST`, `GET_BLIP_SPRITE` exist in SHVDN3 .188 | VERIFIED-HERE | Reflected `GTA.Native.Hash` on this VM, 2026-12-01 |
| Blip iteration (`GetFirstBlipInfoId(sprite)` → `GetNextBlipInfoId(sprite)`) is established community practice for enumerating blips from a script that did not create them | SOURCED-WEB | Cfx.re forum, https://forum.cfx.re/t/remove-player-blips-without-disabling-scripthook/43917 |
| `IS_MISSION_COMPLETE_PLAYING`, `IS_MISSION_COMPLETE_READY_FOR_UI` exist (AUDIO namespace) | VERIFIED-HERE | Reflected SHVDN3 .188 `Hash` enum |
| `IS_MISSION_COMPLETE_PLAYING` = "Checks whether mission complete playing" | SOURCED-WEB | Grove native docs, https://docs.grove.mp/natives/client/Audio |
| `GET_REPLAY_STAT_MISSION_ID`, `GET_REPLAY_STAT_MISSION_TYPE`, `BEGIN/END_REPLAY_STATS`, `GET_REPLAY_STAT_AT_INDEX`, `HAVE_REPLAY_STATS_BEEN_STORED` exist | VERIFIED-HERE | Reflected SHVDN3 .188 `Hash` enum |
| armenian1 stage machine (`iLocal_3152`, 0–11), spawn inventory, pass/fail globals, checkpoint names, cutscene names | VERIFIED (in the decompiled script) | `research/D-armenian1.md`, from `armenian1.c` (calamity-inc, `senpai`) |
| RAGECOOP #35: duplicated Simeon cars clip and explode; dodging by distance soft-locks (missing NPC); standing answer "only one player starts" | VERIFIED (page read directly) | https://github.com/RAGECOOP/RAGECOOP-V/issues/35 |
| RAGECOOP #88: mission NPCs (Lamar, Ron) read as enemies (red dots) on other clients; relationship groups are per-game | VERIFIED (page read directly) | https://github.com/RAGECOOP/RAGECOOP-V/issues/88 |
| RAGECOOP's own position: "only one player can start the mission, otherwise the entities will be duplicated" | SOURCED-WEB | https://www.gta5-mods.com/scripts/ragecoop-v; changelog 1.5.4.7 "Fixed explosions when remote and local vehicles exist at same position" |
| No public .ysc compiler exists; decompilers are one-way | SOURCED-WEB | Thread D-hooks §4, with repo links in that file |
| SHVDN cannot intercept spawns; public ScriptHookV SDK exports 23 functions, none for hooking | SOURCED-WEB | Thread D-hooks §1 (SHVDN wiki; OpenVHook/MenyooSP SDK references) |
| Mission-objective blips are visible to `GET_FIRST_BLIP_INFO_ID` from another script thread | UNVERIFIED — NEEDS-WINDOWS-TEST | No source found; test F2 (§11) |
| `Global_93213` / `Global_102486` / `Global_98895` indices hold on Legacy 3889 | UNVERIFIED — NEEDS-WINDOWS-TEST | Indices from decompiled scripts (build not stated); validate in-game (§11, F3/F10) |
| `IS_MISSION_COMPLETE_PLAYING` is true after a pass and false after a fail | UNVERIFIED — NEEDS-WINDOWS-TEST | Test F3 (§11) |
| Relocating a parked mission vehicle on pickup does not break the local script; 1 frame of overlap does not explode | UNVERIFIED — NEEDS-WINDOWS-TEST | Tests F5/F9 (§11); T-R1 in thread D-hooks |
| Relationship-group fix corrects #88's red-dot behaviour | UNVERIFIED — NEEDS-WINDOWS-TEST | Test T-D3 in thread D-hooks |

## 11. Windows test plan (for the recommended architecture)

Run on Legacy, SHVDN3 .188, both players on the same build. Test mission:
`armenian1` (Franklin and Lamar), both as Franklin, at Simeon's dealership.

| # | Test | Settles |
|---|---|---|
| F1 | Solo, off-server: `START_NEW_SCRIPT("armenian1", 1828)` (research A, T1 — already specified) | Local-instance path exists at all |
| F2 | Blip enumeration during a live mission from a scratch script: log all blips (sprite/type/coords/entity) on change | §4.2 — can the director observe objectives? |
| F3 | Poll `Global_93213` bits + `IS_MISSION_COMPLETE_PLAYING` + `MISSIONS_PASSED` delta on a pass and on a fail | §4.3 — pass detection (and global-index validation on 3889) |
| F4 | Read `GET_REPLAY_STAT_MISSION_ID` after the mission ends | §4.1 — post-hoc identity |
| F5 | Two players, parallel mode, armenian1: non-host's repo cars relocated ~5 m lateral on pickup (re-applied per tick); check no stacking, both can drive, host sees the non-host's car | §5 — offsetting works |
| F6 | Same, with peds shadowed: non-host sees only the host's Lamar; local objectives still track | §5.1 — ped shadowing in parallel mode |
| F7 | Full playthrough, both players: stage alignment, both pass, both saves advance (check next mission unlocks for both) | The whole architecture |
| F8 | Non-host fails while host passes; fail propagates and both restart from the checkpoint together | §4.4/§6 — fail sync + checkpoint re-sync |
| F9 | A script-driven mission vehicle (chase car that takes off on spawn): relocate vs shadow — which breaks the script? | §5.2 — the per-mission judgement call |
| F10 | Write `Global_98895` pre-choice; confirm both games run the same car choreography | §3 step 2b — car-choice steering |
| F11 | Two clients play `armenian_1_int` concurrently via the v2 cutscene broadcast | §7.5 — cutscene blocker |
| F12 | Relationship-group check on a synced mission ped (T-D3): log red-dot state on the non-host, apply `SET_RELATIONSHIP_BETWEEN_GROUPS`, re-check | §5.4 — #88 fix |
| F13 | Non-host starts its own `armenian1` *and* relocates (not hides) its entities — does its local mission pass, and does the host see a second Lamar? (T-D4) | Whether full integration is coherent at all, or ghost mode remains the only coherent shape |

## 12. Game files needed from the user

**None at this time.** Every open question above is resolvable empirically
in-game (logging playthroughs + the tests in §11), which is also how the
per-mission profiles must be built anyway. The decompiled scripts needed
for the script reads are already available publicly (calamity-inc repo) and
a local sparse clone is kept at
`~/workspace/ragecoop-fork/StorySync/research/gta-scripts/`. No game files
are requested.

## 13. Sources

- Prior work in this repo: `research/A-mission-start.md`,
  `research/B-duplicate-suppression.md`, `research/C-completion-push.md`,
  `SHARED-MISSION-DESIGN.md`, `PROTOTYPE.md`, `Shared/CutsceneMap.json`,
  `RageCoop.Client/MissionGate.cs`, `RageCoop.Client/Sync/EntityPool.cs`.
- Thread 2: `research/D-armenian1.md` — from `armenian1.c`
  (calamity-inc/GTA-V-Decompiled-Scripts, branch `senpai`,
  `decompiled_scripts/armenian1.c`, 132,216 lines); local sparse clone at
  `research/gta-scripts/`. Second examples `family1.c` / `jewelry_heist.c`
  (grep-level only).
- Thread 3: `research/D-hooks-scripts-mods.md` — SHVDN wiki "Getting
  Started"; ScriptHookV SDK references (OpenVHook, MenyooSP); SHVDN
  Enhanced release notes (internal `Hooking.cs`); RAGECOOP issues #35 and
  #88 (read directly); GTACoop (oldnapalm fork); TwoPlayerMod; FiveM /
  RageMP; PS5 jailbreak co-op thread; .ysc decompiler repos (Sainan's,
  yubie-re, YscDecomp). Full URLs in that file.
- This pass, verified by reflection on this VM (2026-12-01) against
  `RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll` (SHVDN3 3.7.0.188):
  `GTA.Native.GlobalVariable` API; blip natives;
  `IS_MISSION_COMPLETE_PLAYING` / `IS_MISSION_COMPLETE_READY_FOR_UI`;
  replay-stat natives; `GTA.Script` member list.
- SOURCED-WEB: Cfx.re forum blip iteration,
  https://forum.cfx.re/t/remove-player-blips-without-disabling-scripthook/43917;
  Grove native docs (Audio),
  https://docs.grove.mp/natives/client/Audio; RAGECOOP gta5-mods.com page,
  https://www.gta5-mods.com/scripts/ragecoop-v.
