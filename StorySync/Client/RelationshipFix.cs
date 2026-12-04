// StorySync — RelationshipFix (RAGECOOP #88).
//
// The bug: mission NPCs read as enemies / red dots on other clients,
// because relationship groups are per-game. A mission ped spawned by the
// host's game (or synced in by EntityPool) carries its own relationship
// group; on the non-host's game that group has no friendly relationship
// with the local PLAYER group, so the game treats the ped as hostile —
// red blip, ambient hostility, wrong prompts — even when the ped is an
// ally (Lamar in armenian1, Tonya in tonya1).
//
// The fix: for each synced mission ped, set the relationship between the
// ped's own group and the local PLAYER group to the role's relationship,
// using the natives verified present in the bundled SHVDN3 .188 Hash enum
// by reflection (2026-12-03):
//   SET_RELATIONSHIP_BETWEEN_GROUPS  0xBF25EB89375A37AD  PRESENT
//   SET_PED_RELATIONSHIP_GROUP_HASH  0xC80A74AC829DDD92  PRESENT
// (SHVDN also wraps these: RelationshipGroup.SetRelationshipBetweenGroups
// and Ped.RelationshipGroup's setter; the natives are called directly here
// so the exact call is visible in the log and in the Windows test.)
//
// MAPPING (as implemented — NEEDS-WINDOWS-TEST, test T-D3):
//   role "ally"    -> Companion (0)  between ped group <-> PLAYER group
//   role "neutral" -> Neutral   (3)  between ped group <-> PLAYER group
//   role "enemy"   -> Hate      (5)  between ped group <-> PLAYER group
//                      (enemies SHOULD read hostile — red dot is correct)
//   unknown role   -> treated as "neutral", logged as such.
// "Companion" is GTA's strongest friendly relationship (Relationship enum:
// Companion=0, Respect=1, Like=2, Neutral=3, Dislike=4, Hate=5 — verified
// by reflection against SHVDN3 .188). The PLAYER group is the local
// player's own RelationshipGroup (Game.Player.Character.RelationshipGroup),
// NOT a hardcoded hash — the player's group is PLAYER in normal play, and
// reading it live survives any protagonist switch.
//
// SET_PED_RELATIONSHIP_GROUP_HASH (reassign the ped INTO the PLAYER group)
// is NOT applied by default: it is behind the public flag
// ReassignAlliesToPlayerGroup (default false). Reassigning fights
// SyncedPed's own assignment (RageCoop.Client/Sync/Entities/Ped/
// SyncedPed.cs:239 sets MainPed.RelationshipGroup = Main.SyncedPedsGroup,
// and Main.cs:89-90 sets that group Neutral vs the player), and a ped
// whose group was reassigned may stop matching the mission script's
// expectations. Test T-D3 decides: if SET_RELATIONSHIP_BETWEEN_GROUPS
// alone does not clear the red dot, flip the flag for allies only and
// re-test; if reassigning breaks mission logic, leave it off.
//
// CALL SITE — DO NOT wire this into EntityPool.cs (a teammate owns that
// file, and EntityPool lives in RageCoop.Client.dll, which cannot see this
// StorySync.Client assembly). The StorySync-side call site is the
// parallel client's tick (or SharedMissionClient.Tick):
//       RelationshipFix.ApplyToMissionPeds(roleProvider);
//   where roleProvider is Func<Ped, string> supplied by the parallel
//   client from the mission profile (armenian1: Lamar -> "ally"; tonya1:
//   Tonya -> "ally"; mission enemies -> "enemy"). ApplyToMissionPeds
//   enumerates World.GetAllPeds(), skips the local player ped, and applies
//   each mission-flagged ped ONCE (tracked by handle; call Reset() on
//   mission end / party leave so handles are re-evaluated next mission —
//   handles recycle). A ped whose provider returns null/"" is SKIPPED and
//   logged — no silent misclassification: without role data we cannot tell
//   an ally from an enemy, and defaulting an enemy to Companion would be
//   worse than leaving the red dot. The single-ped entry point below is
//   what the EntityPool-side wiring would call instead, if the teammate
//   prefers it (in that case this file must be compiled into
//   RageCoop.Client.dll like MissionGateV3 — a Windows-integration
//   decision, NOT applied here).
//
// Every application is logged with ped handle, model hash, role,
// group hash before/after, and relationship int, so the Windows test can
// confirm or correct the mapping.
//
// C# 7.3, net48 (matches StorySync.Client). Nothing in this file throws
// out of a public method.

using GTA;
using GTA.Native;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public static class RelationshipFix
    {
        /// <summary>
        /// Log sink, set by the caller (e.g. MissionSyncClient's LogInfo).
        /// Null-safe; defaults to silent.
        /// </summary>
        public static Action<string> Log { get; set; }

        /// <summary>
        /// NEEDS-WINDOWS-TEST (T-D3): when true, allies are ALSO reassigned
        /// into the PLAYER group via SET_PED_RELATIONSHIP_GROUP_HASH, in
        /// addition to the relationship mapping. Default FALSE — see header.
        /// Flip one at a time on Windows; do not enable blindly.
        /// </summary>
        public static bool ReassignAlliesToPlayerGroup = false;

        // Handles already fixed this mission (ApplyToMissionPeds applies
        // once per handle; Reset() clears on mission end).
        private static readonly HashSet<int> _fixedHandles = new HashSet<int>();

        // ------------------------------------------------------------------
        // Single-ped entry point — the call the gate/pool code uses.
        // ------------------------------------------------------------------

        /// <summary>
        /// Apply the role mapping to one ped: set the relationship between
        /// the ped's group and the local PLAYER group (see header table),
        /// and — only when ReassignAlliesToPlayerGroup is true and the role
        /// is "ally" — reassign the ped into the PLAYER group.
        /// Returns true when the relationship call was made. Never throws.
        /// Script thread only (reads Game.Player + calls natives).
        /// </summary>
        public static bool ApplyToPed(Ped ped, string role)
        {
            try
            {
                if (ped == null || !EntityStillExists(ped))
                {
                    return false;
                }
                Ped character = null;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                }
                catch (Exception)
                {
                    character = null;
                }
                if (character == null || !EntityStillExists(character))
                {
                    LogLine("RelationshipFix: local player character unavailable — ped "
                        + ped.Handle + " not fixed.");
                    return false;
                }
                if (ped.Handle == character.Handle)
                {
                    return false; // never fix the local player ped itself
                }

                string normRole = NormalizeRole(role);
                Relationship relationship = RelationshipForRole(normRole);
                RelationshipGroup pedGroup = null;
                RelationshipGroup playerGroup = null;
                try
                {
                    pedGroup = ped.RelationshipGroup;
                    playerGroup = character.RelationshipGroup;
                }
                catch (Exception ex)
                {
                    LogLine("RelationshipFix: could not read relationship groups for ped "
                        + ped.Handle + ": " + ex.Message);
                    return false;
                }
                if (pedGroup == null || playerGroup == null)
                {
                    LogLine("RelationshipFix: null relationship group for ped "
                        + ped.Handle + " — not fixed.");
                    return false;
                }

                int pedGroupHashBefore;
                try
                {
                    pedGroupHashBefore = pedGroup.Hash;
                }
                catch (Exception)
                {
                    pedGroupHashBefore = 0;
                }

                try
                {
                    Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS,
                        pedGroup, playerGroup, (int)relationship);
                }
                catch (Exception ex)
                {
                    LogLine("RelationshipFix: SET_RELATIONSHIP_BETWEEN_GROUPS failed for ped "
                        + ped.Handle + ": " + ex.Message);
                    return false;
                }

                bool reassigned = false;
                if (ReassignAlliesToPlayerGroup && normRole == "ally")
                {
                    try
                    {
                        int playerGroupHash = Game.GenerateHash("PLAYER");
                        Function.Call(Hash.SET_PED_RELATIONSHIP_GROUP_HASH,
                            ped.Handle, playerGroupHash);
                        reassigned = true;
                    }
                    catch (Exception ex)
                    {
                        LogLine("RelationshipFix: SET_PED_RELATIONSHIP_GROUP_HASH failed for ped "
                            + ped.Handle + ": " + ex.Message);
                    }
                }

                int modelHash = 0;
                try
                {
                    modelHash = ped.Model.Hash;
                }
                catch (Exception)
                {
                    // Model is log-only; a failure here does not undo the fix.
                }
                LogLine("RelationshipFix: ped " + ped.Handle + " model " + modelHash
                    + " role=" + normRole + " group=" + pedGroupHashBefore
                    + " <-> PLAYER = " + relationship + " (" + (int)relationship + ")"
                    + (reassigned ? " + reassigned to PLAYER group" : "")
                    + ".");
                return true;
            }
            catch (Exception ex)
            {
                LogLine("RelationshipFix: ApplyToPed failed: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // StorySync-side enumeration (parallel client's tick).
        // ------------------------------------------------------------------

        /// <summary>
        /// Apply the fix to every mission-flagged ped currently in the
        /// world, once per handle. roleProvider maps a ped to "ally" /
        /// "enemy" / "neutral" (supplied by the parallel client from the
        /// mission profile); a ped whose provider returns null/"" is
        /// skipped and logged, never defaulted. The local player ped is
        /// always skipped. Call Reset() on mission end / party leave.
        /// Script thread only. Never throws.
        /// </summary>
        public static void ApplyToMissionPeds(Func<Ped, string> roleProvider)
        {
            try
            {
                if (roleProvider == null)
                {
                    LogLine("RelationshipFix: no role provider — nothing applied. "
                        + "Supply roles from the mission profile.");
                    return;
                }
                Ped[] peds;
                try
                {
                    peds = World.GetAllPeds();
                }
                catch (Exception ex)
                {
                    LogLine("RelationshipFix: World.GetAllPeds failed: " + ex.Message);
                    return;
                }
                if (peds == null)
                {
                    return;
                }
                Ped character = null;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                }
                catch (Exception)
                {
                    character = null;
                }
                int characterHandle = 0;
                if (character != null)
                {
                    try
                    {
                        characterHandle = character.Handle;
                    }
                    catch (Exception)
                    {
                        characterHandle = 0;
                    }
                }
                foreach (Ped ped in peds)
                {
                    try
                    {
                        if (ped == null || !EntityStillExists(ped))
                        {
                            continue;
                        }
                        if (ped.Handle == characterHandle)
                        {
                            continue;
                        }
                        lock (_fixedHandles)
                        {
                            if (_fixedHandles.Contains(ped.Handle))
                            {
                                continue;
                            }
                        }
                        bool isMissionEntity;
                        try
                        {
                            isMissionEntity = Function.Call<bool>(
                                Hash.IS_ENTITY_A_MISSION_ENTITY, ped.Handle);
                        }
                        catch (Exception)
                        {
                            continue; // fail open: do not touch, do not record
                        }
                        if (!isMissionEntity)
                        {
                            continue;
                        }
                        string role = null;
                        try
                        {
                            role = roleProvider(ped);
                        }
                        catch (Exception ex)
                        {
                            LogLine("RelationshipFix: role provider failed for ped "
                                + ped.Handle + ": " + ex.Message);
                            continue;
                        }
                        if (string.IsNullOrEmpty(role))
                        {
                            LogLine("RelationshipFix: ped " + ped.Handle
                                + " has no role in the mission profile — skipped "
                                + "(not defaulted to ally/enemy).");
                            continue;
                        }
                        if (ApplyToPed(ped, role))
                        {
                            lock (_fixedHandles)
                            {
                                _fixedHandles.Add(ped.Handle);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogLine("RelationshipFix: ApplyToMissionPeds entry failed: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                LogLine("RelationshipFix: ApplyToMissionPeds failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Clear the once-per-handle set (mission end / party leave, so
        /// handles are re-evaluated next mission). Never throws.
        /// </summary>
        public static void Reset()
        {
            try
            {
                lock (_fixedHandles)
                {
                    _fixedHandles.Clear();
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        /// <summary>How many ped handles have been fixed this mission (diagnostics).</summary>
        public static int FixedCount
        {
            get
            {
                try
                {
                    lock (_fixedHandles)
                    {
                        return _fixedHandles.Count;
                    }
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static string NormalizeRole(string role)
        {
            if (string.IsNullOrEmpty(role))
            {
                return "neutral";
            }
            string r = role.Trim().ToLowerInvariant();
            if (r == "ally" || r == "friend" || r == "friendly" || r == "companion")
            {
                return "ally";
            }
            if (r == "enemy" || r == "hostile" || r == "foe")
            {
                return "enemy";
            }
            return "neutral";
        }

        private static Relationship RelationshipForRole(string normRole)
        {
            if (normRole == "ally")
            {
                return Relationship.Companion;
            }
            if (normRole == "enemy")
            {
                return Relationship.Hate;
            }
            return Relationship.Neutral;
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

        private static void LogLine(string message)
        {
            try
            {
                Action<string> log = Log;
                if (log != null)
                {
                    log(message);
                }
            }
            catch (Exception)
            {
                // Logging must never throw.
            }
        }
    }
}
