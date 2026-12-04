using GTA;
using GTA.Math;
using GTA.Native;
using Lidgren.Network;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace RageCoop.Client
{
    internal class EntityPool
    {
        public static object PedsLock = new object();
#if BENCHMARK
        private static Stopwatch PerfCounter=new Stopwatch();
        private static Stopwatch PerfCounter2=Stopwatch.StartNew();
#endif
        #region ACTIVE INSTANCES

        public static Dictionary<int, SyncedPed> PedsByID = new Dictionary<int, SyncedPed>();
        public static Dictionary<int, SyncedPed> PedsByHandle = new Dictionary<int, SyncedPed>();


        public static Dictionary<int, SyncedVehicle> VehiclesByID = new Dictionary<int, SyncedVehicle>();
        public static Dictionary<int, SyncedVehicle> VehiclesByHandle = new Dictionary<int, SyncedVehicle>();

        public static Dictionary<int, SyncedProjectile> ProjectilesByID = new Dictionary<int, SyncedProjectile>();
        public static Dictionary<int, SyncedProjectile> ProjectilesByHandle = new Dictionary<int, SyncedProjectile>();

        public static Dictionary<int, SyncedProp> ServerProps = new Dictionary<int, SyncedProp>();
        public static Dictionary<int, Blip> ServerBlips = new Dictionary<int, Blip>();

        #endregion

        #region LOCKS

        public static object VehiclesLock = new object();
        public static object ProjectilesLock = new object();
        public static object PropsLock = new object();
        public static object BlipsLock = new object();

        #endregion

        #region STORYSYNC V2/V3 — HOST-ONLY MISSION ENTITIES / SHARED-MISSION SHADOWING

        // HONEST LIMIT — read before changing this region:
        // Nothing in a script mod can stop the game's own mission script from
        // starting locally on a non-host's machine. If a non-host walks into a
        // mission trigger while a host holds the lock, their game starts the
        // mission anyway.
        //
        // v2 enforcement was cleanup: mission entities on a non-host were
        // never synced to anyone and were deleted locally.
        //
        // v3 (MissionGateV3) splits that into two modes. ROGUE local mission
        // (no shared mission active, local mission running, not the host):
        // v2 behaviour — never sync + delete locally, after the 7.5 s
        // post-mission grace period. SHARED mission (non-host): NEVER delete
        // — local duplicates of host-owned entities are shadowed (hidden
        // locally, kept alive, never synced) and re-evaluated on a ~0.5 s
        // sweep; unmatched locals stay visible and unsynced. The HOST is
        // never gated: its mission entities sync normally.
        // Ambient/proximity spawning is NOT touched by any of this: every
        // player keeps spawning ambient entities around themselves.
        //
        // MissionGate / MissionGateV3 are written by the StorySync client
        // (MissionGateV3.UpdateFromClient mirrors the split flags).
        // EntityPool only reads them.

        // Set once the IS_ENTITY_A_MISSION_ENTITY native has failed, so the
        // failure is logged once instead of spamming the log every tick.
        private static bool _missionEntityCheckFailedLogged;

        /// <summary>
        /// Returns true if the entity with this handle is a mission entity
        /// (native IS_ENTITY_A_MISSION_ENTITY).
        /// The pickup filters call this directly (v3: the v2 MissionActive
        /// pre-gate is gone — one native call per newly-seen entity); the
        /// already-synced cleanup sites pre-gate on the v3 flags first.
        /// If the native call itself fails, logs once and returns false
        /// (fail open — never delete something that cannot be identified).
        /// </summary>
        private static bool IsMissionEntity(int handle)
        {
            try
            {
                return Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, handle);
            }
            catch (Exception ex)
            {
                if (!_missionEntityCheckFailedLogged)
                {
                    _missionEntityCheckFailedLogged = true;
                    Main.Logger?.Warning($"[StorySync] IS_ENTITY_A_MISSION_ENTITY check failed ({ex.GetType().Name}); treating entities as non-mission (fail open).");
                }
                return false;
            }
        }

        /// <summary>
        /// StorySync v3: is this client the mission host by either gate flag?
        /// The v2 flag (MissionGate.IsMissionHost) is wired by MissionSyncClient
        /// today; the v3 flag (MissionGateV3.IsMissionHost) is set by the same
        /// _amMissionHost source once the §3c wiring lands. Either true means
        /// host — and the host is never gated (design §6: "the host is never
        /// gated"). The OR keeps host sync working even if the v3 wiring is
        /// applied after this file.
        /// </summary>
        private static bool IsMissionHostByEitherGate
        {
            get { return MissionGate.IsMissionHost || MissionGateV3.IsMissionHost; }
        }

        /// <summary>
        /// StorySync v3 helper — build host-owned remote snapshots for the
        /// shadow matcher (patch note §2b). This is the only place that can
        /// read the internal fields — SyncedEntity.Model / .Position /
        /// .Heading / .Quaternion are internal to this assembly.
        ///
        /// Model-known test (settled against Receive.cs, NOT guessed):
        /// SyncedEntity.Model (SyncedEntity.cs:88) is an internal auto-property
        /// with no initializer, so it is null until assigned. The ONLY
        /// assignment in the client is in Receive.PedSync / Receive.VehicleSync
        /// (Receive.cs:349 / :389), inside the IsFullSync branch, together with
        /// LastFullSynced = Main.Ticked. So Model == null is exactly "no full
        /// sync yet" — a direct null test, no LastFullSynced == 0 proxy (that
        /// proxy would misread a first full sync landing on tick 0, when
        /// LastFullSynced is set to Main.Ticked == 0 while Model is non-null).
        /// A null model means "defer, don't decide" (MissionGateV3.TryMatch).
        /// </summary>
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
                        ModelHash = c.Model == null ? (int?)null : c.Model.Hash,
                        Position = c.Position,
                        Heading = c.Heading,
                        IsPed = true,
                        IsPlayer = false
                    });
                }
            }
            else
            {
                foreach (SyncedVehicle v in VehiclesByID.Values.ToArray())
                {
                    if (v.OwnerID != hostId) continue;
                    list.Add(new MissionGateV3.RemoteSnapshot
                    {
                        Id = v.ID,
                        ModelHash = v.Model == null ? (int?)null : v.Model.Hash,
                        Position = v.Position,
                        Heading = HeadingFromQuaternion(v.Quaternion),
                        IsPed = false,
                        IsPlayer = false
                    });
                }
            }
            return list;
        }

        /// <summary>
        /// StorySync v3: heading (degrees, GTA convention) for a synced
        /// vehicle, derived from its synced quaternion.
        ///
        /// Settled against the real code — the patch note's premise is wrong:
        /// SyncedVehicle.Update() NEVER turns the synced rotation into a
        /// heading float. It applies the Quaternion directly to the local
        /// vehicle (SyncedVehicle.cs:276, :287, :337) and the only
        /// rotation-to-degrees code in the file is GetCalibrationRotation()
        /// (:295-296), which yields euler angles for a rotation-velocity
        /// calibration, not a heading. The vehicle packet carries a Quaternion
        /// only (Send.cs:128, Receive.cs:375) and SyncedVehicle has no Heading
        /// field, so no existing heading derivation could be copied.
        ///
        /// Derivation used instead, from in-repo primitives only: the synced
        /// forward vector is Quaternion * Vector3.RelativeFront (the same
        /// rotation application GetCalibrationRotation uses at :295).
        /// GTA heading is 0 = +Y (north), 90 = +X (east), increasing
        /// clockwise, so heading = atan2(fwd.X, fwd.Y) in degrees, normalised
        /// to [0, 360). NEEDS-WINDOWS-TEST: a convention error here can only
        /// ever yield NoMatch (visible, unsynced — never a wrong delete), but
        /// it would silently disable vehicle matching, so verify a vehicle
        /// match on Windows.
        /// </summary>
        private static float HeadingFromQuaternion(Quaternion q)
        {
            Vector3 fwd = q * Vector3.RelativeFront;
            if (fwd.Length() < 0.001f) { return 0f; }
            float heading = (float)(Math.Atan2(fwd.X, fwd.Y) * (180.0 / Math.PI));
            if (heading < 0f) { heading += 360f; }
            return heading;
        }

        #endregion
        public static void Cleanup(bool keepPlayer = true, bool keepMine = true)
        {
            foreach (var ped in PedsByID.Values.ToArray())
            {
                if ((keepPlayer && (ped.ID == Main.LocalPlayerID)) || (keepMine && (ped.OwnerID == Main.LocalPlayerID))) { continue; }
                RemovePed(ped.ID);
            }
            PedsByID.Clear();
            PedsByHandle.Clear();

            foreach (int id in VehiclesByID.Keys.ToArray())
            {
                if (keepMine && (VehiclesByID[id].OwnerID == Main.LocalPlayerID)) { continue; }
                RemoveVehicle(id);
            }
            VehiclesByID.Clear();
            VehiclesByHandle.Clear();

            foreach (var p in ProjectilesByID.Values)
            {
                if (p.Shooter.ID != Main.LocalPlayerID && p.MainProjectile != null && p.MainProjectile.Exists())
                {
                    p.MainProjectile.Delete();
                }
            }
            ProjectilesByID.Clear();
            ProjectilesByHandle.Clear();

            foreach (var p in ServerProps.Values)
            {
                p?.MainProp?.Delete();
            }
            ServerProps.Clear();

            foreach (var b in ServerBlips.Values)
            {
                if (b.Exists())
                {
                    b.Delete();
                }
            }
            ServerBlips.Clear();
        }

        #region PEDS
        public static SyncedPed GetPedByID(int id) => PedsByID.TryGetValue(id, out var p) ? p : null;
        public static SyncedPed GetPedByHandle(int handle) => PedsByHandle.TryGetValue(handle, out var p) ? p : null;
        public static List<int> GetPedIDs() => new List<int>(PedsByID.Keys);
        public static bool AddPlayer()
        {
            Ped p = Game.Player.Character;
            // var clipset=p.Gender==Gender.Male? "MOVE_M@TOUGH_GUY@" : "MOVE_F@TOUGH_GUY@";
            // Function.Call(Hash.SET_PED_MOVEMENT_CLIPSET,p,clipset,1f);
            SyncedPed player = GetPedByID(Main.LocalPlayerID);
            if (player == null)
            {
                Main.Logger.Debug($"Creating SyncEntity for player, handle:{p.Handle}");
                SyncedPed c = new SyncedPed(p);
                // If LocalPlayerID was pre-assigned during handshake, reuse it so our ped ID
                // matches what the server already registered us under.
                if (Main.LocalPlayerID != 0)
                    c.ID = Main.LocalPlayerID;
                Main.LocalPlayerID = c.OwnerID = c.ID;
                Add(c);
                Main.Logger.Debug($"Local player ID is:{c.ID}");
                PlayerList.SetPlayer(c.ID, Main.Settings.Username);
                return true;
            }

            if (player.MainPed != p)
            {
                // Player model changed
                player.MainPed = p;

                // Remove it from Handle_Characters
                var pairs = PedsByHandle.Where(x => x.Value == player);
                if (pairs.Any())
                {
                    var pair = pairs.First();

                    // Re-add
                    PedsByHandle.Remove(pair.Key);
                    if (PedsByHandle.ContainsKey(p.Handle))
                    {
                        RemovePed(PedsByHandle[p.Handle].ID);
                    }
                    PedsByHandle.Add(p.Handle, player);
                }
            }
            return false;
        }
        public static void Add(SyncedPed c)
        {
            if (PedsByID.ContainsKey(c.ID))
            {
                PedsByID[c.ID] = c;
            }
            else
            {
                PedsByID.Add(c.ID, c);
            }
            if (c.MainPed == null) { return; }
            if (PedsByHandle.ContainsKey(c.MainPed.Handle))
            {
                PedsByHandle[c.MainPed.Handle] = c;
            }
            else
            {
                PedsByHandle.Add(c.MainPed.Handle, c);
            }
            if (c.IsLocal)
            {
                API.Events.InvokePedSpawned(c);
            }
        }
        public static void RemovePed(int id, string reason = "Cleanup")
        {
            if (PedsByID.ContainsKey(id))
            {
                SyncedPed c = PedsByID[id];
                var p = c.MainPed;
                if (p != null)
                {
                    if (PedsByHandle.ContainsKey(p.Handle))
                    {
                        PedsByHandle.Remove(p.Handle);
                    }
                    // Main.Logger.Debug($"Removing ped {c.ID}. Reason:{reason}");
                    p.AttachedBlip?.Delete();
                    p.Kill();
                    p.Model.MarkAsNoLongerNeeded();
                    p.MarkAsNoLongerNeeded();
                    p.Delete();
                }
                c.PedBlip?.Delete();
                c.ParachuteProp?.Delete();
                PedsByID.Remove(id);
                if (c.IsLocal)
                {
                    API.Events.InvokePedDeleted(c);
                }
            }
        }
        #endregion

        #region VEHICLES
        public static SyncedVehicle GetVehicleByID(int id) => VehiclesByID.TryGetValue(id, out var v) ? v : null;
        public static SyncedVehicle GetVehicleByHandle(int handle) => VehiclesByHandle.TryGetValue(handle, out var v) ? v : null;
        public static List<int> GetVehicleIDs() => new List<int>(VehiclesByID.Keys);
        public static void Add(SyncedVehicle v)
        {
            if (VehiclesByID.ContainsKey(v.ID))
            {
                VehiclesByID[v.ID] = v;
            }
            else
            {
                VehiclesByID.Add(v.ID, v);
            }
            if (v.MainVehicle == null) { return; }
            if (VehiclesByHandle.ContainsKey(v.MainVehicle.Handle))
            {
                VehiclesByHandle[v.MainVehicle.Handle] = v;
            }
            else
            {
                VehiclesByHandle.Add(v.MainVehicle.Handle, v);
            }
            if (v.IsLocal)
            {
                API.Events.InvokeVehicleSpawned(v);
            }
        }
        public static void RemoveVehicle(int id, string reason = "Cleanup")
        {
            if (VehiclesByID.ContainsKey(id))
            {
                SyncedVehicle v = VehiclesByID[id];
                var veh = v.MainVehicle;
                if (veh != null)
                {
                    if (VehiclesByHandle.ContainsKey(veh.Handle))
                    {
                        VehiclesByHandle.Remove(veh.Handle);
                    }
                    // Main.Logger.Debug($"Removing vehicle {v.ID}. Reason:{reason}");
                    veh.AttachedBlip?.Delete();
                    veh.Model.MarkAsNoLongerNeeded();
                    veh.MarkAsNoLongerNeeded();
                    veh.Delete();
                }
                VehiclesByID.Remove(id);
                if (v.IsLocal) { API.Events.InvokeVehicleDeleted(v); }
            }
        }

        #endregion

        #region PROJECTILES
        public static SyncedProjectile GetProjectileByID(int id)
        {
            return ProjectilesByID.TryGetValue(id, out var p) ? p : null;
        }
        public static void Add(SyncedProjectile p)
        {
            if (!p.IsValid) { return; }
            if (p.WeaponHash == (WeaponHash)VehicleWeaponHash.Tank)
            {
                Networking.SendBullet(p.Position, p.Position + p.Velocity, (uint)VehicleWeaponHash.Tank, ((SyncedVehicle)p.Shooter).MainVehicle.Driver.GetSyncEntity().ID);
            }
            if (ProjectilesByID.ContainsKey(p.ID))
            {
                ProjectilesByID[p.ID] = p;
            }
            else
            {
                ProjectilesByID.Add(p.ID, p);
            }
            if (p.MainProjectile == null) { return; }
            if (ProjectilesByHandle.ContainsKey(p.MainProjectile.Handle))
            {
                ProjectilesByHandle[p.MainProjectile.Handle] = p;
            }
            else
            {
                ProjectilesByHandle.Add(p.MainProjectile.Handle, p);
            }
        }
        public static void RemoveProjectile(int id, string reason)
        {
            if (ProjectilesByID.ContainsKey(id))
            {
                SyncedProjectile sp = ProjectilesByID[id];
                var p = sp.MainProjectile;
                if (p != null)
                {
                    if (ProjectilesByHandle.ContainsKey(p.Handle))
                    {
                        ProjectilesByHandle.Remove(p.Handle);
                    }
                    //Main.Logger.Debug($"Removing projectile {sp.ID}. Reason:{reason}");
                    if (sp.Exploded) p.Explode();
                }
                ProjectilesByID.Remove(id);
            }
        }

        public static bool PedExists(int id) => PedsByID.ContainsKey(id);
        public static bool VehicleExists(int id) => VehiclesByID.ContainsKey(id);
        public static bool ProjectileExists(int id) => ProjectilesByID.ContainsKey(id);
        #endregion
        private static int vehStateIndex;
        private static int pedStateIndex;
        private static int vehStatesPerFrame;
        private static int pedStatesPerFrame;
        private static int i;
        public static Ped[] allPeds = new Ped[0];
        public static Vehicle[] allVehicles = new Vehicle[0];
        public static Projectile[] allProjectiles = new Projectile[0];

        public static void DoSync()
        {
            UpdateTargets();
#if BENCHMARK
            PerfCounter.Restart();
            Debug.TimeStamps[TimeStamp.CheckProjectiles]=PerfCounter.ElapsedTicks;
#endif
            allPeds = World.GetAllPeds();
            allVehicles = World.GetAllVehicles();
            ShvdnWorkarounds.CheckProjectilePool();
            try { allProjectiles = World.GetAllProjectiles(); }
            catch (Exception) { allProjectiles = new Projectile[0]; }
            vehStatesPerFrame = allVehicles.Length * 2 / (int)Game.FPS + 1;
            pedStatesPerFrame = allPeds.Length * 2 / (int)Game.FPS + 1;
#if BENCHMARK

            Debug.TimeStamps[TimeStamp.GetAllEntities]=PerfCounter.ElapsedTicks;
#endif

            lock (ProjectilesLock)
            {

                foreach (Projectile p in allProjectiles)
                {
                    if (!ProjectilesByHandle.ContainsKey(p.Handle))
                    {
                        Add(new SyncedProjectile(p));
                    }
                }

                foreach (SyncedProjectile p in ProjectilesByID.Values.ToArray())
                {
                    // Outgoing sync
                    if (p.IsLocal)
                    {
                        if (p.MainProjectile.AttachedEntity == null)
                        {
                            // Prevent projectiles from exploding next to vehicle
                            if (p.WeaponHash == (WeaponHash)VehicleWeaponHash.Tank || (p.MainProjectile.OwnerEntity?.EntityType == EntityType.Vehicle && p.MainProjectile.Position.DistanceTo(p.Origin) < 2))
                            {
                                continue;
                            }
                            Networking.SendProjectile(p);
                        }
                    }
                    else // Incoming sync
                    {
                        if (p.Exploded || p.IsOutOfSync)
                        {
                            RemoveProjectile(p.ID, "OutOfSync | Exploded");
                        }
                        else
                        {
                            p.Update();
                        }
                    }
                }
            }

            i = -1;

            lock (PedsLock)
            {
                AddPlayer();
                var mainCharacters = new List<PedHash> { PedHash.Michael, PedHash.Franklin, PedHash.Franklin02, PedHash.Trevor };

                foreach (Ped p in allPeds)
                {
                    if (!PedsByHandle.ContainsKey(p.Handle) && p != Game.Player.Character && !mainCharacters.Contains((PedHash)p.Model.Hash))
                    {
                        // StorySync v3: mission peds are never synced by a non-host.
                        // Shared mode — match-and-shadow, never delete. Rogue mode —
                        // v2 behaviour: never sync + delete (after the grace period).
                        // The host is never gated (design §6): its mission peds fall
                        // through to Add() and sync normally. Ambient peds are
                        // untouched. The player character and main-character models
                        // are already excluded by the check above.
                        // NOTE (deviation from the patch note's §2b snippet, which
                        // omits the host guard): without !IsMissionHost here, the
                        // host's own mission peds would hit the trailing `continue`
                        // and never sync — the ghost-mode host would be invisible.
                        // v4: parallel mode — an offset-model vehicle is NOT
                        // shadowed and NOT deleted here: the whole v3 block is
                        // skipped and the entity falls through to Add() below,
                        // syncing normally after the offset enforcer moves it
                        // (ParallelMissionClient.EnforceOffsets). Peds are never
                        // in the offset set, so this changes nothing for them;
                        // the guard is written identically at both pickup sites
                        // for symmetry. MissionGateV3.TryShadowAtPickup carries
                        // the same guard as defense-in-depth.
                        if (!IsMissionHostByEitherGate && IsMissionEntity(p.Handle)
                            && !MissionGateV3.IsParallelOffsetModel(p.Model.Hash))
                        {
                            if (MissionGateV3.SharedMissionActive && !MissionGateV3.IsMissionHost)
                            {
                                var local = new MissionGateV3.LocalCandidate
                                {
                                    Handle = p.Handle,
                                    ModelHash = p.Model.Hash,
                                    Position = p.Position,
                                    Heading = p.Heading,
                                    IsPed = true
                                };
                                var remotes = BuildHostRemoteSnapshots(isPed: true);
                                MissionGateV3.TryShadowAtPickup(local, p, remotes);
                                continue; // never sync a mission entity as a non-host
                            }
                            if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
                            {
                                try
                                {
                                    p.Delete();
                                }
                                catch (Exception)
                                {
                                    // Delete failed: still do not sync this mission ped.
                                    // The pickup loop retries the delete on the next tick.
                                }
                                continue;
                            }
                            continue; // delete not allowed (grace period): don't sync, don't delete
                        }
                        if (PedsByID.Count(x => x.Value.IsLocal) > Main.Settings.WorldPedSoftLimit)
                        {
                            if (p.PopulationType == EntityPopulationType.RandomAmbient && !p.IsInVehicle())
                            {
                                p.Delete();
                                continue;
                            }
                            if (p.PopulationType == EntityPopulationType.RandomScenario) continue;
                        }
                        // Main.Logger.Trace($"Creating SyncEntity for ped, handle:{p.Handle}");

                        Add(new SyncedPed(p));
                    }
                }
#if BENCHMARK

                Debug.TimeStamps[TimeStamp.AddPeds]=PerfCounter.ElapsedTicks;
#endif
                var ps = PedsByID.Values.ToArray();
                pedStateIndex += pedStatesPerFrame;
                if (pedStateIndex >= ps.Length)
                {
                    pedStateIndex = 0;
                }

                foreach (SyncedPed c in ps)
                {
                    i++;
                    if ((c.MainPed != null) && (!c.MainPed.Exists()))
                    {
                        RemovePed(c.ID, "non-existent");
                        continue;
                    }

                    // StorySync v3: drop local mission peds that were synced BEFORE the
                    // lock started (the pickup filter above only catches new ones).
                    // Remote (non-local) entities are untouched — only our own.
                    // The local player ped is excluded: the game's own mission scripts
                    // commonly flag the player character as a mission entity, and
                    // deleting the player would break the game, not the mission.
                    // In shared mode (or the grace period) NEVER delete: pre-lock
                    // locals are LEFT SYNCING (DETACH-GAP, design §3.3 — a minor
                    // duplication leak) rather than deleted.
                    // NOTE (deviation from the patch note's §2c snippet, whose
                    // trailing `continue` sits outside the delete branch): an
                    // unconditional `continue` here would skip the outgoing sync
                    // below for every local mission entity — including the HOST's
                    // own mission peds, which must sync — and would contradict
                    // the snippet's own "LEFT SYNCING" comment and design §3.3.
                    // The `continue` therefore lives inside the delete branch
                    // only; every other case falls through to normal sync.
                    // The v3-fields pre-gate is a cheap perf guard only (the
                    // native is never called when no mission is active): when
                    // both are false IsDeleteAllowed is false anyway, so the
                    // fall-through outcome is identical with or without it.
                    // v4: parallel mode — an offset-model vehicle is exempt
                    // from this cleanup too (explicitness only: while a
                    // shared mission is active IsDeleteAllowed is already
                    // false, so nothing here could delete it — but the
                    // exemption documents that offset models always pass
                    // through to normal sync, at every gate site).
                    if (c.IsLocal && !c.IsPlayer
                        && (MissionGateV3.SharedMissionActive || MissionGateV3.LocalMissionActive)
                        && c.MainPed != null && IsMissionEntity(c.MainPed.Handle)
                        && !MissionGateV3.IsParallelOffsetModel(c.MainPed.Model.Hash))
                    {
                        if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
                        {
                            try
                            {
                                // RemovePed also deletes the ped locally.
                                RemovePed(c.ID, "MissionGate");
                            }
                            catch (Exception)
                            {
                                // Never throw from the EntityPool tick; retried next tick.
                            }
                            continue;
                        }
                        // else: shared mode or grace period — leave it alone entirely
                        // (keep syncing); fall through to the outgoing sync below.
                    }

                    // Outgoing sync
                    if (c.IsLocal)
                    {
#if BENCHMARK
                        var start = PerfCounter2.ElapsedTicks;
#endif
                        // event check
                        SyncEvents.Check(c);

                        Networking.SendPed(c, (i - pedStateIndex) < pedStatesPerFrame);
#if BENCHMARK
                        Debug.TimeStamps[TimeStamp.SendPed]=PerfCounter2.ElapsedTicks-start;
#endif                        
                    }
                    else // Incoming sync
                    {
#if BENCHMARK
                        var start = PerfCounter2.ElapsedTicks;
#endif
                        c.Update();
                        if (c.IsOutOfSync)
                        {
                            RemovePed(c.ID, "OutOfSync");
                        }
#if BENCHMARK
                        Debug.TimeStamps[TimeStamp.UpdatePed]=PerfCounter2.ElapsedTicks-start;
#endif
                    }
                }
#if BENCHMARK
                Debug.TimeStamps[TimeStamp.PedTotal]=PerfCounter.ElapsedTicks;
#endif
            }
            var check = Main.Ticked % 100 == 0;
            i = -1;
            lock (VehiclesLock)
            {
                foreach (Vehicle veh in allVehicles)
                {
                    if (!VehiclesByHandle.ContainsKey(veh.Handle))
                    {
                        // StorySync v3: mission vehicles are never synced by a non-host.
                        // Shared mode — match-and-shadow, never delete. Rogue mode —
                        // v2 behaviour: never sync + delete (after the grace period),
                        // with still-synced occupants removed first. The host is never
                        // gated (design §6): its mission vehicles fall through to
                        // Add() and sync normally. Ambient / parked vehicles are
                        // untouched. (Host guard: see the note on the ped pickup
                        // filter above — the patch note's §2b snippet omits it.)
                        // v4: parallel mode — an offset-model vehicle (armenian1:
                        // ninef2 / rapidgt2 / buffalo; tonya1-5: towtruck) is NOT
                        // shadowed and NOT deleted here: the whole v3 block is
                        // skipped and the vehicle falls through to Add() below,
                        // syncing normally after the offset enforcer moves it.
                        // Peds + recording-driven vehicles (police3, tanker, chase
                        // traffic) keep the v3 shadow path — their models are not
                        // in the offset set.
                        if (!IsMissionHostByEitherGate && IsMissionEntity(veh.Handle)
                            && !MissionGateV3.IsParallelOffsetModel(veh.Model.Hash))
                        {
                            if (MissionGateV3.SharedMissionActive && !MissionGateV3.IsMissionHost)
                            {
                                var local = new MissionGateV3.LocalCandidate
                                {
                                    Handle = veh.Handle,
                                    ModelHash = veh.Model.Hash,
                                    Position = veh.Position,
                                    Heading = veh.Heading,
                                    IsPed = false
                                };
                                var remotes = BuildHostRemoteSnapshots(isPed: false);
                                MissionGateV3.TryShadowAtPickup(local, veh, remotes);
                                continue; // never sync a mission entity as a non-host
                            }
                            // v4.2: a protected vehicle (the player's own
                            // parked personal car) is never deleted by the
                            // gate — it is not a mission duplicate. Do
                            // not sync it either.
                            if (MissionGateV3.IsProtectedVehicle(veh.Handle))
                            {
                                continue;
                            }
                            if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
                            {
                                // The ped pickup loop runs before this loop in the tick, so
                                // mission-ped occupants are usually already gone. Remove any
                                // still-synced occupants first so no synced ped is left
                                // dangling after its vehicle is deleted. Unsynced occupants
                                // are left alone (the ped loop owns them).
                                foreach (Ped occupant in veh.Occupants)
                                {
                                    try
                                    {
                                        SyncedPed syncedOccupant = GetPedByHandle(occupant.Handle);
                                        if (syncedOccupant != null)
                                        {
                                            RemovePed(syncedOccupant.ID, "MissionGateVehicle");
                                        }
                                    }
                                    catch (Exception)
                                    {
                                        // Never throw from the EntityPool tick.
                                    }
                                }
                                try
                                {
                                    veh.Delete();
                                }
                                catch (Exception)
                                {
                                    // Delete failed: still do not sync this mission vehicle.
                                }
                                continue;
                            }
                            continue; // delete not allowed (grace period): don't sync, don't delete
                        }
                        if (VehiclesByID.Count(x => x.Value.IsLocal) > Main.Settings.WorldVehicleSoftLimit)
                        {
                            // v4.2: never soft-limit-delete the player's
                            // own parked personal car (protected handle).
                            if ((veh.PopulationType == EntityPopulationType.RandomAmbient || veh.PopulationType == EntityPopulationType.RandomParked)
                                && !MissionGateV3.IsProtectedVehicle(veh.Handle))
                            {
                                foreach (var p in veh.Occupants)
                                {
                                    p.Delete();
                                    var c = GetPedByHandle(p.Handle);
                                    if (c != null)
                                    {
                                        RemovePed(c.ID, "ThrottleTraffic");
                                    }
                                }
                                veh.Delete();
                                continue;
                            }
                        }
                        // Main.Logger.Debug($"Creating SyncEntity for vehicle, handle:{veh.Handle}");

                        Add(new SyncedVehicle(veh));
                    }
                }
#if BENCHMARK
                Debug.TimeStamps[TimeStamp.AddVehicles]=PerfCounter.ElapsedTicks;
#endif
                var vs = VehiclesByID.Values.ToArray();
                vehStateIndex += vehStatesPerFrame;
                if (vehStateIndex >= vs.Length)
                {
                    vehStateIndex = 0;
                }

                foreach (SyncedVehicle v in vs)
                {
                    i++;
                    if ((v.MainVehicle != null) && (!v.MainVehicle.Exists()))
                    {
                        RemoveVehicle(v.ID, "non-existent");
                        continue;
                    }
                    // StorySync v3: drop local mission vehicles that were synced BEFORE
                    // the lock started (the pickup filter above only catches new ones).
                    // Remote (non-local) entities are untouched — only our own.
                    // In shared mode (or the grace period) NEVER delete: pre-lock
                    // locals are LEFT SYNCING (DETACH-GAP, design §3.3) rather than
                    // deleted. Same `continue` correction as the ped cleanup above:
                    // it lives inside the delete branch only, so the host's own
                    // mission vehicles and shared-mode pre-lock locals fall through
                    // to normal sync. Same v3-fields perf pre-gate (outcome
                    // identical with or without it — see the ped cleanup note).
                    // v4: parallel mode — an offset-model vehicle is exempt
                    // from this cleanup too (explicitness only: while a
                    // shared mission is active IsDeleteAllowed is already
                    // false, so nothing here could delete it — but the
                    // exemption documents that offset models always pass
                    // through to normal sync, at every gate site).
                    // v4.2: a protected vehicle (the player's own parked
                    // personal car) is exempt the same way — it is never
                    // a mission duplicate, even if a rogue local mission
                    // is active (the one case IsDeleteAllowed is true).
                    if (v.IsLocal
                        && (MissionGateV3.SharedMissionActive || MissionGateV3.LocalMissionActive)
                        && v.MainVehicle != null && IsMissionEntity(v.MainVehicle.Handle)
                        && !MissionGateV3.IsParallelOffsetModel(v.MainVehicle.Model.Hash)
                        && !MissionGateV3.IsProtectedVehicle(v.MainVehicle.Handle))
                    {
                        if (MissionGateV3.IsDeleteAllowed((int)Game.GameTime))
                        {
                            // Remove still-synced occupants first, as in the pickup filter.
                            foreach (Ped occupant in v.MainVehicle.Occupants)
                            {
                                try
                                {
                                    SyncedPed syncedOccupant = GetPedByHandle(occupant.Handle);
                                    if (syncedOccupant != null)
                                    {
                                        RemovePed(syncedOccupant.ID, "MissionGateVehicle");
                                    }
                                }
                                catch (Exception)
                                {
                                    // Never throw from the EntityPool tick.
                                }
                            }
                            try
                            {
                                // RemoveVehicle also deletes the vehicle locally.
                                RemoveVehicle(v.ID, "MissionGate");
                            }
                            catch (Exception)
                            {
                                // Never throw from the EntityPool tick; retried next tick.
                            }
                            continue;
                        }
                        // else: shared mode or grace period — leave it alone entirely
                        // (keep syncing); fall through to the outgoing sync below.
                    }
                    if (check)
                    {
                        v.SetUpFixedData();
                    }
                    // Outgoing sync
                    if (v.IsLocal)
                    {
                        if (!v.MainVehicle.IsVisible) { continue; }
                        SyncEvents.Check(v);

                        Networking.SendVehicle(v, (i - vehStateIndex) < vehStatesPerFrame);
                    }
                    else // Incoming sync
                    {
                        v.Update();
                        if (v.IsOutOfSync)
                        {
                            RemoveVehicle(v.ID, "OutOfSync");
                        }
                    }
                }

#if BENCHMARK
                Debug.TimeStamps[TimeStamp.VehicleTotal]=PerfCounter.ElapsedTicks;
#endif
            }

            // StorySync v3 (§2d): ~0.5 s shadow sweep while a shared mission is
            // active and this client is not the host. Throttled with Main.Ticked
            // (every 30 ticks ≈ 0.5 s at 60 FPS, same pattern as the `check`
            // above) — the set is mission-flagged entities only, so it stays
            // cheap. The live-entity map is built from the allPeds / allVehicles
            // arrays already fetched this tick — World.GetAllPeds() is NOT
            // called again. The sweep never deletes anything; it re-validates
            // shadows and re-runs matching for unmatched locals as host remotes
            // arrive / full-sync models land. Wrapped so a failure (e.g. a
            // concurrent pool mutation during the snapshot ToArray) never
            // breaks the EntityPool tick; the next sweep retries.
            // v4: parallel mode — the sweep call itself is UNCHANGED. The
            // per-entity parallel decisions live inside MissionGateV3:
            // Sweep() un-shadows offset-model vehicles shadowed before
            // parallel mode activated and drops offset models from the
            // unmatched set, so they pass through to normal sync pickup
            // instead of being re-matched. Everything else keeps the v3
            // shadow behaviour.
            if (MissionGateV3.SharedMissionActive && !MissionGateV3.IsMissionHost && Main.Ticked % 30 == 0)
            {
                try
                {
                    var remotes = BuildHostRemoteSnapshots(isPed: true)
                        .Concat(BuildHostRemoteSnapshots(isPed: false)).ToList();
                    var liveEntitiesByHandle = new Dictionary<int, Entity>();
                    foreach (Ped p in allPeds)
                    {
                        if (p != null) { liveEntitiesByHandle[p.Handle] = p; }
                    }
                    foreach (Vehicle veh in allVehicles)
                    {
                        if (veh != null) { liveEntitiesByHandle[veh.Handle] = veh; }
                    }
                    MissionGateV3.Sweep(remotes, liveEntitiesByHandle, (int)Game.GameTime);
                }
                catch (Exception)
                {
                    // Never throw from the EntityPool tick; retried next sweep.
                }
            }

            Networking.Peer.FlushSendQueue();
        }

        private static void UpdateTargets()
        {
            Networking.Targets = new List<NetConnection>(PlayerList.Players.Count) { Networking.ServerConnection };
            foreach (var p in PlayerList.Players.Values.ToArray())
            {
                if (p.HasDirectConnection && p.Position.DistanceTo(Main.PlayerPosition) < 500)
                {
                    Networking.Targets.Add(p.Connection);
                }
            }
        }

        public static void RemoveAllFromPlayer(int playerPedId)
        {
            foreach (SyncedPed p in PedsByID.Values.ToArray())
            {
                if (p.OwnerID == playerPedId)
                {
                    RemovePed(p.ID);
                }
            }

            foreach (SyncedVehicle v in VehiclesByID.Values.ToArray())
            {
                if (v.OwnerID == playerPedId)
                {
                    RemoveVehicle(v.ID);
                }
            }
        }

        public static int RequestNewID()
        {
            int ID = 0;
            while ((ID == 0) || PedsByID.ContainsKey(ID) || VehiclesByID.ContainsKey(ID) || ProjectilesByID.ContainsKey(ID))
            {
                byte[] rngBytes = new byte[4];

                RandomNumberGenerator.Create().GetBytes(rngBytes);

                // Convert the bytes into an integer
                ID = BitConverter.ToInt32(rngBytes, 0);
            }
            return ID;
        }
        private static void SetBudget(int b)
        {
            Function.Call(Hash.SET_PED_POPULATION_BUDGET, b); // 0 - 3
            Function.Call(Hash.SET_VEHICLE_POPULATION_BUDGET, b); // 0 - 3
        }
        public static string DumpDebug()
        {
            return $"\nID_Peds: {PedsByID.Count}" +
                   $"\nHandle_Peds: {PedsByHandle.Count}" +
                   $"\nID_Vehicles: {VehiclesByID.Count}" +
                   $"\nHandle_vehicles: {VehiclesByHandle.Count}" +
                   $"\nID_Projectiles: {ProjectilesByID.Count}" +
                   $"\nHandle_Projectiles: {ProjectilesByHandle.Count}" +
                   $"\npedStatesPerFrame: {pedStatesPerFrame}" +
                   $"\nvehStatesPerFrame: {vehStatesPerFrame}";
        }
        public static class ThreadSafe
        {
            public static void Add(SyncedVehicle v)
            {
                lock (VehiclesLock)
                {
                    EntityPool.Add(v);
                }
            }
            public static void Add(SyncedPed p)
            {
                lock (PedsLock)
                {
                    EntityPool.Add(p);
                }
            }
            public static void Add(SyncedProjectile sp)
            {
                lock (ProjectilesLock)
                {
                    EntityPool.Add(sp);
                }
            }
        }
    }
}
