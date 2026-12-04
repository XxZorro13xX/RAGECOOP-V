// StorySync v3 — MissionGateV3 (prototype).
//
// PLACEMENT — READ THIS FIRST: this file lives in StorySync/Client/ for the
// v3 prototype, but it declares namespace RageCoop.Client and MUST be
// compiled into RageCoop.Client.dll on Windows (copied into the RAGECOOP
// tree next to RageCoop.Client/MissionGate.cs, and listed in
// RageCoop.Client.csproj) — NOT into StorySync.Client.dll. It reads and
// writes the same static fields EntityPool reads, and EntityPool lives in
// RageCoop.Client.dll. Compiling it into both assemblies would create two
// different MissionGateV3 types and the gate would silently not work
// (StorySync would write one copy, EntityPool would read the other).
//
// What it is: the v3 gate (design §6) + the duplicate shadow-matcher
// (design §3.2). It replaces v2's deletion condition
//   MissionActive && !IsMissionHost
// with the exact v3 condition
//   DELETE_ALLOWED = !SharedMissionActive && LocalMissionActive && !IsMissionHost
// (plus the post-mission grace period, design §6 edge cases).
//
// Why the matcher lives here and not in StorySync.Client: the remote
// entities' Model / Position / Heading / Velocity are INTERNAL members of
// RageCoop.Client.SyncedEntity — StorySync.Client cannot read them. Only
// code inside RageCoop.Client.dll (i.e. EntityPool, and this file) can.
// So EntityPool feeds this class plain snapshot structs (see
// RemoteSnapshot / LocalCandidate below) built from its own internal
// fields, and this class makes the match/shadow decisions. The exact
// EntityPool glue is in StorySync/EntityPool-v3-PATCH-NOTE.md —
// EntityPool.cs itself is NOT edited in this prototype.
//
// DETACH-GAP (design §3.3) — MARKED, NOT WORKED AROUND: EntityPool has no
// detach-without-delete; RemovePed / RemoveVehicle always delete the game
// entity. Until a detach path exists, pre-lock locals (picked up before
// the shared mission started) are LEFT SYNCING — a minor duplication leak
// — rather than deleted. This class never removes anything from the pool
// and never deletes a game entity. If a future detach path is added, the
// sweep below is where it plugs in (see the DETACH-GAP note in Sweep).
//
// In shared mode the action is NEVER deletion: a matched local duplicate
// is shadowed (not synced, hidden locally, kept alive, re-evaluated on a
// ~0.5 s sweep); an unmatched local stays visible and unsynced. A false
// positive costs a temporarily invisible ped/car, never a failed mission.
// Ambient / proximity spawning is untouched: matching only ever runs on
// mission-flagged handles, and this class never touches ambient entities.
// Never freeze shadowed entities (freezing can stall the local script's
// tasks — design §3.2 step 4).
//
// All public methods never throw: EntityPool calls this from its tick, and
// a throw there would break the whole RAGECOOP tick.

using GTA;
using GTA.Math;
using System;
using System.Collections.Generic;

namespace RageCoop.Client
{
    public static class MissionGateV3
    {
        // ------------------------------------------------------------------
        // Tuning constants (design §3.2 — starting values, tune in testing)
        // ------------------------------------------------------------------

        /// <summary>Match radius for peds (design §3.2: 3 m).</summary>
        public const float PedMatchRadiusM = 3f;

        /// <summary>Match radius for vehicles (design §3.2: 5 m).</summary>
        public const float VehicleMatchRadiusM = 5f;

        /// <summary>Heading tolerance for peds (design §3.2: 90°).</summary>
        public const float PedHeadingToleranceDeg = 90f;

        /// <summary>Heading tolerance for vehicles (design §3.2: 45°).</summary>
        public const float VehicleHeadingToleranceDeg = 45f;

        /// <summary>
        /// Sweep cadence (design §3: ~0.5 s, mission-flagged entities only).
        /// EntityPool calls Sweep() about this often while a shared mission
        /// is active; the value is a guide for the caller, not enforced here.
        /// </summary>
        public const int SweepIntervalMs = 500;

        /// <summary>
        /// Grace period after MissionEndedBroadcast before rogue deletion
        /// resumes (design §6: 5–10 s proposed; 7.5 s is the prototype
        /// default — tune in testing, research B §6 T8). Shadows are
        /// un-hidden immediately at mission end; only the *deletion*
        /// resume is delayed, so a local copy of the same mission that is
        /// seconds behind the host is not deleted the instant the host
        /// passes/fails.
        /// </summary>
        public static int GracePeriodMs = 7500;

        /// <summary>
        /// Collision-off on shadowed entities (design §3.2 step 3: "possibly
        /// IsCollisionEnabled = false — whether collision-off is safe is
        /// NEEDS-WINDOWS-TEST", research B §6 T5). OFF by default: hide-only
        /// first; flip to true on Windows only if the test shows the
        /// invisible ghost physically shoving the host's synced copy.
        /// </summary>
        public static bool DisableCollisionOnShadow = false;

        // ------------------------------------------------------------------
        // Gate state — mirrored from MissionSyncClient (see
        // EntityPool-v3-PATCH-NOTE.md for the wiring). Volatile like v2's
        // MissionGate: written on the script thread, read on EntityPool's tick.
        // ------------------------------------------------------------------

        /// <summary>
        /// A mission is locked by ANOTHER player (the session host).
        /// Source: MissionSyncClient._missionLocked.
        /// </summary>
        public static volatile bool SharedMissionActive;

        /// <summary>
        /// THIS client's own Game.IsMissionActive. Source:
        /// MissionSyncClient._wasMissionActive (already polled every tick).
        /// </summary>
        public static volatile bool LocalMissionActive;

        /// <summary>Unchanged from v2: this client is the mission host.</summary>
        public static volatile bool IsMissionHost;

        /// <summary>
        /// Mission host player id, for scoping the remote match set to
        /// host-owned entities. Source: MissionSyncClient._lockedHostId.
        /// 0 means "no host".
        /// </summary>
        public static volatile int MissionHostPlayerId;

        // ------------------------------------------------------------------
        // v4: parallel mode (StorySync v4, FULL-INTEGRATION-RESEARCH.md §5).
        // Set from StorySync.Client (ParallelMissionClient.Enter/Leave
        // ParallelMode) via UpdateParallelState. When ParallelActive, the
        // gate's pickup/filter sites must NOT shadow and NOT delete
        // entities whose model hash is in the offset set — they pass
        // through to normal sync pickup after the offset enforcer moves
        // them (ParallelMissionClient.EnforceOffsets). Peds + recording-
        // driven vehicles keep the existing shadow path (their models
        // are not in the offset set). DELETE_ALLOWED is UNCHANGED:
        // deletion is still only for rogue local missions, no shared
        // mission active — parallel mode does not widen deletion.
        // ------------------------------------------------------------------

        /// <summary>
        /// True while this client is parallel-joined to a mission
        /// (host or non-host). Source: ParallelMissionClient.
        /// </summary>
        public static volatile bool ParallelActive;

        // Model hashes of the active profile's offset vehicles
        // (armenian1: ninef2 / rapidgt2 / buffalo; tonya1-5: towtruck).
        // Written by UpdateParallelState on the script thread, read on
        // EntityPool's tick; the reference assignment is atomic and the
        // ParallelActive flag gates every read.
        private static int[] _parallelOffsetModelHashes = new int[0];

        /// <summary>
        /// Set the parallel state from StorySync.Client (called on
        /// entering / leaving parallel mode). offsetModelHashes is the
        /// active profile's offset-model hashes (null / empty when
        /// leaving). Never throws.
        /// </summary>
        public static void UpdateParallelState(bool active, int[] offsetModelHashes)
        {
            try
            {
                _parallelOffsetModelHashes = offsetModelHashes ?? new int[0];
                ParallelActive = active;
            }
            catch (Exception)
            {
                // Best effort only; a failed update leaves the old state.
            }
        }

        /// <summary>
        /// True when this model hash is in the active profile's offset
        /// set AND parallel mode is active. False when parallel mode is
        /// off (the offset set is meaningless then). Never throws.
        /// </summary>
        public static bool IsParallelOffsetModel(int modelHash)
        {
            try
            {
                if (!ParallelActive)
                {
                    return false;
                }
                int[] hashes = _parallelOffsetModelHashes;
                if (hashes == null || hashes.Length == 0)
                {
                    return false;
                }
                foreach (int h in hashes)
                {
                    if (h == modelHash)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false; // fail closed: not an offset model
            }
        }

        /// <summary>
        /// v4.3 — the interaction / trigger phase: parallel mode is
        /// active but the local mission has NOT started yet (the
        /// player is walking up to the trigger / the intro cutscene
        /// is playing — Game.IsMissionActive flips ~29 s into the
        /// tonya1 cutscene). During this phase the profile's mission
        /// peds (Tonya) must NOT be shadowed: the local script
        /// re-shows her for the interaction, and the gate hiding her
        /// while the remote match flaps makes her flicker in and out
        /// (Dec 3 test 3 run 1). Vehicles are unaffected (the tow
        /// truck is an offset model and never shadowed anyway), and
        /// ghost mode is unaffected (ParallelActive is false there).
        /// Never throws.
        /// </summary>
        private static bool IsInteractionPhase()
        {
            try
            {
                return ParallelActive && !LocalMissionActive;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // GameTime (Game.GameTime ms) of the last MissionEndedBroadcast,
        // or 0 if no mission has ended since startup.
        private static int _missionEndedGameTime;

        /// <summary>
        /// Mirror all four gate inputs in one call (called from
        /// MissionSyncClient.UpdateMissionGate — see the patch note).
        /// </summary>
        public static void UpdateFromClient(bool sharedActive, bool localActive,
            bool isHost, int hostPlayerId)
        {
            SharedMissionActive = sharedActive;
            LocalMissionActive = localActive;
            IsMissionHost = isHost;
            MissionHostPlayerId = hostPlayerId;
        }

        /// <summary>
        /// Record a mission end (called when MissionEndedBroadcast arrives).
        /// Starts the grace period; shadows are un-hidden separately and
        /// immediately by ClearShadows().
        /// </summary>
        public static void NoteMissionEnded(int gameTimeNow)
        {
            _missionEndedGameTime = gameTimeNow;
        }

        // ------------------------------------------------------------------
        // The exact v3 deletion condition (design §6)
        // ------------------------------------------------------------------

        /// <summary>
        /// Raw v3 condition, without the grace period:
        /// DELETE_ALLOWED = !SharedMissionActive && LocalMissionActive && !IsMissionHost.
        /// True only for a ROGUE local mission: no shared mission is active,
        /// I have a local mission running, and I am not the host.
        /// </summary>
        public static bool DeleteAllowedRaw
        {
            get { return !SharedMissionActive && LocalMissionActive && !IsMissionHost; }
        }

        /// <summary>
        /// The condition EntityPool must actually use (replaces v2's
        /// MissionGate.MissionActive && !MissionGate.IsMissionHost): the raw
        /// condition AND the post-mission grace period has elapsed. Pass
        /// Game.GameTime from the tick. Never throws.
        /// </summary>
        public static bool IsDeleteAllowed(int gameTimeNow)
        {
            try
            {
                if (!DeleteAllowedRaw)
                {
                    return false;
                }
                if (_missionEndedGameTime == 0)
                {
                    return true; // no mission has ended yet — no grace owed
                }
                int elapsed = gameTimeNow - _missionEndedGameTime;
                if (elapsed < 0)
                {
                    return true; // Game.GameTime wrapped (~24 days): grace is met
                }
                return elapsed >= GracePeriodMs;
            }
            catch (Exception)
            {
                // Fail closed on the delete path: if the check itself
                // breaks, do not delete.
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Shadow matching (design §3.2)
        // ------------------------------------------------------------------

        /// <summary>
        /// A host-owned remote entity, as seen by EntityPool. ModelHash is
        /// NULL when the model is unknown (full sync hasn't arrived yet, up
        /// to ~1 s — research B §2.2): the match must be DEFERRED, never
        /// decided, on missing data. Position / Heading arrive on every
        /// sync, so they are always populated.
        /// Built by EntityPool from SyncedEntity's internal fields.
        /// </summary>
        public struct RemoteSnapshot
        {
            public int Id;              // SyncedEntity.ID (pool key)
            public int? ModelHash;      // null = unknown yet — defer
            public Vector3 Position;
            public float Heading;       // degrees, GTA convention
            public bool IsPed;          // false = vehicle
            public bool IsPlayer;       // player peds are never match targets
        }

        /// <summary>
        /// A local mission-flagged handle EntityPool just picked up (not in
        /// the pool, IS_ENTITY_A_MISSION_ENTITY == true). Built by
        /// EntityPool from the live GTA entity.
        /// </summary>
        public struct LocalCandidate
        {
            public int Handle;
            public int ModelHash;
            public Vector3 Position;
            public float Heading;       // degrees, GTA convention
            public bool IsPed;          // false = vehicle
        }

        public enum MatchDecision
        {
            /// <summary>No remote matches: leave visible + unsynced.</summary>
            NoMatch,
            /// <summary>Matched a remote: shadow it (hide, don't sync).</summary>
            Matched,
            /// <summary>
            /// A remote with unknown model is within range: do NOT decide —
            /// the sweep retries once the full sync lands.
            /// </summary>
            Deferred
        }

        // Shadow set: handle -> shadow entry. A shadowed entity is hidden
        // locally, kept alive (never frozen, never deleted), and NOT in the
        // pool (never synced). Un-hide when the matched remote disappears.
        private struct ShadowEntry
        {
            public int RemoteId;
            public bool IsPed;
            public bool CollisionWasDisabled;
        }

        private static readonly Dictionary<int, ShadowEntry> _shadows =
            new Dictionary<int, ShadowEntry>();

        // Unmatched locals, awaiting a remote to match against (the sweep
        // re-runs matching as remotes arrive / full-sync models land).
        // handle -> candidate (last seen state; position refreshes at pickup).
        private static readonly Dictionary<int, LocalCandidate> _unmatched =
            new Dictionary<int, LocalCandidate>();

        // One-to-one claims within a single matching pass: each remote may
        // match at most one local duplicate (nearest wins).
        private static readonly HashSet<int> _claimedRemotes = new HashSet<int>();

        // Protected vehicles (v4.2): handles of the player's own parked
        // personal vehicle, registered by SpawnParking after the parking
        // pass (and on respawn). A protected handle is NEVER shadowed by
        // this gate and NEVER deleted by EntityPool's gate / soft-limit
        // paths — it is the player's own car, not a mission duplicate.
        // The car is ALSO marked a mission entity by SpawnParking (so the
        // game will not ambient-despawn it); this registry is what keeps
        // that flag from making the gate shadow the player's own car.
        // Handles are per-session: SpawnParking unregisters on disconnect.
        private static readonly HashSet<int> _protectedVehicleHandles =
            new HashSet<int>();

        public static void ProtectVehicle(int handle)
        {
            try { _protectedVehicleHandles.Add(handle); } catch (Exception) { }
        }

        public static void UnprotectVehicle(int handle)
        {
            try { _protectedVehicleHandles.Remove(handle); } catch (Exception) { }
        }

        public static bool IsProtectedVehicle(int handle)
        {
            try { return _protectedVehicleHandles.Contains(handle); }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// The match rule (design §3.2): same model hash, position within R
        /// (3 m peds / 5 m vehicles), heading within H (45° vehicles /
        /// 90° peds), one-to-one (nearest wins). If a remote's model is
        /// unknown and it is within R, the decision is Deferred — never
        /// "not a duplicate" on missing data. Caller supplies the remotes
        /// already scoped to host-owned, non-player entities
        /// (OwnerID == MissionHostPlayerId, !IsPlayer).
        /// Never throws; returns NoMatch on any failure (safe direction:
        /// unmatched means visible, never deleted, in shared mode).
        /// </summary>
        public static MatchDecision TryMatch(LocalCandidate local,
            IList<RemoteSnapshot> remotes, out int matchedRemoteId)
        {
            matchedRemoteId = 0;
            try
            {
                if (remotes == null || remotes.Count == 0)
                {
                    return MatchDecision.NoMatch;
                }
                float radius = local.IsPed ? PedMatchRadiusM : VehicleMatchRadiusM;
                float headingTol = local.IsPed ? PedHeadingToleranceDeg : VehicleHeadingToleranceDeg;

                bool deferred = false;
                float bestDistance = float.MaxValue;
                int bestRemoteId = 0;

                foreach (RemoteSnapshot remote in remotes)
                {
                    if (remote.IsPed != local.IsPed || remote.IsPlayer)
                    {
                        continue;
                    }
                    if (_claimedRemotes.Contains(remote.Id))
                    {
                        continue; // one-to-one: already claimed this pass
                    }
                    float distance = local.Position.DistanceTo(remote.Position);
                    if (distance > radius)
                    {
                        continue;
                    }
                    if (!remote.ModelHash.HasValue)
                    {
                        // Remote exists in range but its model hasn't
                        // arrived yet (first full sync pending): defer,
                        // don't decide. The sweep retries.
                        deferred = true;
                        continue;
                    }
                    if (remote.ModelHash.Value != local.ModelHash)
                    {
                        continue;
                    }
                    if (HeadingDifferenceDeg(local.Heading, remote.Heading) > headingTol)
                    {
                        continue;
                    }
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        bestRemoteId = remote.Id;
                    }
                }

                if (bestRemoteId != 0)
                {
                    matchedRemoteId = bestRemoteId;
                    return MatchDecision.Matched;
                }
                if (deferred)
                {
                    return MatchDecision.Deferred;
                }
                return MatchDecision.NoMatch;
            }
            catch (Exception)
            {
                matchedRemoteId = 0;
                return MatchDecision.NoMatch; // fail open: visible, unsynced
            }
        }

        /// <summary>
        /// Pickup-time entry point (called by EntityPool's DoSync loops for a
        /// local mission-flagged handle not in the pool, in shared mode as a
        /// non-host): try to match; matched = shadow (hide, don't add to
        /// pool); unmatched/deferred = record for the sweep, leave visible,
        /// don't add to pool. Returns true when the entity was SHADOWED
        /// (caller must not add it to the pool); false otherwise (caller
        /// must also not add it to the pool in shared mode — non-hosts never
        /// sync mission entities — but leaves it visible).
        /// The entity itself is passed so it can be hidden; it is NOT
        /// stored beyond the shadow set's handle key except via the live
        /// Entity reference held in the shadow entry's lookup below.
        /// Never throws.
        /// </summary>
        public static bool TryShadowAtPickup(LocalCandidate local, Entity entity,
            IList<RemoteSnapshot> remotes)
        {
            try
            {
                if (entity == null || IsExcluded(entity))
                {
                    // Hard exclusion: never hide. Still don't sync it in
                    // shared mode (caller handles the don't-sync half).
                    return false;
                }
                // v4: parallel mode — an offset-model vehicle is NEVER
                // shadowed. It passes through to normal sync pickup after
                // the offset enforcer moves it. Do NOT record it in
                // _unmatched either, or the sweep would re-shadow it.
                if (IsParallelOffsetModel(local.ModelHash))
                {
                    return false;
                }
                // v4.2: a protected vehicle (the player's own parked
                // personal car) is NEVER shadowed, and is NOT recorded in
                // _unmatched either, or the sweep would re-shadow it.
                if (IsProtectedVehicle(local.Handle))
                {
                    return false;
                }
                // v4.3: during the interaction / trigger phase, do NOT
                // shadow mission peds (Tonya) — the local script
                // re-shows her for the interaction and the gate hiding
                // her while the remote match flaps is the flicker
                // (Dec 3 test 3 run 1). Recorded in _unmatched so the
                // sweep shadows her once the mission is underway.
                if (local.IsPed && IsInteractionPhase())
                {
                    _unmatched[local.Handle] = local;
                    return false;
                }
                _claimedRemotes.Clear();
                int matchedRemoteId;
                MatchDecision decision = TryMatch(local, remotes, out matchedRemoteId);
                if (decision == MatchDecision.Matched)
                {
                    Shadow(local.Handle, entity, matchedRemoteId, local.IsPed);
                    _unmatched.Remove(local.Handle);
                    return true;
                }
                // NoMatch or Deferred: remember it for the sweep (position
                // refreshes when EntityPool re-reports it), leave visible.
                _unmatched[local.Handle] = local;
                return false;
            }
            catch (Exception)
            {
                return false; // fail open: visible, unsynced
            }
        }

        /// <summary>
        /// Periodic sweep (~0.5 s, mission-flagged entities only — called by
        /// EntityPool while a shared mission is active):
        ///   1. Re-validate every shadow: if its matched remote is gone from
        ///      the remote list, un-hide the local copy (it may now be the
        ///      only copy) and drop the shadow.
        ///   2. Re-run matching for unmatched locals (remotes may have
        ///      arrived / full-sync models may have landed since pickup).
        ///   3. Re-check exclusions: a shadowed entity that has become
        ///      player-occupied is un-hidden at once.
        /// The sweep NEVER deletes anything and NEVER removes a pre-lock
        /// local from the pool — see DETACH-GAP below.
        /// Never throws.
        /// </summary>
        public static void Sweep(IList<RemoteSnapshot> remotes,
            IDictionary<int, Entity> liveEntitiesByHandle, int gameTimeNow)
        {
            try
            {
                // DETACH-GAP (design §3.3): EntityPool has no
                // detach-without-delete — RemovePed / RemoveVehicle always
                // delete the game entity. So this sweep deliberately does
                // NOT touch entities that were picked up BEFORE the shared
                // mission started (they are already in the pool and keep
                // syncing — a minor duplication leak). Deleting them would
                // fail the local mission; detaching them needs a new
                // EntityPool.Detach* path that does not exist yet. When
                // that path lands, step 4 belongs here: detach pre-lock
                // locals in shared mode instead of leaving them syncing.
                // (gameTimeNow is accepted for future sweep-rate logging
                // and is intentionally unused for now.)

                HashSet<int> remoteIds = new HashSet<int>();
                if (remotes != null)
                {
                    foreach (RemoteSnapshot r in remotes)
                    {
                        remoteIds.Add(r.Id);
                    }
                }

                // 1. Re-validate shadows.
                int[] shadowHandles = new int[_shadows.Count];
                _shadows.Keys.CopyTo(shadowHandles, 0);
                foreach (int handle in shadowHandles)
                {
                    ShadowEntry entry;
                    if (!_shadows.TryGetValue(handle, out entry))
                    {
                        continue;
                    }
                    Entity entity = null;
                    if (liveEntitiesByHandle != null)
                    {
                        liveEntitiesByHandle.TryGetValue(handle, out entity);
                    }
                    if (entity == null || !EntityStillExists(entity))
                    {
                        // Local copy is gone (despawned / mission cleaned
                        // it up): drop the shadow, nothing to un-hide.
                        _shadows.Remove(handle);
                        continue;
                    }
                    if (IsExcluded(entity))
                    {
                        Unshadow(handle, entity);
                        continue;
                    }
                    // v4.2: a protected vehicle that was shadowed before
                    // it was registered is un-hidden at once.
                    if (IsProtectedVehicle(handle))
                    {
                        Unshadow(handle, entity);
                        continue;
                    }
                    // v4.3: a ped shadowed before the interaction phase
                    // (or while the mission flag was off) is un-hidden
                    // during the phase — the local script needs her
                    // visible for the interaction (Tonya flicker fix).
                    if (entry.IsPed && IsInteractionPhase())
                    {
                        Unshadow(handle, entity);
                        continue;
                    }
                    // v4: parallel mode — an offset-model vehicle that
                    // was shadowed BEFORE parallel mode activated (or
                    // before its profile was known) is un-hidden now: it
                    // passes through to normal sync pickup instead.
                    // The model-hash read is individually guarded so a
                    // failure here cannot abort the whole sweep.
                    int modelHash = 0;
                    bool modelKnown = false;
                    try
                    {
                        modelHash = entity.Model.Hash;
                        modelKnown = true;
                    }
                    catch (Exception)
                    {
                        // Best effort; modelKnown stays false.
                    }
                    if (modelKnown && IsParallelOffsetModel(modelHash))
                    {
                        Unshadow(handle, entity);
                        continue;
                    }
                    if (!remoteIds.Contains(entry.RemoteId))
                    {
                        // Matched remote is gone: un-hide — the local copy
                        // may now be the only copy.
                        Unshadow(handle, entity);
                    }
                }

                // 2. Re-run matching for unmatched locals.
                if (remotes != null && remotes.Count > 0 && _unmatched.Count > 0)
                {
                    _claimedRemotes.Clear();
                    // Claim remotes already shadowed, so one remote never
                    // matches two locals across passes.
                    foreach (ShadowEntry entry in _shadows.Values)
                    {
                        _claimedRemotes.Add(entry.RemoteId);
                    }
                    int[] unmatchedHandles = new int[_unmatched.Count];
                    _unmatched.Keys.CopyTo(unmatchedHandles, 0);
                    foreach (int handle in unmatchedHandles)
                    {
                        LocalCandidate local;
                        if (!_unmatched.TryGetValue(handle, out local))
                        {
                            continue;
                        }
                        Entity entity = null;
                        if (liveEntitiesByHandle != null)
                        {
                            liveEntitiesByHandle.TryGetValue(handle, out entity);
                        }
                        if (entity == null || !EntityStillExists(entity))
                        {
                            _unmatched.Remove(handle);
                            continue;
                        }
                        if (IsExcluded(entity))
                        {
                            _unmatched.Remove(handle);
                            continue;
                        }
                        // v4.2: a protected vehicle in the unmatched set
                        // is dropped from it (never shadowed).
                        if (IsProtectedVehicle(handle))
                        {
                            _unmatched.Remove(handle);
                            continue;
                        }
                        // v4: parallel mode — an offset-model vehicle in
                        // the unmatched set is dropped from it (never
                        // shadowed): it passes through to normal sync
                        // pickup instead.
                        if (IsParallelOffsetModel(local.ModelHash))
                        {
                            _unmatched.Remove(handle);
                            continue;
                        }
                        // v4.3: a ped in the unmatched set is not
                        // re-shadowed during the interaction / trigger
                        // phase (Tonya flicker fix) — it stays in the
                        // set and the next sweep after the mission
                        // starts shadows it.
                        if (local.IsPed && IsInteractionPhase())
                        {
                            continue;
                        }
                        int matchedRemoteId;
                        MatchDecision decision = TryMatch(local, remotes, out matchedRemoteId);
                        if (decision == MatchDecision.Matched)
                        {
                            Shadow(handle, entity, matchedRemoteId, local.IsPed);
                            _unmatched.Remove(handle);
                            _claimedRemotes.Add(matchedRemoteId);
                        }
                        // NoMatch / Deferred: stay in the unmatched set;
                        // the next sweep retries.
                    }
                }
            }
            catch (Exception)
            {
                // A sweep failure must never break the EntityPool tick.
                // Shadows stay as they are; the next sweep retries.
            }
        }

        /// <summary>
        /// Un-hide every shadowed entity and drop the shadow + unmatched
        /// sets. Called on MissionEnded (immediately — the grace period
        /// delays only deletion, never un-hiding), on host transfer (the
        /// new host's locals are now the source of truth), and on
        /// disconnect. Never throws.
        /// </summary>
        public static void ClearShadows(IDictionary<int, Entity> liveEntitiesByHandle)
        {
            try
            {
                int[] handles = new int[_shadows.Count];
                _shadows.Keys.CopyTo(handles, 0);
                foreach (int handle in handles)
                {
                    Entity entity = null;
                    if (liveEntitiesByHandle != null)
                    {
                        liveEntitiesByHandle.TryGetValue(handle, out entity);
                    }
                    if (entity != null && EntityStillExists(entity))
                    {
                        Unshadow(handle, entity);
                    }
                    else
                    {
                        _shadows.Remove(handle);
                    }
                }
                _unmatched.Clear();
                _claimedRemotes.Clear();
            }
            catch (Exception)
            {
                // Best effort only; shadows are re-evaluated next sweep.
            }
        }

        /// <summary>
        /// Convenience wrapper for callers outside EntityPool (e.g.
        /// SharedMissionClient.LeaveGhostMode): builds the live-entity map
        /// from World.GetAllPeds() / World.GetAllVehicles() and un-hides
        /// every shadow. Script thread only. Never throws.
        /// </summary>
        public static void ClearShadowsFromWorld()
        {
            try
            {
                Dictionary<int, Entity> live = new Dictionary<int, Entity>();
                try
                {
                    foreach (Ped p in World.GetAllPeds())
                    {
                        if (p != null)
                        {
                            live[p.Handle] = p;
                        }
                    }
                }
                catch (Exception)
                {
                    // Best effort; vehicles still attempted below.
                }
                try
                {
                    foreach (Vehicle v in World.GetAllVehicles())
                    {
                        if (v != null)
                        {
                            live[v.Handle] = v;
                        }
                    }
                }
                catch (Exception)
                {
                    // Best effort.
                }
                ClearShadows(live);
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        /// <summary>How many entities are currently shadowed (diagnostics).</summary>
        public static int ShadowCount
        {
            get { try { return _shadows.Count; } catch (Exception) { return 0; } }
        }

        /// <summary>How many unmatched locals are awaiting a match (diagnostics).</summary>
        public static int UnmatchedCount
        {
            get { try { return _unmatched.Count; } catch (Exception) { return 0; } }
        }

        // ------------------------------------------------------------------
        // Hard exclusions (design §3.2 §2.5) — never hide, never delete
        // ------------------------------------------------------------------

        /// <summary>
        /// True when this entity must never be hidden (or deleted): the
        /// local player ped; any vehicle the player is in / entering / was
        /// last in; any ped in the player's vehicle. On ANY error returns
        /// true (fail open — the safe direction). Never throws.
        /// </summary>
        public static bool IsExcluded(Entity entity)
        {
            try
            {
                if (entity == null)
                {
                    return true;
                }
                Ped character = null;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                }
                catch (Exception)
                {
                    return true; // cannot identify the player: fail open
                }
                if (character == null || !EntityStillExists(character))
                {
                    return true;
                }

                // The local player ped.
                if (entity.Handle == character.Handle)
                {
                    return true;
                }

                Vehicle playerVehicle = null;
                Vehicle enteringVehicle = null;
                Vehicle lastVehicle = null;
                try { playerVehicle = character.CurrentVehicle; } catch (Exception) { }
                try { enteringVehicle = character.VehicleTryingToEnter; } catch (Exception) { }
                try { lastVehicle = character.LastVehicle; } catch (Exception) { }

                // Any vehicle the player is in / entering / was last in.
                if (entity is Vehicle)
                {
                    if (playerVehicle != null && entity.Handle == playerVehicle.Handle)
                    {
                        return true;
                    }
                    if (enteringVehicle != null && entity.Handle == enteringVehicle.Handle)
                    {
                        return true;
                    }
                    if (lastVehicle != null && entity.Handle == lastVehicle.Handle)
                    {
                        return true;
                    }
                    return false;
                }

                // Any ped in the player's vehicle.
                if (entity is Ped && playerVehicle != null)
                {
                    try
                    {
                        foreach (Ped occupant in playerVehicle.Occupants)
                        {
                            if (occupant != null && occupant.Handle == entity.Handle)
                            {
                                return true;
                            }
                        }
                    }
                    catch (Exception)
                    {
                        return true; // cannot enumerate occupants: fail open
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return true; // fail open
            }
        }

        // ------------------------------------------------------------------
        // Shadow / unshadow primitives. Never throw.
        // ------------------------------------------------------------------

        private static void Shadow(int handle, Entity entity, int remoteId, bool isPed)
        {
            try
            {
                if (entity == null || !EntityStillExists(entity))
                {
                    return;
                }
                bool collisionDisabled = false;
                if (DisableCollisionOnShadow)
                {
                    try
                    {
                        entity.IsCollisionEnabled = false;
                        collisionDisabled = true;
                    }
                    catch (Exception)
                    {
                        collisionDisabled = false;
                    }
                }
                try
                {
                    // Entity.IsVisible — VERIFIED-HERE property in SHVDN3
                    // .188 (native SET_ENTITY_VISIBLE 0xEA1C610A04DB6BBB).
                    // The local mission script still owns and drives the
                    // entity; hiding does not touch its tasks. Never freeze
                    // it (IsPositionFrozen stays false).
                    entity.IsVisible = false;
                }
                catch (Exception)
                {
                    // If hiding fails, still record the shadow so the
                    // entity is never synced — sync-suppress is the floor
                    // (design §3.2 fallback: hide unsafe => suppress only).
                    if (collisionDisabled)
                    {
                        try { entity.IsCollisionEnabled = true; } catch (Exception) { }
                        collisionDisabled = false;
                    }
                }
                ShadowEntry entry = new ShadowEntry();
                entry.RemoteId = remoteId;
                entry.IsPed = isPed;
                entry.CollisionWasDisabled = collisionDisabled;
                _shadows[handle] = entry;
            }
            catch (Exception)
            {
                // Fail open: no shadow recorded, entity stays visible.
            }
        }

        private static void Unshadow(int handle, Entity entity)
        {
            try
            {
                ShadowEntry entry;
                bool hadEntry = _shadows.TryGetValue(handle, out entry);
                _shadows.Remove(handle);
                if (entity == null || !EntityStillExists(entity))
                {
                    return;
                }
                try
                {
                    entity.IsVisible = true;
                }
                catch (Exception)
                {
                    // Best effort.
                }
                if (hadEntry && entry.CollisionWasDisabled)
                {
                    try
                    {
                        entity.IsCollisionEnabled = true;
                    }
                    catch (Exception)
                    {
                        // Best effort.
                    }
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        private static bool EntityStillExists(Entity entity)
        {
            try
            {
                return entity != null && entity.Exists();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Smallest angular difference between two GTA headings, in degrees
        /// (0–180). Headings wrap at 360.
        /// </summary>
        public static float HeadingDifferenceDeg(float a, float b)
        {
            float diff = (a - b) % 360f;
            if (diff < 0f)
            {
                diff += 360f;
            }
            if (diff > 180f)
            {
                diff = 360f - diff;
            }
            return diff;
        }
    }
}
