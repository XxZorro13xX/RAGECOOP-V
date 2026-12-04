// StorySync v4 — per-mission parallel-mode profiles (shared data).
//
// DATA ONLY: no GTA types, no RAGECOOP references, so this file compiles
// into BOTH DLLs (linked from each .csproj, like MissionScripts.cs).
// Use three floats for coords, never Vector3.
//
// Shape: the PROFILING-REPORT §7 template
// (~/workspace/gta-mc-server/docs/research/PROFILING-REPORT.md),
// adapted for parallel mode (FULL-INTEGRATION-RESEARCH.md §7):
// instead of save-seed writes, a parallel profile records what the
// client needs to run a second live instance in step with the host's:
// the offset/shadow rules per entity, the checkpoint list the director
// re-syncs on, the car-choice global, and the pass/fail record the
// instance writes for itself (each instance writes its OWN pass —
// the server never writes these globals for a client).
//
// Claim tags, as in the research docs: VERIFIED = read in the cited
// decompiled script at the cited line; UNVERIFIED = gameplay inference
// or a value that still needs a Windows test. Every UNVERIFIED value
// is flagged in a comment AND in the profile's Notes field — never
// silently presented as verified.
//
// Conventions:
//   - AutosplitterId is the story-mission id, -1 for S&F missions.
//   - FreaksId is the S&F table index (Global_114050 index, 0-62),
//     -1 for story missions.
//   - CarChoiceGlobal is the global holding the vehicle choice, -1
//     when the mission offers no choice.
//   - Pass/fail record: story missions use the slot table
//     (SlotTableGlobal 93213: SlotTableBit 4 = passed, FailSlotBit 5
//     = failed; FlowGlobal 102486 = 9/10 on fail, .f_2 = checkpoint
//     index). S&F missions use the packed-stat bool (PackedStatBool)
//     + Global_80586 bit 1, in SfTableGlobal 114050 at SfTableIndex;
//     SfFailField "f_6" is the FAIL marker — NEVER set it on a pass.
//     A field value of -1 (or "" for strings) means "not applicable
//     to this mission class".
//   - TriggerCoords (0, 0, 0) means the mission has NO map trigger
//     (tonya3/tonya4 start by phone call) — see Notes.
//   - Checkpoints empty means the mission has no NAMED checkpoints
//     (tonya stage machine only) — the director cannot checkpoint-
//     resync it; fail propagation is the only re-sync lever.
//   - TowJobId is the shared tow-job table index
//     (Global_114963.f_19982), -1 when the mission takes the job
//     dynamically (tonya4: carried in .f_9 from the previous tow).
//   - ActivityId is the func_209 stats-table id (tonya1 only: 103);
//     -1 means the mission writes NO stats-table activity record
//     (VERIFIED: zero Global_10205 writes in tonya2-tonya5).

using System;

namespace StorySync
{
    /// <summary>
    /// One parallel-mode profile: everything the client needs to run
    /// a second live instance of this mission in step with the host's,
    /// and everything the director needs to judge lag. See the header
    /// comment for the field conventions and claim tags.
    /// </summary>
    public sealed class MissionProfile
    {
        public readonly string ScriptName;
        public readonly string DisplayName;
        public readonly string Protagonist;
        public readonly string Class; // "Story" or "S&F"
        public readonly int AutosplitterId;
        public readonly int FreaksId;
        public readonly float TriggerX;
        public readonly float TriggerY;
        public readonly float TriggerZ;
        public readonly string[] Cutscenes;
        public readonly string[] Checkpoints;
        public readonly int CarChoiceGlobal;
        public readonly string[] OffsetModels;
        public readonly string[] ShadowPedModels;
        public readonly string[] ShadowVehicleModels;
        // Pass record (one class's fields apply; the other's are -1).
        public readonly int SlotTableBit;
        public readonly int SlotTableGlobal;
        public readonly int PackedStatBool;
        public readonly int SfTableGlobal;
        public readonly int SfTableIndex;
        // Fail record (one class's fields apply; the other's are -1/"").
        public readonly int FailSlotBit;
        public readonly int FlowGlobal;
        public readonly string SfFailField;
        public readonly string PassFunction;
        public readonly string FailFunction;
        public readonly string[] NeverWrite;
        // Towing (S&F tonya series only; -1 / 0,0,0 when not a tow).
        public readonly int TowJobId;
        public readonly float TowTruckX;
        public readonly float TowTruckY;
        public readonly float TowTruckZ;
        public readonly int ActivityId;
        public readonly string AttachedTargetCarRule;
        public readonly string Notes;

        public MissionProfile(
            string scriptName, string displayName, string protagonist, string missionClass,
            int autosplitterId, int freaksId,
            float triggerX, float triggerY, float triggerZ,
            string[] cutscenes, string[] checkpoints, int carChoiceGlobal,
            string[] offsetModels, string[] shadowPedModels, string[] shadowVehicleModels,
            int slotTableBit, int slotTableGlobal,
            int packedStatBool, int sfTableGlobal, int sfTableIndex,
            int failSlotBit, int flowGlobal, string sfFailField,
            string passFunction, string failFunction, string[] neverWrite,
            int towJobId, float towTruckX, float towTruckY, float towTruckZ,
            int activityId, string attachedTargetCarRule, string notes)
        {
            ScriptName = scriptName;
            DisplayName = displayName;
            Protagonist = protagonist;
            Class = missionClass;
            AutosplitterId = autosplitterId;
            FreaksId = freaksId;
            TriggerX = triggerX;
            TriggerY = triggerY;
            TriggerZ = triggerZ;
            Cutscenes = cutscenes ?? new string[0];
            Checkpoints = checkpoints ?? new string[0];
            CarChoiceGlobal = carChoiceGlobal;
            OffsetModels = offsetModels ?? new string[0];
            ShadowPedModels = shadowPedModels ?? new string[0];
            ShadowVehicleModels = shadowVehicleModels ?? new string[0];
            SlotTableBit = slotTableBit;
            SlotTableGlobal = slotTableGlobal;
            PackedStatBool = packedStatBool;
            SfTableGlobal = sfTableGlobal;
            SfTableIndex = sfTableIndex;
            FailSlotBit = failSlotBit;
            FlowGlobal = flowGlobal;
            SfFailField = sfFailField ?? "";
            PassFunction = passFunction ?? "";
            FailFunction = failFunction ?? "";
            NeverWrite = neverWrite ?? new string[0];
            TowJobId = towJobId;
            TowTruckX = towTruckX;
            TowTruckY = towTruckY;
            TowTruckZ = towTruckZ;
            ActivityId = activityId;
            AttachedTargetCarRule = attachedTargetCarRule ?? "";
            Notes = notes ?? "";
        }
    }

    public static class MissionProfiles
    {
        // The parallel profiles, in play order: armenian1 first, then
        // the towing series tonya1-tonya5. Only these six missions have
        // parallel profiles — HasParallelProfile() is false for every
        // other script name, and the client must fall back to ghost
        // mode (v3) or host-only there.
        public static readonly MissionProfile[] All = new MissionProfile[]
        {
            // ---- armenian1 ("Franklin and Lamar") — Story, id 0 ----
            // Sources: research/D-armenian1.md (stage machine 0-11,
            // spawn inventory, pass/fail globals, checkpoint names);
            // PROFILING-REPORT §7.2 (trigger-table index 162, pass
            // function func_4 -> func_5, side effects).
            new MissionProfile(
                "armenian1", "Franklin and Lamar", "Franklin", "Story",
                0, -1,
                -34.0914f, -1095.22f, 25.4223f, // Simeon's dealership (trigger-table 162)
                new string[] { "armenian_1_int", "armenian_1_mcs_1", "arm_1_mcs_2_concat" },
                new string[] { "CHOOSE_CAR", "CHASE_MID_POINT", "LOSE_COPS", "GO_TO_HOUSE" },
                98895, // car choice global (re-read on restart, armenian1.c:40909)
                // Offset (player-driven, re-applied every tick — the
                // script teleports the repo cars at stage boundaries):
                // ninef2 + rapidgt2 (VERIFIED, joaat in armenian1.c)
                // + Franklin's car. "buffalo" is UNVERIFIED — the model
                // comes from a global table (func_291/func_289), not
                // resolvable from armenian1.c alone; gameplay says
                // white Bravado Buffalo (D-armenian1 §2, V3).
                new string[] { "ninef2", "rapidgt2", "buffalo" },
                // Shadow (hidden, kept alive, never deleted/moved):
                // Lamar / Simeon / Jimmy model names are UNVERIFIED as
                // hashes — they come from Global_2349[19/18/14], a
                // global table, not the script file (D-armenian1 §7).
                // s_m_y_cop_01 is VERIFIED (created inside the police3).
                new string[] { "ig_lamardavis", "ig_simeonyetarian", "ig_jimmydesanta", "s_m_y_cop_01" },
                // Recording-driven police chase car: shadow, never move.
                new string[] { "police3" },
                4, 93213,           // pass: slot-table bit 4
                -1, -1, -1,         // no packed-stat record (story)
                5, 102486, "",      // fail: slot-table bit 5; flow 9/10, .f_2 = checkpoint
                "func_4", "func_888",
                new string[] { "Global_114963", "Global_93213 (other slots)", "Global_102525 (except f_10++)" },
                -1, 0f, 0f, 0f, -1, "",
                "CarChoiceGlobal 98895: the exact VALUES are UNVERIFIED in-game — " +
                "writing it pre-choice to steer the pick is NEEDS-WINDOWS-TEST " +
                "(FULL-INTEGRATION-RESEARCH.md §7.5). Stage variable iLocal_3152 " +
                "is a script local — unobservable; the director uses blip " +
                "signatures + this checkpoint list only. Simeon/Jimmy are " +
                "shadowed here per the v4 task; D-armenian1 §3 said 'leave " +
                "alone' (showroom-only, ~1 min) — the shadow list wins, the " +
                "difference is cosmetic either way."),

            // ---- tonya1 ("Pulling Favors") — S&F, index 58 ----
            // Sources: PROFILING-REPORT §2 + §7.3 (VERIFIED in tonya1.c).
            new MissionProfile(
                "tonya1", "Pulling Favors", "Franklin", "S&F",
                -1, 58,
                -14.39f, -1472.69f, 29.58f, // func_166 case 58; blip 66; Tonya outside the liquor store
                new string[] { "tonya_mcs_1" },
                new string[0], // no named checkpoints — stage machine only
                -1, // no car choice
                new string[] { "towtruck" }, // player-driven tow truck: offset
                new string[] { "ig_tonya" }, // VERIFIED: joaat("ig_tonya"), tonya1.c:1095
                new string[0], // no recording-driven vehicles
                -1, -1,             // no slot-table record (S&F)
                1099, 114050, 58,   // pass: packed-stat bool 1099 (891 + 208) + Global_80586 bit 1
                -1, 102486, "f_6",  // fail: SfFailField f_6 = 1 (func_749); flow .f_1 = activity index
                "func_5", "func_749",
                new string[] { "Global_114963", "Global_93213", "Global_80602", "Global_80603", "Global_114050[58].f_6", "Global_102525 (except f_10++)" },
                12, 401.637f, -1633.3f, 28.2928f, // tow job 12; truck spawn = impound delivery point
                103, // func_209(103, 1, 1) stats-table activity id (tonya1.c:1286)
                "DO NOT offset the attached target car — tow attachment is " +
                "engine-side (no ATTACH_VEHICLE_TO_TOW_TRUCK in the file; " +
                "script only polls IS_VEHICLE_ATTACHED_TO_TOW_TRUCK). The " +
                "target car moves with the tow truck; offsetting or " +
                "shadowing it would fight the attach.",
                "S&F index 58 confirmed three ways (PROFILING-REPORT §2.2). " +
                "Tow-truck spawn (401.637, -1633.3, 28.2928) is the impound " +
                "lot and also the delivery point (blip at the same coords, " +
                "tonya1.c:53373). Target-car PICKUP coords are NOT statically " +
                "resolvable from tonya1.c: they come from the shared tow-job " +
                "table (Global_114963.f_19982, job 12) via the 17-scene " +
                "Local_1930 table — the client must read the pickup live " +
                "(blip/entity), not from this profile. Next mission: tonya2 " +
                "(S&F 59)."),

            // ---- tonya2 ("Pulling Another Favor") — S&F, index 59 ----
            // VERIFIED in tonya2.c (59,682 lines) — read 2026-12-03 for v4.
            // Same shared S&F completion function (func_6) as tonya1.
            new MissionProfile(
                "tonya2", "Pulling Another Favor", "Franklin", "S&F",
                -1, 59,
                -14.39f, -1472.69f, 29.58f, // func_166 case 59; blip 388; call script ambient_Tonya
                new string[] { "tonya_mcs_2" },
                new string[0], // no named checkpoints
                -1,
                new string[] { "towtruck" },
                new string[] { "ig_tonya" }, // VERIFIED: joaat("ig_tonya"), tonya2.c:1095
                new string[0],
                -1, -1,
                1100, 114050, 59,   // pass: packed-stat bool 1100 (891 + 209); func_6(209, 1), tonya2.c:1287
                -1, 102486, "f_6",  // fail: func_749, tonya2.c:59366; f_6 = 1 at :58927/:59223
                "func_5", "func_749",
                new string[] { "Global_114963", "Global_93213", "Global_80602", "Global_80603", "Global_114050[59].f_6", "Global_102525 (except f_10++)" },
                18, 401.637f, -1633.3f, 28.2928f, // tow job 18 (tonya2.c:1111); same impound
                -1, // NO stats-table activity write — VERIFIED: zero
                     // Global_10205 writes in tonya2.c (unlike tonya1's 103).
                     // func_5 calls func_6(209, 1) only, then starts ambient_TonyaCall2.
                "DO NOT offset the attached target car — engine-side attach, " +
                "moves with the tow truck (same rule as tonya1).",
                "S&F index 59 = func_166 case 59. Entry does NOT call " +
                "func_724(N) with a literal (unlike tonya1's func_724(58)) — " +
                "the index is confirmed by the func_166 case + func_6(209, 1) " +
                "pass arg only. Target-car pickup coords: same shared " +
                "tow-job table as tonya1 (job 18), not statically resolvable " +
                "from the file. Next mission: tonya3 (S&F 60)."),

            // ---- tonya3 ("Pulling Favors Again") — S&F, index 60 ----
            // VERIFIED in tonya3.c (57,377 lines) — read 2026-12-03 for v4.
            new MissionProfile(
                "tonya3", "Pulling Favors Again", "Franklin", "S&F",
                -1, 60,
                0f, 0f, 0f, // NO map trigger: func_166 case 60 has coords
                            // (0, 0, 0), no blip, no call script — phone-call start.
                new string[0], // NO cutscene — zero REQUEST_CUTSCENE in tonya3.c
                new string[0], // no named checkpoints
                -1,
                new string[] { "towtruck" },
                new string[0], // NO Tonya ped: zero "ig_tonya" in tonya3.c —
                                // Tonya only phones; the driver peds come from
                                // the tow-job data (uLocal_2789).
                new string[0],
                -1, -1,
                1101, 114050, 60,   // pass: packed-stat bool 1101 (891 + 210); func_6(210, 1), tonya3.c:1312
                -1, 102486, "f_6",  // fail: Global_114050[60].f_6 = 1 at tonya3.c:56678/:56974
                "func_5", "func_674", // fail handler is func_674 (tonya3.c:1291), NOT func_749
                new string[] { "Global_114963", "Global_93213", "Global_80602", "Global_80603", "Global_114050[60].f_6", "Global_102525 (except f_10++)" },
                51, 401.637f, -1633.3f, 28.2928f, // tow job 51 at entry (tonya3.c:1132); same impound
                -1, // NO stats-table activity write (zero Global_10205 writes)
                "DO NOT offset the attached target car — engine-side attach, " +
                "moves with the tow truck (same rule as tonya1).",
                "S&F index 60 = func_166 case 60. Entry job logic is " +
                "dynamic: iLocal_2664 = 51, then (tonya3.c:1197-1211) it " +
                "may take Global_114963.f_19982.f_9 or fall back to 28 — " +
                "the pickup is the job-51 tow unless a previous tow left " +
                "f_9 set. No cutscene and no Tonya ped: the client must " +
                "NOT expect a tonya_mcs_* broadcast or a Tonya entity for " +
                "this mission. Tow-truck spawn is the same impound, but " +
                "note tonya3.c:53305 also spawns via Local_2591 (a second " +
                "truck position when the player is already at the impound). " +
                "Next mission: tonya4 (S&F 61)."),

            // ---- tonya4 ("Still Pulling Favors") — S&F, index 61 ----
            // VERIFIED in tonya4.c (57,328 lines) — read 2026-12-03 for v4.
            new MissionProfile(
                "tonya4", "Still Pulling Favors", "Franklin", "S&F",
                -1, 61,
                0f, 0f, 0f, // NO map trigger: func_166 case 61 has coords
                            // (0, 0, 0), no blip, no call script — phone-call start.
                new string[0], // NO cutscene — zero REQUEST_CUTSCENE in tonya4.c
                new string[0], // no named checkpoints
                -1,
                new string[] { "towtruck" },
                new string[0], // NO Tonya ped: zero "ig_tonya" in tonya4.c (phone only)
                new string[0],
                -1, -1,
                1102, 114050, 61,   // pass: packed-stat bool 1102 (891 + 211); func_6(211, 1), tonya4.c:1284
                -1, 102486, "f_6",  // fail: Global_114050[61].f_6 = 1 at tonya4.c:56629/:56925
                "func_5", "func_673", // fail handler is func_673 (tonya4.c:56880), NOT func_749
                new string[] { "Global_114963", "Global_93213", "Global_80602", "Global_80603", "Global_114050[61].f_6", "Global_102525 (except f_10++)" },
                -1, 401.637f, -1633.3f, 28.2928f, // tow job DYNAMIC: tonya4.c never
                     // assigns iLocal_2664 a literal — it comes from
                     // Global_114963.f_19982.f_9 (carried from tonya3)
                     // or the func_551 random pick. -1 = "not fixed".
                -1, // NO stats-table activity write (zero Global_10205 writes)
                "DO NOT offset the attached target car — engine-side attach, " +
                "moves with the tow truck (same rule as tonya1).",
                "S&F index 61 = func_166 case 61. No cutscene, no Tonya " +
                "ped, no fixed tow job — the pickup depends on the " +
                "carried-over f_9 job index, so the client must read the " +
                "pickup live. Same impound truck spawn. Next mission: " +
                "tonya5 (S&F 62)."),

            // ---- tonya5 ("Pulling One Last Favor") — S&F, index 62 ----
            // VERIFIED in tonya5.c (59,508 lines) — read 2026-12-03 for v4.
            new MissionProfile(
                "tonya5", "Pulling One Last Favor", "Franklin", "S&F",
                -1, 62,
                -14.39f, -1472.69f, 29.58f, // func_166 case 62; blip 388; same coords as tonya1/2
                new string[] { "tonya_mcs_3" },
                new string[0], // no named checkpoints
                -1,
                new string[] { "towtruck" },
                new string[] { "ig_tonya" }, // VERIFIED: joaat("ig_tonya"), tonya5.c:1094
                new string[0],
                -1, -1,
                1103, 114050, 62,   // pass: packed-stat bool 1103 (891 + 212); func_6(212, 1), tonya5.c:1286
                -1, 102486, "f_6",  // fail: func_749, tonya5.c:59364; f_6 = 1 at :58925/:59221
                "func_5", "func_749",
                new string[] { "Global_114963", "Global_93213", "Global_80602", "Global_80603", "Global_114050[62].f_6", "Global_102525 (except f_10++)" },
                52, 401.637f, -1633.3f, 28.2928f, // tow job 52 (tonya5.c:1109); same impound
                -1, // NO stats-table activity write (zero Global_10205 writes).
                     // func_5 also starts ambient_TonyaCall5 after the pass.
                "DO NOT offset the attached target car — engine-side attach, " +
                "moves with the tow truck (same rule as tonya1).",
                "S&F index 62 = func_166 case 62 (next id -1: last in the " +
                "series). Cutscene tonya_mcs_3 (tonya5.c:53923). The 17-scene " +
                "Local_1930 tow-scene table is byte-identical in all five " +
                "tonya files — the scenes are shared; only the job index " +
                "differs per mission. Target-car pickup coords: shared " +
                "tow-job table (job 52), not statically resolvable from " +
                "the file."),
        };

        /// <summary>
        /// Lookup by script name (case-insensitive — script names are
        /// lowercase by convention, but never assume the caller got the
        /// case right). Returns null when the mission has no parallel
        /// profile — the client must fall back to ghost mode (v3) or
        /// host-only there. This is SEPARATE from MissionScripts.ById:
        /// S&F missions have no autosplitter story id, and ByScript
        /// here answers "can this mission run in parallel?" only.
        /// </summary>
        public static MissionProfile ByScript(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName))
            {
                return null;
            }
            foreach (MissionProfile p in All)
            {
                if (string.Equals(p.ScriptName, scriptName, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            return null;
        }

        /// <summary>
        /// True when a parallel profile exists for this script name —
        /// i.e. the client may offer parallel mode for it (and the host
        /// reports parallelCapable = 1 for it). False for every other
        /// mission, including all story missions not yet profiled.
        /// </summary>
        public static bool HasParallelProfile(string scriptName)
        {
            return ByScript(scriptName) != null;
        }
    }
}
