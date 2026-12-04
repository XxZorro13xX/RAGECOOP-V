// StorySync — SpawnParking (v2 piece D: join-spawn street parking).
//
// When a player joins/spawns in at their house, their personal car
// currently stacks on top of the host's car. This class moves the
// nearest vehicle to the player onto the street in front of the
// house, at a slot position that depends on the server-assigned
// parking slot (0 = host/first player; never reused in a session),
// so each player's car ends up parked a few metres apart along the
// road instead of on top of each other.
//
// NO house coordinates are hardcoded anywhere in this file. The
// street is derived at runtime from the player's ACTUAL spawn
// position, via the nearest vehicle path node + its heading, so it
// works for every protagonist (Franklin / Michael / Trevor, each
// with their own house) and for any other spawn point the game
// produces. See the TODO at the bottom for the last-resort
// hardcoded-slot fallback — it is intentionally left empty.
//
// Wiring (a teammate owns this): MissionSyncClient constructs one
// instance, calls SetSlot() when the server assigns a slot, and
// calls Tick() once per MissionSyncClient tick (script thread —
// GTA natives are safe there). See the public API below.
//
// Safety contract (same as MissionSyncClient / CutsceneWatcher):
//   - Tick() never throws. Every native call is individually
//     try/catch-guarded; a failure here must never break the
//     RAGECOOP tick.
//   - The player's own character is never moved, only a vehicle.
//   - Never runs while a mission is active (Game.IsMissionActive).
//     A pending pass waits for the mission to end instead of
//     moving a car mid-mission.
//   - One parking pass per protagonist per session. The pass is
//     consumed when it runs, whatever the outcome.
//   - v4.2: after a successful pass, the parked car is re-checked
//     (first re-check ~5 s after parking, then about every 30 s)
//     and respawned at its street slot if the game despawned it
//     (model + slot + heading + colours + plate are recorded).
//     The re-check never runs mid-mission, in a vehicle, or during
//     a cutscene. The car IS marked as a mission entity right after
//     parking (and on respawn) so the game will not ambient-despawn
//     it — and its handle is registered as protected in
//     MissionGateV3, which is what keeps the gate / EntityPool /
//     WorldThread from shadowing or deleting the player's own car
//     (see the evaluation note above the re-check section). The
//     first re-check is fast because the despawn happens within
//     seconds of spawn, before any mission starts.
//   - A vehicle is only moved if the computed slot is within
//     MaxSlotDistanceM of the player — cars are never teleported
//     across the map.
//   - No static state. All state is instance-level.
//
// C# 7.3, net48 (matches StorySync.Client). No new dependencies.

using GTA;
using GTA.Math;
using GTA.Native;
using RageCoop.Client;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public sealed class SpawnParking
    {
        // ------------------------------------------------------------------
        // Tuning constants
        // ------------------------------------------------------------------

        // How far from the player to look for the personal vehicle.
        // At house spawn the protagonist's car is in the driveway /
        // garage area, a few metres away; 25 m covers it without
        // reaching into the street traffic.
        private const float VehicleSearchRadiusM = 25f;

        // A computed slot further than this from the player is not
        // trusted — never teleport a car across the map.
        private const float MaxSlotDistanceM = 100f;

        // Along-road spacing between parking slots (one car length
        // plus a gap, so bumpers don't overlap).
        private const float SlotSpacingM = 7f;

        // Lateral offset from the road centreline toward the curb,
        // on the house side (see ComputeSlotPosition). v4.3: was
        // 2.5 m, which left the car IN the lane (Dec 3 test 3: both
        // cars at Y≈-1460, mid-road, road centreline Y≈-1462). A
        // two-lane road is ~7 m wide, so the centreline-to-curb is
        // ~3.5 m; a parked car centre at 4.5 m puts its road-side
        // edge at the curb and the car fully off the road.
        private const float CurbOffsetM = 4.5f;

        // How long after a protagonist first appears (connect or
        // character switch) to wait before running the pass, so the
        // game has time to spawn the personal vehicle at the house.
        // Game.GameTime milliseconds.
        private const int SettleMs = 3000;

        // How often to re-check a parked car (Game.GameTime ms).
        // v4.2: the game despawns an unoccupied parked car (Dec 3
        // test 2 — the rig's car vanished from the street slot after
        // parking), so a parked car is re-checked on this cadence
        // and respawned at its slot if it is gone. Cheap: one
        // Exists() + a few native reads per parked car per interval.
        // The FIRST re-check runs only a few seconds after the
        // parking pass (FirstRecheckDelayMs), because the despawn
        // happens within the first seconds of spawning in — the car
        // should come back almost at once, not 30 s later.
        private const int ParkedRecheckIntervalMs = 30000;
        private const int FirstRecheckDelayMs = 5000;

        // Parameters for the vehicle-node natives (see
        // TryGetStreetFromNode): nodeType 1 = any dry path
        // (0 = main roads only, 3 = water), zMeasureMult 3.0 and
        // zTolerance 0 are the values used by every in-game script
        // and by SHVDN's own PathFind wrappers.
        private const int NodeTypeAnyRoad = 1;
        private const float NodeZMeasureMult = 3.0f;
        private const float NodeZTolerance = 0.0f;

        private readonly Action<string> _log;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        private int _slot; // server-assigned parking slot, default 0 (host)
        private bool _slotAssigned; // SetSlot has run (else _slot 0 is just the default, not "host")
        private bool _stopped;

        // Protagonists that already had their one parking pass this
        // session. Reset on disconnect, so a reconnect re-parks
        // (reconnect re-spawns at the house).
        private readonly HashSet<PedHash> _parkedProtagonists = new HashSet<PedHash>();

        // Parked-car record (v4.2): what was parked, so the re-check
        // can tell whether the game despawned it and put the same
        // car back. One record per protagonist (the pass is per
        // protagonist). The Vehicle handle may go stale — the
        // re-check treats Exists() == false as "despawned".
        private struct ParkedCarRecord
        {
            public Vehicle Vehicle;
            public int ModelHash;
            public Vector3 SlotPosition;
            public float Heading;
            public int PrimaryColour;   // GET_VEHICLE_COLOURS index, -1 = unknown
            public int SecondaryColour; // GET_VEHICLE_COLOURS index, -1 = unknown
            public string NumberPlate;  // null/empty = unknown, do not set
            public int LastRecheckGameTime; // 0 = never re-checked
            public int ParkedGameTime;      // when the car was parked
            public bool FirstRecheckDone;   // the fast first re-check ran
        }

        private readonly Dictionary<PedHash, ParkedCarRecord> _parkedCars =
            new Dictionary<PedHash, ParkedCarRecord>();

        // Protagonist waiting out the settle delay / a mission.
        private PedHash? _pendingProtagonist;
        private int _pendingSinceGameTime;
        private bool _pendingMissionLogged;

        public SpawnParking(Action<string> log)
        {
            _log = log ?? delegate (string s) { };
        }

        /// <summary>
        /// Parking slot assigned by the server (0 = host / first
        /// player; never reused within a session). The slot shifts
        /// this player's car along the road by slot * 7 m.
        /// </summary>
        public void SetSlot(int slot)
        {
            _slot = slot < 0 ? 0 : slot;
            _slotAssigned = true;
            Log("SpawnParking: parking slot set to " + _slot + ".");
        }

        public void Stop()
        {
            _stopped = true;
        }

        // ------------------------------------------------------------------
        // Tick — call once per tick from MissionSyncClient.OnTick
        // (script thread). Never throws.
        // ------------------------------------------------------------------

        public void Tick()
        {
            if (_stopped)
            {
                return;
            }

            try
            {
                bool onServer;
                try
                {
                    onServer = API.IsOnServer;
                }
                catch (Exception ex)
                {
                    LogOnce("isonserver", "SpawnParking: API.IsOnServer failed: " + ex.Message);
                    return;
                }

                if (!onServer)
                {
                    // Not connected: forget everything, so a
                    // reconnect starts clean (mirrors
                    // MissionSyncClient's disconnect reset).
                    // Unregister the protected handles first: handles
                    // are per-session and a stale entry could protect
                    // an unrelated vehicle in a later session.
                    foreach (ParkedCarRecord record in _parkedCars.Values)
                    {
                        try { MissionGateV3.UnprotectVehicle(record.Vehicle != null ? record.Vehicle.Handle : 0); } catch (Exception) { }
                    }
                    _parkedProtagonists.Clear();
                    _parkedCars.Clear();
                    _pendingProtagonist = null;
                    _pendingMissionLogged = false;
                    return;
                }

                bool loading;
                try
                {
                    loading = Game.IsLoading;
                }
                catch (Exception ex)
                {
                    LogOnce("isloading", "SpawnParking: Game.IsLoading failed: " + ex.Message);
                    return;
                }
                if (loading)
                {
                    return;
                }

                Ped character;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                    if (character == null || !character.Exists())
                    {
                        return; // no character yet (still loading in)
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("character", "SpawnParking: could not read player character: " + ex.Message);
                    return;
                }

                PedHash protagonist;
                try
                {
                    // Cast form matches RAGECOOP's own use
                    // (RageCoop.Client/Sync/EntityPool.cs):
                    //   (PedHash)p.Model.Hash
                    protagonist = (PedHash)character.Model.Hash;
                }
                catch (Exception ex)
                {
                    LogOnce("modelhash", "SpawnParking: could not read character model hash: " + ex.Message);
                    return;
                }

                // Franklin02 is the mission-variant model of
                // Franklin (same person, same house) — treat it as
                // Franklin so a mid-mission model swap does not
                // trigger a second pass.
                if (protagonist == PedHash.Franklin02)
                {
                    protagonist = PedHash.Franklin;
                }

                if (protagonist != PedHash.Franklin
                    && protagonist != PedHash.Michael
                    && protagonist != PedHash.Trevor)
                {
                    // Not one of the three protagonists (e.g. a
                    // modded player model): no house to park at,
                    // nothing to do. Any pending pass is dropped —
                    // the protagonist changed to something else.
                    _pendingProtagonist = null;
                    _pendingMissionLogged = false;
                    return;
                }

                if (_parkedProtagonists.Contains(protagonist))
                {
                    // This protagonist already had its one pass — but
                    // the parked car may have despawned since (Dec 3
                    // test 2). Re-check it on the re-check cadence
                    // and respawn it at its slot if it is gone.
                    // Host and non-host alike: it is each player's
                    // own car.
                    RecheckParkedCar(protagonist, character);
                    return;
                }

                int now;
                try
                {
                    now = Game.GameTime;
                }
                catch (Exception ex)
                {
                    LogOnce("gametime", "SpawnParking: Game.GameTime failed: " + ex.Message);
                    return;
                }

                if (!_pendingProtagonist.HasValue || _pendingProtagonist.Value != protagonist)
                {
                    // New protagonist (connect or character switch):
                    // start the settle clock, do not park yet.
                    _pendingProtagonist = protagonist;
                    _pendingSinceGameTime = now;
                    _pendingMissionLogged = false;
                    return;
                }

                int elapsed = now - _pendingSinceGameTime;
                if (elapsed < 0)
                {
                    // Game.GameTime wrapped (~24 days); treat the
                    // settle delay as met rather than waiting.
                    elapsed = SettleMs;
                }
                if (elapsed < SettleMs)
                {
                    return; // still settling — let the car spawn first
                }

                bool missionActive;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("ismissonactive", "SpawnParking: Game.IsMissionActive failed: " + ex.Message);
                    return;
                }
                if (missionActive)
                {
                    // Never move cars mid-mission. Wait it out —
                    // the pending pass is NOT consumed.
                    if (!_pendingMissionLogged)
                    {
                        _pendingMissionLogged = true;
                        Log("SpawnParking: waiting for mission to end before parking for "
                            + protagonist + " (slot " + _slot + ").");
                    }
                    return;
                }

                // All gates passed: run the one parking pass for
                // this protagonist. The pass is consumed whatever
                // the outcome — one pass per protagonist per session.
                _pendingProtagonist = null;
                _pendingMissionLogged = false;
                _parkedProtagonists.Add(protagonist);
                RunParkingPass(protagonist, character);
            }
            catch (Exception ex)
            {
                // A tick handler must never throw: it would break
                // the whole RAGECOOP tick for every resource.
                LogOnce("tick", "SpawnParking: Tick failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // One parking pass
        // ------------------------------------------------------------------

        private void RunParkingPass(PedHash protagonist, Ped character)
        {
            // v4.3 — NEW RULE (Cole, Dec 3): do NOT teleport or move
            // the host's car. The host is slot 0; only park non-host
            // (joining) players' cars. The host's car stays in the
            // driveway where it spawned. This also sidesteps the
            // host-car despawn (run 2: the host's car despawned ~65 s
            // after parking and the safety net had to respawn it).
            // _slotAssigned guards the default: until SetSlot runs,
            // _slot is 0 by default, which must NOT be read as "host".
            if (_slotAssigned && _slot == 0)
            {
                LogOnce("host-skip", "SpawnParking: host (slot 0) — car stays in the driveway, not parked.");
                return;
            }
            Vector3 playerPos;
            try
            {
                playerPos = character.Position;
            }
            catch (Exception ex)
            {
                LogOnce("position", "SpawnParking: could not read player position: " + ex.Message);
                return;
            }

            // Only park when the player is on foot. If they are
            // already driving, moving a car under/near them is
            // wrong — and at house spawn they are on foot.
            bool inVehicle;
            try
            {
                inVehicle = character.IsInVehicle();
            }
            catch (Exception ex)
            {
                LogOnce("isinvehicle", "SpawnParking: IsInVehicle failed: " + ex.Message);
                return;
            }
            if (inVehicle)
            {
                Log("SpawnParking: " + protagonist + " is in a vehicle, skipping parking pass (slot "
                    + _slot + ").");
                return;
            }

            // Target vehicle: nearest to the player within 25 m.
            // ASSUMPTION (documented): at house spawn, the nearest
            // vehicle is overwhelmingly the protagonist's personal
            // vehicle parked at the house. There is no
            // house/spawn-point or ownership data in RAGECOOP or
            // SHVDN to identify it any more precisely — the
            // nearest-vehicle rule is the only signal available,
            // and it is checked again on Windows (see the TODO at
            // the bottom of this file).
            Vehicle vehicle = null;
            try
            {
                vehicle = World.GetClosestVehicle(playerPos, VehicleSearchRadiusM);
            }
            catch (Exception ex)
            {
                LogOnce("closestvehicle", "SpawnParking: World.GetClosestVehicle failed: " + ex.Message);
                return;
            }
            if (vehicle == null)
            {
                Log("SpawnParking: no vehicle within " + VehicleSearchRadiusM + " m of " + protagonist
                    + " at house spawn, nothing to park (slot " + _slot + ").");
                return;
            }
            try
            {
                if (!vehicle.Exists())
                {
                    Log("SpawnParking: nearest vehicle no longer exists, nothing to park.");
                    return;
                }
            }
            catch (Exception ex)
            {
                LogOnce("vehicleexists", "SpawnParking: vehicle.Exists failed: " + ex.Message);
                return;
            }

            // Don't move a car someone is driving (e.g. an NPC's
            // car that happens to be nearest). The personal car at
            // house spawn is empty.
            try
            {
                Ped driver = vehicle.GetPedOnSeat(VehicleSeat.Driver);
                if (driver != null && driver.Exists())
                {
                    Log("SpawnParking: nearest vehicle is occupied, leaving it alone (slot "
                        + _slot + ").");
                    return;
                }
            }
            catch (Exception ex)
            {
                // Best-effort guard only; a failure here must not
                // block the pass.
                LogOnce("driver-seat", "SpawnParking: GetPedOnSeat failed, proceeding anyway: " + ex.Message);
            }

            Vector3 vehiclePos;
            try
            {
                vehiclePos = vehicle.Position;
            }
            catch (Exception ex)
            {
                LogOnce("vehiclepos", "SpawnParking: could not read vehicle position: " + ex.Message);
                return;
            }

            // Derive the street from the player's actual position.
            Vector3 roadPos;
            float roadHeading;
            if (!TryGetStreet(playerPos, out roadPos, out roadHeading))
            {
                Log("SpawnParking: could not find the street near " + protagonist
                    + " (player " + playerPos + "), leaving the car where it is (slot "
                    + _slot + ").");
                return;
            }

            // Sanity: the road node must be near the player, or the
            // lookup returned something useless — never teleport a
            // car across the map.
            if (roadPos.DistanceTo(playerPos) > MaxSlotDistanceM)
            {
                Log("SpawnParking: nearest road node is " + roadPos.DistanceTo(playerPos).ToString("0")
                    + " m away (> " + MaxSlotDistanceM + " m), leaving the car where it is (slot "
                    + _slot + ").");
                return;
            }

            Vector3 slotPos = ComputeSlotPosition(roadPos, roadHeading, _slot, playerPos);
            if (slotPos.DistanceTo(playerPos) > MaxSlotDistanceM)
            {
                Log("SpawnParking: computed slot " + slotPos + " is "
                    + slotPos.DistanceTo(playerPos).ToString("0")
                    + " m away (> " + MaxSlotDistanceM + " m), leaving the car where it is (slot "
                    + _slot + ").");
                return;
            }

            try
            {
                vehicle.Position = slotPos;
            }
            catch (Exception ex)
            {
                LogOnce("setpos", "SpawnParking: setting vehicle position failed: " + ex.Message);
                return;
            }
            try
            {
                vehicle.Heading = roadHeading;
            }
            catch (Exception ex)
            {
                LogOnce("setheading", "SpawnParking: setting vehicle heading failed: " + ex.Message);
                // Position already moved; heading is cosmetic next
                // to that — keep the pass as done, just log it.
            }
            try
            {
                vehicle.Velocity = Vector3.Zero; // don't let it roll off
            }
            catch (Exception)
            {
                // Best-effort; the car is already parked.
            }

            Log("SpawnParking: parked " + protagonist + "'s car (slot " + _slot + ") from "
                + vehiclePos + " to street slot " + slotPos + " heading " + roadHeading.ToString("0") + ".");

            // v4.2 — record what was parked, so the re-check can
            // respawn it if the game despawns it (Dec 3 test 2: the
            // rig's car vanished from the street slot after parking).
            // Model + slot + heading are the must-haves; colours and
            // plate are best-effort (a failed read leaves a sentinel
            // and the respawn skips that property).
            ParkedCarRecord record = new ParkedCarRecord();
            record.Vehicle = vehicle;
            record.SlotPosition = slotPos;
            record.Heading = roadHeading;
            record.PrimaryColour = -1;
            record.SecondaryColour = -1;
            record.NumberPlate = null;
            record.FirstRecheckDone = false;
            try
            {
                record.LastRecheckGameTime = Game.GameTime;
                record.ParkedGameTime = Game.GameTime;
            }
            catch (Exception)
            {
                record.LastRecheckGameTime = 0;
                record.ParkedGameTime = 0;
            }
            try
            {
                record.ModelHash = vehicle.Model.Hash;
            }
            catch (Exception ex)
            {
                LogOnce("record-model", "SpawnParking: could not read parked-car model: " + ex.Message);
                return;
            }
            int primaryColour;
            int secondaryColour;
            if (TryReadVehicleColours(vehicle, out primaryColour, out secondaryColour))
            {
                record.PrimaryColour = primaryColour;
                record.SecondaryColour = secondaryColour;
            }
            string plate;
            if (TryReadNumberPlate(vehicle, out plate))
            {
                record.NumberPlate = plate;
            }
            _parkedCars[protagonist] = record;

            // v4.2 — stop the despawn at the source (and keep the
            // re-check below as the safety net): mark the parked car
            // a mission entity so the game will not ambient-despawn
            // it, and register its handle as protected so the gate
            // and the pool never shadow or delete the player's own
            // car. See the mission-entity note above RecheckParkedCar.
            ProtectParkedCar(vehicle);
        }

        // ------------------------------------------------------------------
        // Parked-car re-check + respawn (v4.2)
        //
        // Mission-entity evaluation (Dec 3, 2026 - ADOPTED in v4.2,
        // with a guard). Cause investigation (code reads only, no
        // game run): SpawnParking only moves the car (never deletes
        // it); the game's own spawn logic creates the personal
        // vehicle engine-side (main.c has only 10 CREATE_VEHICLE
        // calls, all mission-specific) and no script flags it a
        // mission entity at spawn - main.c:98218 only marks the
        // vehicle the player is IN, on a cleanup path. EntityPool's
        // gate-delete needs a stable local mission flag (500 ms
        // EdgeGuard) - false at spawn - and its soft-limit delete
        // only fires on the first pickup tick, before the parking
        // move the logs prove happened, so neither fits the
        // move-then-vanish timing; WorldThread's traffic-off delete
        // runs at connect (before the move) and only when
        // DisableTraffic is true (default false). Net: the despawn
        // is the game's own ambient cleanup of an unflagged,
        // unoccupied car within seconds of spawn - the respawn alone
        // would keep bringing it back in a loop. So the parked car
        // IS marked a mission entity (ProtectParkedCar), which stops
        // the game's cleanup and makes EntityPool's pickup filter
        // skip it. The conflict that blocked this before - the gate
        // would shadow the player's own car whenever the two same-
        // model Buffalos are within 5 m during a shared mission, and
        // IsExcluded() does not cover an unoccupied parked car - is
        // closed by the protected-handle registry: MissionGateV3
        // .ProtectVehicle() registers the handle, TryShadowAtPickup
        // and the sweep refuse protected handles, EntityPool's
        // gate-delete and soft-limit paths skip them, and
        // WorldThread's traffic-off sweep skips them too. If the
        // game ever clears the flag, the registry + the respawn
        // still cover it.
        // ------------------------------------------------------------------

        /// <summary>
        /// Periodic re-check for a parked car (first re-check a few
        /// seconds after parking, then about every 30 s, per
        /// protagonist). If the parked vehicle no longer exists, respawn
        /// a vehicle of the same model at the recorded street slot with
        /// the saved properties. Never respawns while a mission is
        /// active (the mission may be using the car as a mission
        /// vehicle - armenian1's repo cars / the player's own car -
        /// and the parking contract is free-roam only), while the
        /// player is in a vehicle, or during a cutscene. A respawned
        /// car is tracked under the same record, so a second despawn
        /// respawns it again. Never throws.
        /// </summary>
        private void RecheckParkedCar(PedHash protagonist, Ped character)
        {
            ParkedCarRecord record;
            if (!_parkedCars.TryGetValue(protagonist, out record))
            {
                return; // parked, but nothing was recorded (no car found, etc.)
            }
            int now;
            try
            {
                now = Game.GameTime;
            }
            catch (Exception ex)
            {
                LogOnce("recheck-time", "SpawnParking: Game.GameTime failed in re-check: " + ex.Message);
                return;
            }
            int elapsed = ElapsedMs(now, record.LastRecheckGameTime);
            bool firstDue = !record.FirstRecheckDone
                && ElapsedMs(now, record.ParkedGameTime) >= FirstRecheckDelayMs;
            if (!firstDue && record.LastRecheckGameTime != 0 && elapsed < ParkedRecheckIntervalMs)
            {
                return; // not due yet
            }
            if (firstDue)
            {
                record.FirstRecheckDone = true;
            }
            record.LastRecheckGameTime = now;
            _parkedCars[protagonist] = record;

            bool missionActive;
            try
            {
                missionActive = Game.IsMissionActive;
            }
            catch (Exception ex)
            {
                LogOnce("recheck-mission", "SpawnParking: Game.IsMissionActive failed in re-check: " + ex.Message);
                return;
            }
            if (missionActive)
            {
                return; // never touch the car mid-mission; retry after it ends
            }

            bool exists = false;
            try
            {
                exists = record.Vehicle != null && record.Vehicle.Exists();
            }
            catch (Exception ex)
            {
                LogOnce("recheck-exists", "SpawnParking: parked-car Exists check failed: " + ex.Message);
                return;
            }
            if (exists)
            {
                return; // still there, nothing to do
            }

            // Gone. Do not respawn while the player is in a vehicle
            // (they may be driving it — the handle can be stale) or
            // during a cutscene (never move/spawn cars under one).
            bool inVehicle;
            try
            {
                inVehicle = character.IsInVehicle();
            }
            catch (Exception ex)
            {
                LogOnce("recheck-invehicle", "SpawnParking: IsInVehicle failed in re-check: " + ex.Message);
                return;
            }
            if (inVehicle)
            {
                return;
            }
            bool cutsceneActive;
            try
            {
                cutsceneActive = Game.IsCutsceneActive;
            }
            catch (Exception ex)
            {
                LogOnce("recheck-cutscene", "SpawnParking: Game.IsCutsceneActive failed in re-check: " + ex.Message);
                return;
            }
            if (cutsceneActive)
            {
                return;
            }

            Vehicle respawned = RespawnParkedCar(record);
            if (respawned == null)
            {
                return; // model did not load, or creation failed — retry next re-check
            }
            record.Vehicle = respawned;
            record.LastRecheckGameTime = now;
            _parkedCars[protagonist] = record;
            Log("SpawnParking: parked car was despawned — respawned at the street slot (" + record.SlotPosition + ").");
        }

        /// <summary>
        /// Create the recorded car again at its street slot with the
        /// saved properties. Returns the new Vehicle, or null when the
        /// model did not load or creation failed (the caller retries
        /// at the next re-check). Never throws.
        /// </summary>
        private Vehicle RespawnParkedCar(ParkedCarRecord record)
        {
            Model model = null;
            try
            {
                model = new Model(record.ModelHash);
                if (!model.Request(1000))
                {
                    Log("SpawnParking: parked-car model did not load in time — will retry at the next re-check.");
                    return null;
                }
            }
            catch (Exception ex)
            {
                LogOnce("respawn-model", "SpawnParking: parked-car model request failed: " + ex.Message);
                return null;
            }
            Vehicle vehicle = null;
            try
            {
                vehicle = World.CreateVehicle(model, record.SlotPosition, record.Heading);
            }
            catch (Exception ex)
            {
                LogOnce("respawn-create", "SpawnParking: CreateVehicle failed: " + ex.Message);
                return null;
            }
            finally
            {
                try
                {
                    if (model != null)
                    {
                        model.MarkAsNoLongerNeeded();
                    }
                }
                catch (Exception)
                {
                    // Best effort.
                }
            }
            if (vehicle == null)
            {
                return null;
            }
            try
            {
                if (!vehicle.Exists())
                {
                    return null;
                }
            }
            catch (Exception)
            {
                return null;
            }
            // Restore the saved properties (best effort, each guarded).
            try
            {
                vehicle.Position = record.SlotPosition;
            }
            catch (Exception)
            {
                // Best effort; CreateVehicle already placed it.
            }
            try
            {
                vehicle.Heading = record.Heading;
            }
            catch (Exception)
            {
                // Best effort; CreateVehicle already set it.
            }
            try
            {
                vehicle.Velocity = Vector3.Zero;
            }
            catch (Exception)
            {
                // Best effort.
            }
            if (record.PrimaryColour >= 0 && record.SecondaryColour >= 0)
            {
                try
                {
                    Function.Call(Hash.SET_VEHICLE_COLOURS, vehicle.Handle,
                        record.PrimaryColour, record.SecondaryColour);
                }
                catch (Exception ex)
                {
                    LogOnce("respawn-colours", "SpawnParking: SET_VEHICLE_COLOURS failed: " + ex.Message);
                }
            }
            if (!string.IsNullOrEmpty(record.NumberPlate))
            {
                try
                {
                    Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT, vehicle.Handle, record.NumberPlate);
                }
                catch (Exception ex)
                {
                    LogOnce("respawn-plate", "SpawnParking: SET_VEHICLE_NUMBER_PLATE_TEXT failed: " + ex.Message);
                }
            }
            // v4.2: the old handle is dead — unregister it so a stale
            // entry cannot protect an unrelated vehicle later — and
            // protect the new car the same way the parking pass does
            // (mission-entity flag + protected registry).
            try
            {
                if (record.Vehicle != null)
                {
                    MissionGateV3.UnprotectVehicle(record.Vehicle.Handle);
                }
            }
            catch (Exception)
            {
                // Best effort.
            }
            ProtectParkedCar(vehicle);
            return vehicle;
        }

        /// <summary>
        /// GET_VEHICLE_COLOURS via two OutputArguments. SHVDN3.188 has
        /// no Vehicle.PrimaryColor/SecondaryColor properties, so the
        /// native is the only route. Returns false on any failure
        /// (the caller keeps the -1 sentinel and skips colours on
        /// respawn). Never throws.
        /// </summary>
        private bool TryReadVehicleColours(Vehicle vehicle, out int primaryColour, out int secondaryColour)
        {
            primaryColour = -1;
            secondaryColour = -1;
            OutputArgument outPrimary = null;
            OutputArgument outSecondary = null;
            try
            {
                outPrimary = new OutputArgument();
                outSecondary = new OutputArgument();
                Function.Call(Hash.GET_VEHICLE_COLOURS, vehicle.Handle, outPrimary, outSecondary);
                primaryColour = outPrimary.GetResult<int>();
                secondaryColour = outSecondary.GetResult<int>();
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("read-colours", "SpawnParking: GET_VEHICLE_COLOURS failed: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (outPrimary != null) outPrimary.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outSecondary != null) outSecondary.Dispose(); } catch (Exception) { /* ignore */ }
            }
        }

        /// <summary>
        /// GET_VEHICLE_NUMBER_PLATE_TEXT (SHVDN3.188 has no
        /// Vehicle.NumberPlate property). Returns false on any failure
        /// or an empty plate. Never throws.
        /// </summary>
        private bool TryReadNumberPlate(Vehicle vehicle, out string plate)
        {
            plate = null;
            try
            {
                string text = Function.Call<string>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT, vehicle.Handle);
                if (string.IsNullOrEmpty(text))
                {
                    return false;
                }
                plate = text;
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("read-plate", "SpawnParking: GET_VEHICLE_NUMBER_PLATE_TEXT failed: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Slot math
        // ------------------------------------------------------------------

        /// <summary>
        /// Street slot for a parking slot index: start at the road
        /// node, walk (slot * 7 m) along the road in the
        /// road-heading direction so each player's car sits a few
        /// metres apart, then step 2.5 m to the right-hand curb so
        /// the car sits parked at the roadside rather than in the
        /// lane. The car faces along the road (heading =
        /// roadHeading).
        ///
        /// Heading convention (verified against the forward-vector
        /// formula used by in-game scripts: forward =
        /// (-sin h, cos h)): forward is (-sin h, cos h, 0) and the
        /// right-hand side is (cos h, sin h, 0). At h = 0 (facing
        /// north / +Y) right is +X (east) — correct.
        /// v4.3: the lateral direction is TOWARD THE HOUSE, not a
        /// fixed "right" — the road node's heading decides which way
        /// "right" points, and in Dec 3 test 3 it pointed away from
        /// the house, so the 2.5 m offset put the cars mid-road.
        /// houseSidePos is the player's position (the player spawns
        /// at the house, so the house is on the player's side of the
        /// road); the lateral vector is flipped when it points away
        /// from the player. Combined with CurbOffsetM = 4.5 m, the
        /// car lands at the curb in front of the house.
        /// </summary>
        private static Vector3 ComputeSlotPosition(Vector3 roadPos, float roadHeadingDeg, int slot, Vector3 houseSidePos)
        {
            float rad = roadHeadingDeg * (float)Math.PI / 180f;
            float sin = (float)Math.Sin(rad);
            float cos = (float)Math.Cos(rad);
            Vector3 forward = new Vector3(-sin, cos, 0f);
            Vector3 right = new Vector3(cos, sin, 0f);
            Vector3 toHouse = houseSidePos - roadPos;
            toHouse.Z = 0f;
            Vector3 lateral = right;
            if (toHouse.LengthSquared() > 0.01f && Vector3.Dot(toHouse, right) < 0f)
            {
                lateral = -right; // "right" points away from the house — flip it
            }
            Vector3 slotPos = roadPos + forward * (slot * SlotSpacingM) + lateral * CurbOffsetM;
            slotPos.Z = roadPos.Z; // node Z is the road surface
            return slotPos;
        }

        // ------------------------------------------------------------------
        // Street derivation — road position + heading from the player's
        // actual position. Three attempts, best first.
        // ------------------------------------------------------------------

        private bool TryGetStreet(Vector3 playerPos, out Vector3 roadPos, out float roadHeading)
        {
            roadPos = Vector3.Zero;
            roadHeading = 0f;

            // 1) Typed SHVDN wrapper (preferred — no raw native).
            //    PathFind.GetNthClosestVehicleNodePositionWithHeading
            //    with nthClosest = 0 IS the closest vehicle node,
            //    with its heading and lane count.
            try
            {
                Vector3 nodePos;
                float heading;
                int numLanes;
                if (PathFind.GetNthClosestVehicleNodePositionWithHeading(
                        playerPos, 0, out nodePos, out heading, out numLanes,
                        GetClosestVehicleNodeFlags.None, NodeZMeasureMult, NodeZTolerance)
                    && nodePos != Vector3.Zero)
                {
                    roadPos = nodePos;
                    roadHeading = heading;
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogOnce("pathfind-wrapper", "SpawnParking: PathFind wrapper failed, trying raw native: " + ex.Message);
            }

            // 2) Raw native GET_CLOSEST_VEHICLE_NODE_WITH_HEADING.
            if (TryGetStreetFromNode(playerPos, out roadPos, out roadHeading))
            {
                return true;
            }

            // 3) Last resort: GET_CLOSEST_ROAD. Gives a road segment
            //    (two end nodes) but no heading — the heading is
            //    derived from the segment direction.
            return TryGetStreetFromRoad(playerPos, out roadPos, out roadHeading);
        }

        /// <summary>
        /// Raw GET_CLOSEST_VEHICLE_NODE_WITH_HEADING.
        ///
        /// VERIFIED signature (native DB, hash 0xFF8A198D — present
        /// in the SHVDN3 Hash enum in libs/ScriptHookVDotNet3.dll,
        /// 3.7.0.188):
        ///   BOOL GET_CLOSEST_VEHICLE_NODE_WITH_HEADING(
        ///       float x, float y, float z,
        ///       Vector3* outPosition, float* outHeading,
        ///       int nodeType, float zMeasureMult, float zTolerance)
        /// Inputs in Lua / FiveM form are (x, y, z, nodeType,
        /// zMeasureMult, zTolerance) with outPosition/outHeading as
        /// returns; the C argument order above (outs after x/y/z)
        /// matches the native DB listing and SHVDN's own
        /// PathFind.GetClosestVehicleNodePosition implementation
        /// shape. nodeType 1 = any dry path, zMeasureMult 3.0,
        /// zTolerance 0 are the standard values.
        ///
        /// Called through OutputArgument, the same pattern RAGECOOP
        /// uses for out-params (RageCoop.Client/Util/PedExtensions
        /// .cs: WorldToScreenRel).
        /// </summary>
        private bool TryGetStreetFromNode(Vector3 playerPos, out Vector3 roadPos, out float roadHeading)
        {
            roadPos = Vector3.Zero;
            roadHeading = 0f;
            OutputArgument outPos = null;
            OutputArgument outHeading = null;
            try
            {
                outPos = new OutputArgument();
                outHeading = new OutputArgument();
                bool found = Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING,
                    playerPos.X, playerPos.Y, playerPos.Z,
                    outPos, outHeading,
                    NodeTypeAnyRoad, NodeZMeasureMult, NodeZTolerance);
                if (!found)
                {
                    return false;
                }
                Vector3 nodePos = outPos.GetResult<Vector3>();
                if (nodePos == Vector3.Zero)
                {
                    return false;
                }
                roadPos = nodePos;
                roadHeading = outHeading.GetResult<float>();
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("node-native", "SpawnParking: GET_CLOSEST_VEHICLE_NODE_WITH_HEADING failed: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (outPos != null) outPos.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outHeading != null) outHeading.Dispose(); } catch (Exception) { /* ignore */ }
            }
        }

        /// <summary>
        /// Last resort: GET_CLOSEST_ROAD.
        ///
        /// VERIFIED signature (native DB, hash 0x132F52BBA570FE92
        /// — present in the SHVDN3 Hash enum, 3.7.0.188; two
        /// independent listings agree on the argument order,
        /// PyloaderV native docs and the cfx-client Rust bindings):
        ///   BOOL GET_CLOSEST_ROAD(
        ///       float x, float y, float z,
        ///       float p3, int p4,
        ///       Vector3* p5, Vector3* p6,
        ///       int* p7, int* p8, float* p9, BOOL p10)
        /// p3 = 1.0 and p10 = false are the values used by every
        /// in-game script / Lua example; p4 is a minimum-lane
        /// count (0 = no minimum). Returns the road segment's two
        /// end nodes (p5, p6), lane counts (p7, p8) and width (p9).
        /// There is NO heading output, so the heading is derived
        /// from the segment direction p5 -&gt; p6 and the road
        /// position is the segment midpoint. If the segment is
        /// degenerate (&lt; 0.5 m) the heading is undefined and
        /// this returns false.
        /// </summary>
        private bool TryGetStreetFromRoad(Vector3 playerPos, out Vector3 roadPos, out float roadHeading)
        {
            roadPos = Vector3.Zero;
            roadHeading = 0f;
            OutputArgument outNodeA = null;
            OutputArgument outNodeB = null;
            OutputArgument outLanesA = null;
            OutputArgument outLanesB = null;
            OutputArgument outWidth = null;
            try
            {
                outNodeA = new OutputArgument();
                outNodeB = new OutputArgument();
                outLanesA = new OutputArgument();
                outLanesB = new OutputArgument();
                outWidth = new OutputArgument();
                bool found = Function.Call<bool>(Hash.GET_CLOSEST_ROAD,
                    playerPos.X, playerPos.Y, playerPos.Z,
                    1.0f, 0,
                    outNodeA, outNodeB,
                    outLanesA, outLanesB, outWidth, false);
                if (!found)
                {
                    return false;
                }
                Vector3 nodeA = outNodeA.GetResult<Vector3>();
                Vector3 nodeB = outNodeB.GetResult<Vector3>();
                if (nodeA == Vector3.Zero || nodeB == Vector3.Zero)
                {
                    return false;
                }
                Vector3 segment = nodeB - nodeA;
                segment.Z = 0f;
                if (segment.Length() < 0.5f)
                {
                    return false; // degenerate segment, no heading
                }
                // GTA heading from a 2D direction (dx, dy):
                // forward = (-sin h, cos h), so h = atan2(-dx, dy).
                float heading = (float)(Math.Atan2(-segment.X, segment.Y) * 180.0 / Math.PI);
                if (heading < 0f)
                {
                    heading += 360f;
                }
                roadPos = (nodeA + nodeB) * 0.5f;
                roadHeading = heading;
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("road-native", "SpawnParking: GET_CLOSEST_ROAD failed: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (outNodeA != null) outNodeA.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outNodeB != null) outNodeB.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outLanesA != null) outLanesA.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outLanesB != null) outLanesB.Dispose(); } catch (Exception) { /* ignore */ }
                try { if (outWidth != null) outWidth.Dispose(); } catch (Exception) { /* ignore */ }
            }
        }

        // ------------------------------------------------------------------
        // Logging (same LogOnce shape as MissionSyncClient)
        // ------------------------------------------------------------------

        /// <summary>
        /// v4.2: stop the despawn at the source. Mark the parked car a
        /// mission entity (SET_ENTITY_AS_MISSION_ENTITY, the same
        /// (handle, true, true) form main.c uses) so the game's ambient
        /// cleanup will not remove it, and register its handle as
        /// protected so MissionGateV3 / EntityPool / WorldThread never
        /// shadow or delete the player's own car. Best effort; never
        /// throws. The flag does NOT change the vehicle's
        /// PopulationType, so a car already picked up by the pool
        /// keeps syncing normally.
        /// </summary>
        private void ProtectParkedCar(Vehicle vehicle)
        {
            try
            {
                Function.Call(Hash.SET_ENTITY_AS_MISSION_ENTITY, vehicle.Handle, true, true);
                MissionGateV3.ProtectVehicle(vehicle.Handle);
                Log("SpawnParking: parked car marked as a mission entity + protected (handle " + vehicle.Handle + ").");
            }
            catch (Exception ex)
            {
                LogOnce("protect", "SpawnParking: could not protect parked car: " + ex.Message);
            }
        }

        /// <summary>
        /// Wrap-safe Game.GameTime elapsed (same semantics as
        /// ParallelMissionClient.ElapsedMs: a negative difference means
        /// the ~24-day wrap, treated as "a very long time").
        /// </summary>
        private static int ElapsedMs(int now, int since)
        {
            int elapsed = now - since;
            if (elapsed < 0)
            {
                return int.MaxValue;
            }
            return elapsed;
        }

        private void Log(string message)
        {
            try
            {
                if (_log != null)
                {
                    _log(message);
                }
            }
            catch (Exception)
            {
                // Logging must never throw.
            }
        }

        private void LogOnce(string key, string message)
        {
            try
            {
                lock (_loggedOnce)
                {
                    if (_loggedOnce.Count > 200 || !_loggedOnce.Add(key))
                    {
                        return;
                    }
                }
            }
            catch (Exception)
            {
                return;
            }
            Log(message);
        }
    }
}

// --------------------------------------------------------------------------
// TODO — Windows build / live-test checklist (nothing below is code).
//
// 1. BUILD: a teammate adds Client/SpawnParking.cs to
//    Client/StorySync.Client.csproj and wires the class into
//    MissionSyncClient (construct with Logger?.Info, call SetSlot
//    when the server assigns a slot, call Tick() in OnTick).
//    This file was NOT compiled on this Linux VM (no dotnet, client
//    is net48/Windows-only) — the first Windows build must confirm
//    it compiles against ScriptHookVDotNet3.dll 3.7.0.188. The
//    riskiest compile points, in order:
//      a. PathFind.GetNthClosestVehicleNodePositionWithHeading —
//         verified present by name in the bundled 3.7.0.188 DLL
//         and documented in the SHVDN3 API docs, but the exact
//         overload/parameter order has not been compiled against.
//      b. OutputArgument.Dispose() — OutputArgument implements
//         IDisposable in SHVDN3; if the .188 build's Dispose
//         differs, drop the Dispose calls (the finalizers cover
//         it) rather than failing the build.
//      c. Vehicle.GetPedOnSeat(VehicleSeat.Driver) — standard
//         SHVDN API, used here only as a guard; if it does not
//         exist in .188, delete that block (the pass still works).
// 2. SLOT ASSIGNMENT: the server side of slot assignment is NOT
//    part of this file — SetSlot() defaults to 0 (host). Until the
//    server assigns distinct slots, every player parks in slot 0
//    (same spot). Verify two players get different slots.
// 3. ASSUMPTION CHECK (nearest vehicle = personal vehicle): at
//    each protagonist's house, stand at the spawn point and
//    confirm World.GetClosestVehicle(25 m) returns the
//    protagonist's own car and nothing else is nearer (e.g. a
//    street-parked NPC car or the other protagonist's car).
//    If the nearest vehicle is wrong, the pass will park the wrong
//    car — report which vehicle it grabbed (model + position).
// 4. STREET CHECK: confirm the derived slot actually lands on the
//    street in front of each house (Franklin, Michael, Trevor):
//    log the road node position/heading and the final slot
//    position, and eyeball in-game that the car is parked at the
//    roadside, facing along the road, not inside a wall, on a
//    sidewalk, or in the middle of the lane. Note the curb offset
//    (2.5 m right) and slot spacing (7 m) that look right, and
//    whether the node heading matches the road direction (a
//    reversed heading parks the car facing oncoming traffic).
// 5. FALLBACK CHECK: the raw GET_CLOSEST_VEHICLE_NODE_WITH_HEADING
//    and GET_CLOSEST_ROAD paths only run if the typed PathFind
//    wrapper fails. To exercise them, temporarily force the
//    wrapper to fail (or test on a build where it is absent) and
//    confirm the car still parks; log which of the three attempts
//    succeeded.
// 6. HARDCODED-SLOT FALLBACK (last resort, deliberately NOT
//    implemented): if the derived approach fails at some house
//    (e.g. no vehicle node near the spawn), the fallback is a
//    per-protagonist table of (street position + heading). NO
//    coordinates were included because none could be verified
//    from a trustworthy source on this VM — do NOT guess them.
//    To fill the table, a Windows test must capture, per
//    protagonist (Franklin / Michael / Trevor), standing on the
//    street in front of the house where a parked car should go:
//    the exact Vector3 street position and the road heading in
//    degrees (Game.Player.Character.Position + .Heading while
//    facing along the road). Until that data exists, the fallback
//    is: leave the car where it is and log it.
// --------------------------------------------------------------------------
