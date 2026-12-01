# StorySync — host-role story co-op for RAGECOOP (Legacy)

**v2. Legacy only (`GTA5.exe`). Base: Draythianna/RAGECOOP-V at `5df09a5`.**

v2 replaces v1's first-to-trigger mission lock with a **session host**:
one player is the host, everyone else is a player, and only the host
can start missions. The host's cutscene plays on everyone's screen,
non-hosts can't sync mission entities, and join-spawn cars park on
the street in different spots.

## The problem it fixes

RAGECOOP syncs mission peds and vehicles — but it has no idea a
mission is running. If two players each trigger the same mission
locally, each game spawns its own set of mission entities and they
duplicate. v1 coordinated this with a first-to-trigger lock; v2
makes it a host role instead, so there is always exactly one player
allowed to start missions, and the host's cutscene is the one
everyone watches.

## What it does

- **Session host** (`Server/MissionSyncServer.cs`) — the **first
  player to connect becomes host**. Everyone is told via
  `HostAssigned` / `HostChanged` (and sees a GTA notification).
  When the host disconnects, the host role passes to the
  **longest-connected remaining player**; with nobody left, there
  is no host. `/host` (anyone) shows the current host. Each
  player's **parking slot is their index in connect order**
  (host = 0); a reconnect gets a new, higher slot — slots are
  never reused or renumbered.
- **Host-only mission lock** — the v1 state machine
  (`Idle → Active → Ended → Idle`, in memory only) is kept, but
  the lock is now "only the session host can start a mission"
  instead of first-wins. A non-host's `MissionStartRequest` gets
  `MissionDenied` naming the session host, even when idle.
  Host disconnect mid-mission transfers the mission to the new
  session host (`MissionHostTransferred`); nobody remaining aborts
  it (`ReasonHostLeft`). `/mission` / `/mission status` (anyone),
  `/mission abort` (mission host or server console only).
  Late joiners get host + lock + slot on `OnPlayerReady`.
- **Host-only mission entities** — a `MissionGate` bridge
  (`RageCoop.Client/MissionGate.cs`, set by the StorySync client,
  read by `RageCoop.Client/Sync/EntityPool.cs`): while a mission
  is active and this client is not the host, EntityPool **never
  syncs mission entities** (identified by the game's
  `IS_ENTITY_A_MISSION_ENTITY` native) and **deletes them locally**
  instead — peds and vehicles, both on pickup and for entities
  already synced. **Ambient / proximity spawning is untouched:**
  every player keeps spawning ambient entities around themselves
  as normal, so areas away from the host are not empty.
- **Host cutscene on everyone's screen** (`Client/CutsceneSync.cs`
  + `Client/CutsceneWatcher.cs`, `Server/CutsceneRelay.cs`) —
  host-authoritative, no vote. The host's watcher detects a
  cutscene and sends `CutsceneDetected` (name, protagonist,
  duration, origin); the server broadcasts it to the non-hosts,
  who `REQUEST_CUTSCENE` + poll `HAS_CUTSCENE_LOADED`, reply
  `CutsceneReady`, and start together on `CutsceneGo`
  (all-ready or 10 s timeout, then a 2 s start delay). A
  non-host's cutscene never broadcasts. If a player's current
  protagonist doesn't match the cutscene's required one, their
  ped is snapshotted (model, position, heading, health, armor)
  and auto-switched with `Game.Player.ChangeModel`, then restored
  when the scene ends. Host skip relays to everyone
  (`CutsceneSkipBroadcast`); a non-host skipping locally just
  ends their own playback. Playback uses
  `START_CUTSCENE_AT_COORDS` at the broadcast origin (the host's
  position at cutscene start). When the watcher can't read a name
  (native-only mode — see below), the static map
  (`Shared/CutsceneMap.cs`) is tried and used **only when it
  yields exactly one candidate**; otherwise the name is sent
  empty and clients get a notify-only message.
- **Join-spawn street parking** (`Client/SpawnParking.cs`) —
  once per protagonist per session, after load and a 3 s settle,
  the player's nearest vehicle (within 25 m) is moved to a slot
  on the street in front of the house: road position from the
  nearest vehicle node, offset along the road by
  `slot × 7 m` plus a 2.5 m curb offset, heading = road heading.
  Never runs mid-mission; never moves the player; only moves the
  car if the slot is within 100 m. No hardcoded house coordinates
  — the street is derived from the player's actual spawn position
  every time.
- **Character awareness** — everything above resolves the
  player's **current protagonist** (Franklin / Michael / Trevor,
  by ped model hash) and works per character. Nothing is
  hardcoded to Franklin's house or one protagonist. Mission
  triggers, cutscene protagonist requirements, and parking are
  all per-protagonist.

## What it does NOT do (read this before playtesting)

- **It cannot hard-stop a mission already triggered locally.**
  Nothing in a script mod can stop the game's own mission script
  from starting on a non-host's machine. The enforcement is that
  a non-host's mission entities never sync and get cleaned up
  locally — their local mission will likely fail once its
  entities are deleted. That is intended, not a bug.
- **No interior sync, no shared save progress.** Mission
  completion is recorded in server memory only. Your own story
  save is still yours — the host is the one whose save advances.
- **Pass vs. fail is not known.** `MissionEnded` only means "the
  host's mission flag went false". The reason is `ended`,
  `aborted`, or `host-left` — never "passed".
- **Cutscene limits.** No verified CutSceneManager memory pattern
  exists for Legacy 3411/3889 yet, so the watcher runs in
  native-only mode (name unknown) until the pattern is re-found
  on Windows — see `CUTSCENE-WATCHER.md`. Cutscene origin XYZ +
  duration are blank in the map for all 62 scenes; the map
  fallback therefore rarely resolves to exactly one candidate
  until watcher logs fill the origins in — nothing is invented.
  A late joiner mid-cutscene gets nothing. A host disconnect
  mid-cutscene can leave a stale active scene on the server
  (harmless: the next broadcast supersedes it). Weapons are not
  snapshotted/restored on a protagonist switch, and cutscene
  actors are not registered (the map's Actors are handle strings,
  not ped handles we own) — scenes play with their baked actors.
- **It does not sync mission objectives or dialogue.** You see the
  host's mission entities because RAGECOOP already syncs them; you
  do not see their mission UI.
- **No persistence across server restarts.** Restart the server and
  the host, lock, and slots are gone.
- **Enhanced is out of scope.** Legacy only for v2.

## Cutscene map

The static mission → cutscene map lives in
[`CUTSCENE-MAP.md`](CUTSCENE-MAP.md): **13 missions, 62 cutscenes**
(Prologue through Nervous Ron), each name verified in the decompiled
mission script and cross-checked against the game's cutscene name
list and the LiveSplit autosplitter. Machine-readable forms are in
`Shared/CutsceneMap.json` (source of truth) and `Shared/CutsceneMap.cs`
(same data, generated from the JSON — do not edit by hand). Origin and
duration are unknown for every scene until the CutsceneWatcher log or
a manual fivemad lookup fills them in; nothing in the map is guessed.
This map supersedes the 5-mission prototype in
`V2-Prototype/CutsceneMap.cs` — do not compile both.

## Install (Legacy)

Build first — see [BUILD.md](BUILD.md). You need the two DLLs:
`StorySync.dll` (server) and `StorySync.Client.dll` (client).

**Everyone must run the same RAGECOOP build and the same StorySync
build.** A version mismatch is the #1 connect failure in RAGECOOP
generally, and it applies here too.

### Server (the machine hosting the RAGECOOP server)

```
<RAGECOOP server folder>\
  Resources\
    Server\
      StorySync\
        StorySync.dll          <- server build output, NOTHING else
    Client\
      StorySync\
        StorySync.Client.dll   <- client build output, NOTHING else
```

- Server side: the folder must be named `StorySync` and the DLL
  inside it must be named `StorySync.dll` — the loader builds the
  path as `<folder>\<folder>.dll`.
- Client side: the folder must be named `StorySync`. The server zips
  it to `StorySync.res` on startup and sends it to connecting
  clients. Do NOT put `RageCoop.*.dll` / `ScriptHookVDotNet*.dll` in
  either folder — the game/server already has them, and a second
  copy breaks type identity.
- Restart the server. You should see in the server log:
  `StorySync server loaded: mission lock ready (v2: session host = first player to connect). Use /mission status.`
  and `StorySync: cutscene broadcast handlers registered.`

### Players (Legacy GTA V, every player)

1. Same Draythianna RAGECOOP Legacy build as the server.
2. `ScriptHookV` (matching your game build — see the root README) +
   `ScriptHookVDotNet` **v3.7.0-nightly .188 — the known-good nightly
   on the test rig** (the .206 loader crashes at startup there; see
   the root TESTING.md) + `LemonUI SHVDN3` 2.2 or later.
3. In `ScriptHookVDotNet.ini` (GTA V root folder):
   `ScriptTimeoutThreshold=15000` — RAGECOOP is killed on startup
   as a "blocking script" at the default 5000. (The .188 zip's stock
   `.ini` has 5000 — set it back to 15000 after a manual .188 swap.)
4. Join the server. The client resource downloads automatically on
   connect — there is nothing to install by hand on the player side.
   If it does not load, check the SHVDN console for
   `StorySync client loaded`.

## Commands

| Command | Who | What |
|---|---|---|
| `/host` | anyone | Current session host (username + id), or "no session host yet" |
| `/mission` or `/mission status` | anyone | Lock state, host, start time, last mission |
| `/mission abort` | mission host, or server console | Ends the mission, unlocks, tells everyone |

## 2-player Legacy playtest checklist (v2)

Do these in order, with both players on the same builds.
Player A connects first (so A is host); B second.

- [ ] **Connect + host:** both join, both see each other in the
      world and in the player list. A sees "You are the session
      host". Both run `/host` → A. Server log shows the v2 load line.
- [ ] **Parking:** after spawning at the house, each player's car
      is on the street in front in a different spot — not stacked
      on the host. (Switch protagonist and re-check: each character
      parks at their own house's street.)
- [ ] **Status:** either player runs `/mission` → "no mission in
      progress".
- [ ] **Host trigger:** A (Franklin) walks into the first mission
      trigger. A sees "You are the mission host." B sees
      "[A] started a mission. Don't trigger one."
- [ ] **Non-host trigger denied:** while A is in a mission, B walks
      into a *different* mission trigger. B gets "Only the session
      host (A) can start a mission" — and B's local mission
      entities vanish instead of syncing (check: A sees no duplicate
      mission peds/vehicles from B). Note what B's game actually did
      — B's local mission will likely fail once its entities are
      deleted; that is the v2 enforcement working.
- [ ] **Second player joins:** B drives to A, fights / drives along.
      No duplicated mission peds or vehicles. B runs `/mission` →
      host is A. Ambient peds/vehicles still spawn around B normally
      (drive away from A — the world around B must not be empty).
- [ ] **Mission fail:** fail the mission on purpose. Both see
      "Mission ended (ended). You can start a mission now."
      `/mission` → "no mission in progress", last mission shows A.
- [ ] **Retry:** A restarts the mission, completes it. B sees the
      lock the whole time and never triggers a second copy.
- [ ] **Cutscene broadcast:** A triggers a mission with a cutscene
      (Franklin intro). B's screen plays the same cutscene at the
      same time. If B is on a different protagonist, B auto-switches
      to the cutscene's protagonist and is restored after.
      Host skips the cutscene → it skips for B too. A non-host
      skipping ends only their own playback.
- [ ] **Host disconnect:** while A hosts a mission, A Alt-F4s. B
      becomes host ("You are now the session host" / `/host` → B)
      and the mission transfers to B. If nobody is left, everyone
      sees "Mission ended (host-left)" and the lock clears.
- [ ] **Late join:** C joins mid-mission. C immediately sees
      "[A] is already in a mission. Don't trigger one." and `/host`
      shows the right host.
- [ ] **Abort:** A hosts, then runs `/mission abort`. Everyone sees
      "Mission ended (aborted)". B runs `/mission abort` while A
      hosts → "only the mission host can abort".
- [ ] **Reconnect:** a player disconnects and reconnects
      mid-session. They get a new (higher) parking slot — the old
      slot is not reused. No invisible-player or duplicate-ID issues
      from StorySync (that fix lives in the Draythianna base).

## Files

```
StorySync/
  README.md                  <- this file (v2)
  BUILD.md                   <- how to compile (Windows / CI; server also builds on Linux, see below)
  CUTSCENE-MAP.md            <- static mission -> cutscene map
  CUTSCENE-WATCHER.md        <- memory-reader prototype: pattern status, re-find procedure, test checklist
  StorySync.sln
  Shared/StorySyncEvents.cs  <- wire protocol (linked into both DLLs)
  Shared/CutsceneMap.json    <- cutscene map, machine-readable (source of truth)
  Shared/CutsceneMap.cs      <- cutscene map, C# (generated from the JSON)
  Server/MissionSyncServer.cs    <- session host + mission lock (partial class)
  Server/CutsceneRelay.cs        <- cutscene broadcast / ready / skip relay (partial class)
  Server/StorySync.Server.csproj   (net10.0 -> StorySync.dll)
  Client/MissionSyncClient.cs    <- mission flag polling + host gating + wiring
  Client/CutsceneSync.cs         <- cutscene playback, protagonist switch, map fallback
  Client/CutsceneWatcher.cs      <- cutscene detection + name-from-memory (native-only until pattern found)
  Client/SpawnParking.cs         <- join-spawn street parking
  Client/StorySync.Client.csproj   (net48 -> StorySync.Client.dll)
  V2-Prototype/                    <- cutscene vote + static mission->cutscene map (prototype, not wired in)
```

The host gate also touches the RAGECOOP tree itself (not the
StorySync folder): `RageCoop.Client/MissionGate.cs` (new — the
bridge flags) and `RageCoop.Client/Sync/EntityPool.cs` (mission-
entity pickup filter + already-synced cleanup). The installer is
untouched.

## Verification status (v2, 2026-12-01)

What was actually checked on this Linux VM — and what was not:

- **Server builds:** `dotnet build Server/StorySync.Server.csproj
  -c Release` → 0 errors. **Server smoke test:** the real server
  was run with the StorySync resource — it loads, registers the
  cutscene handlers, and logs the v2 ready line. No errors.
- **Client compile-checks:** the full client set
  (MissionSyncClient, CutsceneSync, CutsceneWatcher,
  SpawnParking, StorySyncEvents, CutsceneMap, MissionGate) was
  compiled with `dotnet build` targeting net48, LangVersion 7.3,
  against the real `ScriptHookVDotNet3.dll` (3.7.0.188) and the
  real built `RageCoop.Core.dll` → **0 errors**. One real bug was
  caught and fixed by this check: `(int)PedHash.Franklin/Trevor`
  needs `unchecked` (their hashes exceed `int.MaxValue`).
  Caveat: the check used a stub for the `RageCoop.Client` API
  surface (signatures copied from the real source) because
  `RageCoop.Client.dll` itself cannot be built on Linux (it needs
  NuGet packages + Fody). `EntityPool.cs` was review-verified only,
  not compiled: `IS_ENTITY_A_MISSION_ENTITY` exists in the bundled
  SHVDN3 enum (verified by reflection, value `0xA7B270912999B3C`),
  `SyncedPed.IsPlayer` exists, `Main.Logger.Warning` exists.
- **Native/API surface verified by reflection** against the bundled
  SHVDN3 3.7.0.188: `Hash.START_CUTSCENE` **does** exist
  (`0x186D5CB5E7B0FF7B` — an earlier `strings` check missed it;
  `START_CUTSCENE_AT_COORDS` is still used, by choice, because it
  takes the origin), `START_CUTSCENE_AT_COORDS`,
  `GET_CLOSEST_ROAD`, `GET_CLOSEST_VEHICLE_NODE_WITH_HEADING`,
  `REQUEST_CUTSCENE`, `HAS_CUTSCENE_LOADED` (no-arg),
  `STOP_CUTSCENE_IMMEDIATELY`, `REMOVE_CUTSCENE`,
  `GET_CUTSCENE_TOTAL_DURATION`, `WAS_CUTSCENE_SKIPPED`,
  `IS_CUTSCENE_ACTIVE`, `PathFind.GetNthClosestVehicleNodePositionWithHeading`
  (full signature), `Player.ChangeModel(Model)`,
  `Vehicle.GetPedOnSeat(VehicleSeat)`,
  `World.GetClosestVehicle(Vector3, float, params Model[])`,
  `PedHash.Franklin/Michael/Trevor`.
- **NOT verified here — needs the Windows playtest above:** any
  in-game behavior. In particular: host assignment on real
  connects, non-host mission-entity suppression in a live mission
  (and what happens to a non-host sitting in a mission vehicle
  when the lock starts), cutscene playback at the host's origin,
  the protagonist switch/restore round-trip, shared skip, the Go
  delay sync, the map fallback (rarely resolves until origins are
  filled in from watcher logs), and parking per protagonist
  (street position, curb offset, 7 m spacing, road-heading
  direction).

## Known limitations (v2)

1. Coordination + local cleanup, not hard enforcement (see "does
   NOT do" above).
2. Host transfer goes to the longest-connected remaining player,
   whether or not they were in the mission. Host selection default
   (first to connect) and transfer rule are documented picks —
   the user never answered how the host should be picked, so
   first-to-connect + longest-connected transfer is the default.
3. If a client joins in the tiny window before its resource loads,
   it may miss the `MissionState` sync — it will learn the host and
   lock on the next broadcast instead.
4. `Game.GameTime` wraps after ~24 days of continuous play; the
   500 ms guard treats a wrap as "guard met" rather than hanging.
5. The client was compile-checked on this Linux VM (see above) but
   the full RAGECOOP client build and any in-game test must happen
   on Windows. First live test must be the checklist above, on
   Legacy.
