# StorySync v3 — prototype notes

**Status: prototype, local only, nothing pushed. Date: 2026-12-01.**
Implements `SHARED-MISSION-DESIGN.md` §2–§8 (file list §9). Base: StorySync
v2 (session host, host-only mission lock, host cutscene broadcast, street
parking). Legacy only.

**The hard limit, restated:** ghost mode gives a shared environment (one
mission, no duplicates) but the non-host's save does not advance. A local
instance (`START_NEW_SCRIPT`) gives real progression but is a parallel
mission, not the host's. There is no mechanism known on this VM that gives
both at once. The cosmetic stat push changes pause-menu numbers only — it
does NOT unlock the next mission. Do not sell v3 as shared progression.

## Files

| File | Lines | What it does |
|---|---|---|
| `Shared/MissionScripts.cs` (new) | 174 | Data table: the 13 VERIFIED mission script names (design §2.2) + the 3 lower-confidence mappings, marked `LowerConfidence`. Unmapped missions are absent, not guessed. The 3 lower-confidence entries have a BLANK protagonist (not guessed — see Deviations). Lookup by id / script name. No GTA natives; compiles into both DLLs. |
| `Client/SharedMissionClient.cs` (new) | 1444 | Ghost-mode join/leave (§4): on extended `MissionStarted` a non-host sets the mission flag (`Game.IsMissionActive = true`), sets the mission-name label (`SET_MISSION_NAME`), switches protagonist via the v2 cutscene-switch snapshot/restore discipline when the mission's protagonist doesn't match, and teleports next to the host (position from the live `API.Players` list; deferred mid-cutscene, skipped in a vehicle, 10 s retry). Ghost state is tracked separately (`IsGhostJoined`) so `PollMissionFlag` never reports a ghost flag as a mission start. On `MissionEnded` it clears the flag, un-hides shadows, restores the protagonist, and runs the cosmetic push on a confirmed pass only. Also the `START_NEW_SCRIPT` local-instance path behind `LocalInstanceEnabled` (OFF by default): request → guard (`GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH`) → start (stack 1828) → terminate abort path. Host-side `IdentifyRunningMission()` scans known scripts for the running one. |
| `Client/CompletionPush.cs` (new) | 442 | Cosmetic-only stat push (§5.3). Every public method states in its comment that it is display-only and does NOT unlock the next mission. `STAT_GET_INT` / `STAT_SET_INT(save: true)` for `MISSIONS_PASSED` and `PERCENT_STORY_MISSIONS`, `STAT_SET_GXT_LABEL` for `LAST_MISSION_NAME` / `SP_LAST_MISSION_NAME`, optional `STAT_SAVE` + polled `STAT_SAVE_PENDING` wait. Direct achievement award via `GIVE_ACHIEVEMENT_TO_PLAYER` is data-driven through an EMPTY verified-index table — it does nothing until a mapping is verified (research C §7 T5). Off by default (`Enabled = false`, `SaveAfterPush = false`); refuses anything but a confirmed pass. Stats apply to the current protagonist's slot (per-character stats). |
| `Client/MissionGateV3.cs` (new, prototype) | 846 | The v3 gate + shadow matcher (§3.2, §6). Namespace `RageCoop.Client` — see Placement below. Fields: `SharedMissionActive`, `LocalMissionActive`, `IsMissionHost`, `MissionHostPlayerId`; exact condition `DELETE_ALLOWED = !SharedMissionActive && LocalMissionActive && !IsMissionHost` plus the 5–10 s post-mission grace period (default 7.5 s). Match rule: same model, ≤3 m ped / ≤5 m vehicle, heading ≤45° vehicle / ≤90° ped, one-to-one (nearest wins), defer-on-unknown-model. Matched = shadowed (hidden, not synced, kept alive, never frozen); unmatched = visible + unsynced; sweep re-validates (un-hide on remote loss). Hard exclusions: player ped, player-occupied/entering/last vehicle, peds in the player's vehicle, fail-open on error. Collision-off on shadows is behind `DisableCollisionOnShadow = false` (off by default, NEEDS-WINDOWS-TEST). The detach gap (§3.3) is marked in code: pre-lock locals are left syncing — this class never removes anything from the pool and never deletes a game entity. |
| `Shared/StorySyncEvents.cs` (edited) | — | Extended `MissionStarted` / `MissionEndedBroadcast` / `MissionState` (+ host-reported identity on `MissionStartRequest`) with the §7 fields — appended ONLY, in clearly-marked `// v3:` sections. No v2 line was changed. New constants: `MissionIdUnknown = -1`, `PassedUnknown = -1`, `PassedFailed = 0`, `PassedPassed = 1`. New fields are appended so old clients/servers keep working; readers must treat them as optional. |
| `EntityPool-v3-PATCH-NOTE.md` (new) | 393 | The exact follow-up edits for the v2 files (NOT applied): `EntityPool.cs` gate replacement + pickup-time matching + sweep (with line numbers), `MissionSyncClient.cs` wiring (teammate construction, extended handlers, the `PollMissionFlag` ghost guard, `UpdateMissionGate` mirror, host-side identity in `SendMissionStart`), `MissionSyncServer.cs` relay wiring, and the csproj changes. |
| `PROTOTYPE.md` (this file) | — | File list, build status, deviations, and the Windows test plan. |

### Placement of MissionGateV3.cs

It lives in `StorySync/Client/` for the prototype but declares
`namespace RageCoop.Client` and must be compiled into
**`RageCoop.Client.dll`** on Windows (copy it next to
`RageCoop.Client/MissionGate.cs`, list it in `RageCoop.Client.csproj`).
Do NOT add it to `StorySync.Client.csproj` — compiling it into both
assemblies would create two different `MissionGateV3` types and the gate
would silently not work.

### Defaults (all safe first)

- Ghost join: ON (`GhostJoinEnabled = true` — the v3 default).
- Local instance: OFF (`LocalInstanceEnabled = false`).
- Cosmetic push: OFF (`CompletionPush.Enabled = false`, `SaveAfterPush = false`).
- Shadow collision-off: OFF (`MissionGateV3.DisableCollisionOnShadow = false`).
- Grace period: 7.5 s (`MissionGateV3.GracePeriodMs = 7500`, design proposes 5–10 s).
- Match radii / headings: 3 m ped / 5 m vehicle, 45° vehicle / 90° ped, sweep ~0.5 s.

## Build status (this Linux VM, 2026-12-01)

### Server — builds

```
~/.dotnet/dotnet build Server/StorySync.Server.csproj -c Release
→ 0 errors, 1 warning (MSB3277: ICSharpCode.SharpZipLib version conflict
  1.3.3.11 vs 1.4.2.13 — pre-existing, from RageCoop.Server.dll, unrelated
  to the v3 StorySyncEvents.cs edit).
```

The server build includes the extended `StorySyncEvents.cs` (v3 appendix).
No server smoke test was re-run for v3 (v2's smoke test passed Nov 30;
the v3 change to the server assembly is additive constants + comments).

### Client — compile-checked, 0 errors

Scratch project `/tmp/v3check` (NOT part of the repo): `dotnet build`
targeting **net48, LangVersion 7.3**, against the **real**
`ScriptHookVDotNet3.dll` (3.7.0.188) and the **real built**
`RageCoop.Core.dll`, compiling the **real** v3 files
(`SharedMissionClient.cs`, `CompletionPush.cs`, `MissionGateV3.cs`,
`MissionScripts.cs`, `StorySyncEvents.cs`) plus their **real** v2
dependencies (`CutsceneSync.cs`, `CutsceneWatcher.cs`, `CutsceneMap.cs`)
and the **real** `RageCoop.Client/MissionGate.cs`.

```
→ Build succeeded. 0 errors, 11 warnings.
```

Warnings (all non-blocking, none introduced by v3 logic):
- 6× CS0618 `Game.GenerateHash(string)` is obsolete (research C's documented
  approach; still works in .188; the v2 files do not call it, so this is new
  surface but the same obsolete-but-working API).
- 4× CS0618 `Notification.Show(string, bool)` is obsolete — the same warning
  the v2 files (`CutsceneSync.cs`, `CutsceneWatcher.cs`) already produce.
- 1× CS0067 stub-only (`API.Events.OnTick` never used — in the scratch stub,
  not in repo code).

The check caught and fixed one real bug: `Player` was ambiguous between
`RageCoop.Client.Player` and `GTA.Player` in `SharedMissionClient`
(`TryGetHostPosition`) — now fully qualified. That is the only fix the
check produced.

Native/API surface re-verified by reflection against the bundled SHVDN3
.188 on 2026-12-01 (scratch program in `/tmp/v3reflect`, not in the repo):
every hash used matches research A/C exactly (`START_NEW_SCRIPT`
`0xE81651AD79516E48`, `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH`
`0x2C83A9DA6BFFC4F9`, `SET_MISSION_FLAG` `0xC4301E5121A0ED73`,
`SET_MISSION_NAME` `0x5F28ECF5FC84772F`, `STAT_SET_INT`
`0xB3271D7AB655B441`, `STAT_GET_INT` `0x767FBC2AC802EF3D`,
`STAT_SET_GXT_LABEL` `0x17695002FD8B2AE0`, `STAT_SAVE`
`0xE07BCA305B82D2FD`, `STAT_SAVE_PENDING` `0x7D3A583856F2C5AC`,
`GIVE_ACHIEVEMENT_TO_PLAYER` `0xBEC7076D64130195`,
`HAS_ACHIEVEMENT_BEEN_PASSED` `0x867365E111A3B6EB`, and the rest);
`Game.GenerateHash(string)` returns `int`; `Game.IsMissionActive` /
`Game.IsCutsceneActive` / `Game.GameTime` exist; `Player.ChangeModel(Model)`
exists; `Entity.IsVisible` / `IsCollisionEnabled` are settable;
`Ped.CurrentVehicle` / `VehicleTryingToEnter` / `LastVehicle`,
`Vehicle.Occupants`, `World.GetAllPeds()` / `GetAllVehicles()` all exist.

### What was NOT compiled

- **`EntityPool.cs` changes**: review-only. The v3 gate/matching edits exist
  only as the patch note (`EntityPool-v3-PATCH-NOTE.md`) — `EntityPool.cs`
  in the RAGECOOP tree is untouched. Two details in the patch note's helper
  are explicitly left open for the Windows step: the "model known" test
  (`LastFullSynced == 0` is a guess to verify against `Receive.cs`) and the
  vehicle-heading derivation (copy `SyncedVehicle.Update()`'s conversion,
  do not invent one).
- **The full RAGECOOP client build** (`RageCoop.Client.dll` cannot be built
  on Linux — needs NuGet packages + Fody), so `MissionGateV3.cs` has not
  been compiled as part of the real `RageCoop.Client` assembly yet.
- **`MissionSyncClient.cs` wiring** (§3 of the patch note) and the
  **server relay wiring** (§4): not applied, not compiled. The client
  compile-check stubs only the `RageCoop.Client` API surface (signatures
  copied verbatim from real source); it does not compile
  `MissionSyncClient.cs` itself.
- **No in-game behaviour is verified.** Nothing below has been run in GTA V.

## Deviations from the design doc (found while implementing)

1. **The matcher cannot live in `StorySync.Client` as the design implies.**
   `SyncedEntity.Model` / `.Position` / `.Heading` / `.Velocity` are
   `internal` to `RageCoop.Client` — `StorySync.Client` cannot read them.
   So `MissionGateV3` is written as a `RageCoop.Client`-namespace class
   (compiled into `RageCoop.Client.dll`) that works on snapshot structs
   (`RemoteSnapshot` / `LocalCandidate`) fed by `EntityPool`, which is the
   only place that can read the internal fields. The match rule itself is
   unchanged; only the plumbing moved. (Design §3.2 lists the remote fields
   without noting their accessibility.)
2. **`GET_HASH_OF_THIS_SCRIPT_NAME` takes no arguments.** Research A §7 T1
   suggests it for hashing a script name, but the native returns the
   *calling thread's own* script hash. The guard hash uses
   `Game.GenerateHash(scriptName)` (joaat) instead. If the thread-count
   guard miscounts on Windows, check this first.
3. **Lower-confidence protagonists left blank.** The design §2.2 table gives
   no protagonist for `franklin1` / `lamar1` / `trevor3`, and guessing from
   the script name would violate the no-guessing rule. `MissionScripts.cs`
   stores `""` for them: ghost join performs no protagonist switch for
   those missions, and the local-instance path refuses to start them until
   verified.
4. **Teleport source is `API.Players`, not the wire.** The design says
   "teleport next to the host (existing position tech)" without naming the
   source. Verified: `API.Players` is public (`API.cs:208`) and
   `Player.Position` has a public getter (`PlayerList.cs:169`), so no
   position field was added to `MissionStarted`. Teleport retries for 10 s
   while the host position is unknown, is deferred mid-cutscene, and is
   skipped while the local player is in a vehicle.
5. **Server relay is a follow-up, not in this prototype.** The task's file
   list (§9) covers `StorySyncEvents.cs` but not `MissionSyncServer.cs`, so
   the server still sends the v2 arg counts. The v3 fields are defined and
   the client reads them defensively (v2 payloads = "unknown identity"),
   but until §4 of the patch note is applied, no mission identity or
   pass/fail ever reaches a non-host. Ghost join still works (flag +
   teleport), just without a label or protagonist switch.
6. **`Game.GenerateHash` is marked `[Obsolete]` in SHVDN3 .188.** It still
   works (CS0618 warnings only) and is the approach research C documents
   for stat-name hashing. No replacement was adopted — the suggested
   `StringHash` APIs are unverified for this use.
7. **Ghost-leave flag edge (rogue-during-shared).** If a non-host triggers
   their own mission while ghost-joined, the mission flag is shared state
   and cannot tell the two apart; `LeaveGhostMode` clears the flag when the
   ghost set it, which would also clear the rogue mission's flag. Accepted
   as documented in code (design §6 rogue-during-shared); the gate keeps
   deletion off in shared mode either way.

## What is NOT verified — Windows test plan (design §10, verbatim)

Go/no-go gates first; the rest is tuning. Test mission for A/B:
`armenian1` (Franklin and Lamar, missionId 0) — short, Franklin-only,
script name verified. Both players as Franklin, standing together at
Simeon's dealership. Run A-T1–T4 off-server (v2's MissionGate is inert
there). Do not run T1–T5 with MissionGate in v2 form and expect a working
local mission — the gate will delete the non-host's mission entities.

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

### Fallback ladder (design §10.1, if a go/no-go gate fails)

1. If hiding breaks the local mission (B-T5 fails): sync-suppress only —
   never add local mission entities to the pool in shared mode, leave them
   visible.
2. If matching proves too noisy: in shared mode, suppress sync of *all*
   local mission entities and delete nothing — rely entirely on host-only sync.
3. If B-T1 fails: the identity in §3.1 collapses. Fall back to (2) plus a
   new distinguishing signal to be found in testing.
4. If ghost mode fails (A-T6): the floor is pure spectator — the non-host
   watches the host's synced entities with no flag and no objectives (v2
   behaviour, plus the MissionGate v3 fix so nothing of theirs is deleted).
5. If the local-instance path fails (A-T1): real progression for non-hosts
   stays impossible in-game; the cosmetic push + achievement award is the
   only progression-adjacent feature, and it must be sold as display-only.

### Open decisions for Cole (design §11 — unchanged)

1. Ghost mode as the default join (recommended) vs. local-instance as the default.
2. Cosmetic stat push: ship it? Opt-in or on by default?
3. Direct achievement awards once the index mapping is verified — in scope, or skip?
4. Grace period after mission end before rogue deletion resumes (5–10 s proposed; prototype default 7.5 s).
5. Completing the mission-script-name mapping (53 unmapped missions) — worth
   the decompiled-script work now, or map missions as they are tested?

## Sources

- `SHARED-MISSION-DESIGN.md` (§2–§8, §9 file list, §10 test plan),
  `research/A-mission-start.md`, `research/B-duplicate-suppression.md`,
  `research/C-completion-push.md`.
- `README.md` (v2 design), `Shared/CutsceneMap.json` (13 verified mission
  script names), `RageCoop.Client/MissionGate.cs`,
  `RageCoop.Client/Sync/EntityPool.cs` (v2 gate sites, line numbers in the
  patch note), `RageCoop.Client/Scripting/API.cs` (`API.Players`),
  `RageCoop.Client/PlayerList.cs` (`Player.Position`),
  `RageCoop.Client/Sync/Entities/SyncedEntity.cs` (internal fields —
  see Deviation 1).
