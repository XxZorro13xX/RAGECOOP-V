# StorySync v3 — patch note: what still has to change in v2 files (NOT applied)

**Status: design + prototype instructions. Nothing in this file has been
applied to any v2 file.** The v3 prototype ships as new files only
(`Shared/MissionScripts.cs`, `Client/SharedMissionClient.cs`,
`Client/CompletionPush.cs`, `Client/MissionGateV3.cs`, plus the `// v3:`
appendix in `Shared/StorySyncEvents.cs`). The edits below are the exact
follow-up work for the Windows integration step. Do NOT apply them on this
Linux VM — `RageCoop.Client.dll` cannot be built here, `EntityPool.cs` was
review-verified only in v2, and the full client still needs Windows.

Line numbers refer to the v2 files as read on 2026-12-01.

---

## 1. `RageCoop.Client/MissionGateV3.cs` — placement (not an edit)

`StorySync/Client/MissionGateV3.cs` declares `namespace RageCoop.Client`
and MUST be compiled into **`RageCoop.Client.dll`**: copy it into the
RAGECOOP tree next to `RageCoop.Client/MissionGate.cs` and list it in
`RageCoop.Client.csproj`. Do **NOT** add it to
`StorySync/Client/StorySync.Client.csproj` — compiling it into both
assemblies would create two different `MissionGateV3` types and the gate
would silently not work (StorySync would write one copy, EntityPool would
read the other).

`RageCoop.Client/MissionGate.cs` itself needs **no change**: the v2 bools
stay as they are. `MissionGateV3` is a separate static class with the
split v2's two bools collapse (`SharedMissionActive`, `LocalMissionActive`,
`IsMissionHost`, `MissionHostPlayerId`).

---

## 2. `RageCoop.Client/Sync/EntityPool.cs` — v3 gate + shadow matching

### 2a. Deletion condition (4 sites — the v2 condition is wrong in v3)

Everywhere v2 tests `MissionGate.MissionActive && !MissionGate.IsMissionHost`,
use `MissionGateV3.IsDeleteAllowed((int)Game.GameTime)` instead — the exact
v3 condition `!SharedMissionActive && LocalMissionActive && !IsMissionHost`
plus the 5–10 s post-mission grace period (default 7.5 s,
`MissionGateV3.GracePeriodMs`):

| Site (v2 line) | Current v2 code | v3 replacement |
|---|---|---|
| Ped pickup filter, ~L428 | `if (MissionGate.MissionActive && !MissionGate.IsMissionHost && IsMissionEntity(p.Handle))` | Split into the two v3 branches below (§2b/§2c) — the delete half becomes the rogue branch only. |
| Already-synced ped cleanup, ~L481 | `if (c.IsLocal && !c.IsPlayer && MissionGate.MissionActive && !MissionGate.IsMissionHost && c.MainPed != null && IsMissionEntity(c.MainPed.Handle))` | Same split (§2c). |
| Vehicle pickup filter, ~L542 | `if (MissionGate.MissionActive && !MissionGate.IsMissionHost && IsMissionEntity(veh.Handle))` | Same split (§2b/§2c). |
| Already-synced vehicle cleanup, ~L617 | `if (v.IsLocal && MissionGate.MissionActive && !MissionGate.IsMissionHost && v.MainVehicle != null && IsMissionEntity(v.MainVehicle.Handle))` | Same split (§2c). |

`IsDeleteAllowed` never throws (fail-closed: false on error), and
`IsMissionEntity` keeps its existing fail-open wrapper (~L74) — an entity
whose mission-flag check threw is never deleted or hidden.

### 2b. Pickup-time matching (ped loop ~L428, vehicle loop ~L542)

In shared mode as a non-host, a mission-flagged handle NOT in the pool is a
local duplicate candidate, never a delete target. Replace the v2
delete-and-continue with:

```csharp
// v3: shared mode (non-host) — match-and-shadow, never delete.
// Rogue mode (no shared mission) — v2 behaviour: never sync + delete.
if (IsMissionEntity(p.Handle))  // ped loop; veh.Handle in the vehicle loop
{
    if (MissionGateV3.SharedMissionActive && !MissionGateV3.IsMissionHost)
    {
        // Build the candidate + remote snapshots and let the gate decide.
        // Remote set: pool entries with OwnerID == MissionGateV3.MissionHostPlayerId
        // and !IsPlayer. Model is null when the first full sync hasn't landed
        // (Model is internal to SyncedEntity — only this file can read it).
        var local = new MissionGateV3.LocalCandidate
        {
            Handle = p.Handle, ModelHash = p.Model.Hash,
            Position = p.Position, Heading = p.Heading, IsPed = true
        };
        var remotes = BuildHostRemoteSnapshots(isPed: true); // helper below
        MissionGateV3.TryShadowAtPickup(local, p, remotes);
        continue; // never sync a mission entity as a non-host (unchanged from v2)
    }
    if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
    {
        try { p.Delete(); } catch (Exception) { /* retry next tick */ }
        continue;
    }
    continue; // delete not allowed (grace period): don't sync, don't delete
}
```

Vehicle loop: same shape with `IsPed = false`, `veh.Model.Hash` /
`veh.Position` / `veh.Heading`, and keep the existing synced-occupant
removal before a rogue delete (v2 ~L544–560: remove still-synced occupants
first so no synced ped dangles after its vehicle is deleted).

Helper to add in `EntityPool` (it is the only place that can read the
internal fields — `SyncedEntity.Model` / `.Position` / `.Heading` /
`.Velocity` are `internal`):

```csharp
// v3 helper — build host-owned remote snapshots for the matcher.
// Model is null until the first full sync lands (Receive sets it only
// under IsFullSync); a null model means "defer, don't decide".
private static List<MissionGateV3.RemoteSnapshot> BuildHostRemoteSnapshots(bool isPed)
{
    var list = new List<MissionGateV3.RemoteSnapshot>();
    int hostId = MissionGateV3.MissionHostPlayerId;
    if (hostId == 0) return list;
    if (isPed)
    {
        foreach (SyncedPed c in PedsByID.Values.ToArray())
        {
            if (c.OwnerID != hostId || c.IsPlayer) continue;
            list.Add(new MissionGateV3.RemoteSnapshot
            {
                Id = c.ID,
                ModelHash = c.LastFullSynced == 0 ? (int?)null : c.Model.Hash,
                Position = c.Position, Heading = c.Heading, IsPed = true, IsPlayer = false
            });
        }
    }
    else
    {
        foreach (SyncedVehicle v in VehiclesByID.Values.ToArray())
        {
            if (v.OwnerID != hostId) continue;
            // SyncedVehicle has no Heading field; derive it from the
            // quaternion/rotation the same way Update() does, or store the
            // last synced heading. Do NOT guess the conversion — copy the
            // existing heading derivation from SyncedVehicle.Update().
            list.Add(new MissionGateV3.RemoteSnapshot
            {
                Id = v.ID,
                ModelHash = v.LastFullSynced == 0 ? (int?)null : v.Model.Hash,
                Position = v.Position, Heading = <derived, see note>,
                IsPed = false, IsPlayer = false
            });
        }
    }
    return list;
}
```

Two details to settle while writing the helper (do not guess them here):
- **Model-known test:** `LastFullSynced == 0` is used above as "no full sync
  yet" — verify against `SyncedEntity.IsReady` / `Receive.cs` (full sync
  sets `c.Model` only under `IsFullSync`). If `Model` is never null, track
  "model known" with a bool set where `Receive` assigns it.
- **Vehicle heading:** `SyncedVehicle` carries `Quaternion` / `Rotation`,
  not a `Heading` float. Derive the heading exactly the way
  `SyncedVehicle.Update()` already turns the synced rotation into the
  local vehicle's heading — copy that code, do not invent a conversion.

### 2c. Already-synced cleanup (ped ~L481, vehicle ~L617)

Replace the v2 delete with the v3 split:

```csharp
// v3: in shared mode, NEVER delete an already-synced local mission entity.
// DETACH-GAP (design §3.3): there is no detach-without-delete, so pre-lock
// locals are LEFT SYNCING (minor duplication leak) rather than deleted.
// When a detach path lands, call it here instead of leaving them.
if (c.IsLocal && !c.IsPlayer && c.MainPed != null && IsMissionEntity(c.MainPed.Handle))
{
    if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
    {
        try { RemovePed(c.ID, "MissionGate"); } catch (Exception) { /* retried next tick */ }
    }
    // else: shared mode or grace period — leave it alone entirely.
    continue;
}
```

Vehicle loop: same shape with `RemoveVehicle(v.ID, "MissionGate")` and the
existing synced-occupant removal before a rogue delete.

### 2d. Periodic sweep (~0.5 s, while a shared mission is active)

In `DoSync()` (`EntityPool.cs:352`), after the ped/vehicle loops, while
`MissionGateV3.SharedMissionActive && !MissionGateV3.IsMissionHost`:

```csharp
// v3: ~0.5 s shadow sweep (design §3). Throttle with a tick counter
// (e.g. every 30 ticks at 60 FPS) — the set is mission-flagged entities
// only, so it stays cheap. Live map from the allPeds/allVehicles already
// scanned this tick (handle -> Entity).
MissionGateV3.Sweep(BuildHostRemoteSnapshots(isPed: true)
        .Concat(BuildHostRemoteSnapshots(isPed: false)).ToList(),
    liveEntitiesByHandle, (int)Game.GameTime);
```

Note: `Sweep` takes one combined remote list; build both ped and vehicle
snapshots and concatenate. The live-entity map is `Dictionary<int, Entity>`
keyed by handle, built from the `allPeds` / `allVehicles` arrays `DoSync`
already fetched — do not call `World.GetAllPeds()` again.

### 2e. What is deliberately NOT changed in EntityPool.cs

- `RemovePed` (~L207) / `RemoveVehicle` (~L265) still delete the game
  entity. No detach path is added in this prototype (design §3.3 gap).
- The `IsMissionEntity` fail-open wrapper (~L74) is unchanged.
- The `don't-sync` half of the pickup filter stays on for non-hosts in
  BOTH rogue and shared modes (v2 behaviour, unchanged).
- Ambient / proximity spawning is untouched: matching only runs on
  mission-flagged handles.
- No server change is needed for the gate/matching (design §6).

---

## 3. `StorySync/Client/MissionSyncClient.cs` — v3 wiring (NOT applied)

Add a `SharedMissionClient` teammate alongside `CutsceneSync` /
`SpawnParking` (same pattern: construct in `OnStart`, tick in `OnTick`,
stop in `OnStop`):

```csharp
private SharedMissionClient _sharedMission; // v3

// OnStart, after the CutsceneSync/SpawnParking setup:
try
{
    _sharedMission = new SharedMissionClient(LogInfo, () =>
    {
        try { return API.Config.Username ?? ""; }
        catch (Exception) { return ""; }
    });
}
catch (Exception ex) { LogOnce("shared-init", "StorySync: SharedMissionClient setup failed: " + ex); }

// OnTick, after the teammate ticks:
try { if (_sharedMission != null) { _sharedMission.Tick(); } }
catch (Exception ex) { LogOnce("shared-tick", "StorySync: SharedMissionClient.Tick failed: " + ex); }

// OnStop:
try { if (_sharedMission != null) { _sharedMission.Stop(); } }
catch (Exception ex) { LogOnce("shared-stop", "StorySync: SharedMissionClient.Stop failed: " + ex); }
_sharedMission = null;
```

### 3a. Extended handlers — parse the v3 args, delegate to SharedMissionClient

All four run on a background thread today; the `Handle*` methods must be
called on the script thread, so `API.QueueAction()` them exactly like the
existing notification blocks do:

- **`OnMissionStarted`**: after the existing `_missionLocked` update, read
  args 2–5 defensively (`missionId` int default -1, `missionScript` /
  `displayName` / `protagonist` strings default "") and QueueAction
  `_sharedMission.HandleMissionStarted(hostName, hostId, missionId,
  missionScript, displayName, protagonist)`. A 2-arg (v2) payload means
  "unknown identity" — ghost join still proceeds.
- **`OnMissionEnded`**: read args 3–4 defensively (`missionId` default -1,
  `passedState` default `StorySyncEvents.PassedUnknown`) and QueueAction
  `_sharedMission.HandleMissionEnded(hostName, hostId, reason, missionId,
  passedState)`. Also call `MissionGateV3.NoteMissionEnded(Game.GameTime)`
  on the script thread (starts the grace period) and
  `MissionGateV3.ClearShadowsFromWorld()` is handled inside
  `LeaveGhostMode` — do not call it twice.
- **`OnMissionState`**: read args 6–9 defensively and QueueAction
  `_sharedMission.HandleMissionState(state, hostName, hostId, missionId,
  missionScript, displayName, protagonist)`.
- **`OnMissionHostTransferred`**: QueueAction
  `_sharedMission.HandleMissionHostTransferred(oldHost, newHost, newHostId)`.

### 3b. PollMissionFlag — the ghost-flag guard (REQUIRED, easy to miss)

The v2 reconciliation branch reports a flag that went true while the client
was a non-host if the client later becomes session host mid-mission. A
ghost-joined client MUST NOT be reported that way — its flag is the ghost
flag, not a mission start. Gate the reconciliation on the ghost state:

```csharp
// v2 reconciliation, with the v3 ghost guard:
if (current && _wasMissionActive && _amSessionHost && !_startReported
    && !_pendingEdge.HasValue
    && (_sharedMission == null || !_sharedMission.IsGhostJoined)) // v3
{
    _pendingEdge = true;
    _pendingSinceGameTime = now;
}
```

The `toSend == true` branch is already safe for a ghost (a non-host never
sends), and the `toSend == false` branch is safe too (a ghost is never the
mission host, so it only updates `_wasMissionActive`). Only the
reconciliation needs the guard.

### 3c. UpdateMissionGate — mirror the v3 split

```csharp
private void UpdateMissionGate()
{
    try
    {
        MissionGate.MissionActive = _missionLocked || _amMissionHost; // v2, unchanged
        MissionGate.IsMissionHost = _amMissionHost;                    // v2, unchanged
        // v3:
        MissionGateV3.UpdateFromClient(_missionLocked, _wasMissionActive,
            _amMissionHost, _lockedHostId);
    }
    catch (Exception ex)
    {
        LogOnce("missiongate", "StorySync: MissionGate update failed: " + ex);
    }
}
```

`_wasMissionActive` is the local flag as polled every tick — it is the
`LocalMissionActive` source (design §6). Note the ghost subtlety: while
ghost-joined, `_wasMissionActive` is true because of the ghost flag, so
`LocalMissionActive` reads true during a shared mission — that is the
correct row of the gate table (`Shared=true, Local=true` → never delete,
match-and-hide).

### 3d. Host-side identity — SendMissionStart

Before `API.SendCustomEvent(StorySyncEvents.MissionStartRequest, username,
pos)` in `SendMissionStart()`, identify the mission (host only, script
thread — safe here):

```csharp
// v3: report mission identity with the start request (design §4 step 2).
MissionScriptInfo started = SharedMissionClient.IdentifyRunningMission();
int missionId = started != null ? started.MissionId : StorySyncEvents.MissionIdUnknown;
string missionScript = started != null ? started.ScriptName : "";
string displayName = started != null ? started.DisplayName : "";
string protagonist = started != null ? started.Protagonist : "";
API.SendCustomEvent(StorySyncEvents.MissionStartRequest, username, pos,
    missionId, missionScript, displayName, protagonist);
```

A v2 server ignores the extra args; a v3 server relays them in
`MissionStarted` (see §4 below). Identity detection is NEEDS-WINDOWS-TEST.

---

## 4. `StorySync/Server/MissionSyncServer.cs` — relay the v3 fields (NOT done)

The server currently sends the v2 arg counts (`MissionStarted` 2 args,
`MissionEndedBroadcast` 3 args, `MissionState` 6 args). To carry mission
identity + outcome it must:

- **`OnMissionStartRequest`**: read args 2–5 defensively (missionId /
  missionScript / displayName / protagonist, defaults -1 / ""), store them
  in the mission state alongside `_host` / `_hostName` / `_hostId`, and
  broadcast them in `MissionStarted` (`_hostName, _hostId, missionId,
  missionScript, displayName, protagonist`).
- **`SendMissionStateTo`**: append the stored identity (args 6–9).
- **`EndMissionLocked`**: broadcast `MissionEndedBroadcast` with the stored
  missionId and a `passedState`. **Pass/fail is unproven** (design §5):
  until an inference is proven on Windows, send
  `StorySyncEvents.PassedUnknown` — never claim a pass. The cosmetic push
  refuses anything but `PassedPassed`, so an unknown pass is safe by
  construction.
- **`/mission status`**: optionally show the mission display name when known.

No new event types. No change to the host/lock state machine.

---

## 5. Project files

- `StorySync/Client/StorySync.Client.csproj`: add
  `<Compile Include="SharedMissionClient.cs" />`,
  `<Compile Include="CompletionPush.cs" />`, and
  `<Compile Include="..\Shared\MissionScripts.cs" Link="MissionScripts.cs" />`.
  Do **NOT** add `MissionGateV3.cs` here (see §1).
- `StorySync/Server/StorySync.Server.csproj`: add
  `<Compile Include="..\Shared\MissionScripts.cs" Link="MissionScripts.cs" />`
  (the server needs the table only if it validates mission ids; otherwise
  skip it — `StorySyncEvents.cs` is already linked into both DLLs).
- `RageCoop.Client.csproj` (Windows): add
  `<Compile Include="MissionGateV3.cs" />` next to `MissionGate.cs`.

---

## 6. Behavioural notes for the Windows tester (from the prototype)

- Ghost mode is the default (`GhostJoinEnabled = true`); the local-instance
  path is off by default (`LocalInstanceEnabled = false`); the cosmetic
  push is off by default (`CompletionPush.Enabled = false`,
  `SaveAfterPush = false`); shadow collision-off is off by default
  (`MissionGateV3.DisableCollisionOnShadow = false`). Flip them one at a
  time, in that order, and only after the go/no-go gates in PROTOTYPE.md.
- `GET_HASH_OF_THIS_SCRIPT_NAME` takes NO arguments (it returns the calling
  thread's own script hash). The prototype uses `Game.GenerateHash(name)`
  for guard hashes — if the thread-count guard miscounts on Windows, check
  that first (see `SharedMissionClient.IsScriptRunning`).
- The three lower-confidence mappings (`franklin1`, `lamar1`, `trevor3`)
  have a BLANK protagonist in `MissionScripts.cs` (not guessed). Ghost join
  for those missions performs no protagonist switch, and the local-instance
  path refuses to start them until verified.
- `STAT_SET_GXT_LABEL` is called with the mission display name; whether the
  game shows it verbatim or needs a GXT key is untested (research C §7 T1/T6).
