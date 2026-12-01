// StorySync v3 — Shared/MissionScripts.cs (shared data, compiled into BOTH DLLs).
//
// All 77 autosplitter story missions (GTAV-AutoSplitter vars.missions),
// mapped to their script names and verified — see research/MAPPING-REPORT.md
// for the method, the per-mission evidence, and what is still unmapped.
// The 13 entries verified by the v2 team (SHARED-MISSION-DESIGN.md §2.2 /
// research/A-mission-start.md §4a) are unchanged and first, followed by
// the 64 entries mapped 2026-12-01 (61 newly mapped + 2 promoted from
// LowerConfidence + 1 corrected).
//
// Method (short version): the game's own mission registry in
// standard_global_init.c func_64/func_66 maps autosplitter mission id ->
// script name (func_66(id, "scriptName", "CODE", ...)); the autosplitter
// vars.missions table maps the same id -> display name; the two were
// joined on id and cross-checked against the decompiled mission scripts
// and the autosplitter cutscene-name list (vars.cutsceneNames). Where a
// join was ambiguous (Bureau Raid approaches, Merryweather Heist
// approaches, Big Score preps, Jewelry preps) the mission scripts
// themselves were read to settle it. Full evidence in MAPPING-REPORT.md.
//
// Corrections found during this mapping (2026-12-01):
//   - The brief's count was wrong: vars.missions has 77 entries, not 69,
//     so 61 missions were unmapped, not 53. (GTA Wiki's "69 story
//     missions" excludes prep/split missions such as Carbine Rifles,
//     Gauntlet A/B/C, Stingers, Driller, Sidetracked, Paleto Score Setup
//     and Military Hardware.)
//   - The old LowerConfidence entry (12, trevor3, "Trevor Philips
//     Industries") was WRONG: func_66 says id 12 = chinese1 and
//     id 64 = trevor3, confirmed by the scripts' intro cutscenes
//     (chinese1.c requests "chinese_1_int", autosplitter "Start TPI";
//     trevor3.c requests "trevor_drive_int", autosplitter "Start Friends
//     Reunited"). It is replaced by (12, chinese1, "Trevor Philips
//     Industries", "Trevor") and (64, trevor3, "Friends Reunited",
//     "Trevor"). The other two LowerConfidence entries (41 franklin1,
//     43 lamar1) were confirmed by their intro cutscenes and promoted,
//     with protagonists filled from GTA Wiki (Hood Safari: Franklin,
//     Trevor; The Long Stretch: Franklin).
//
// Rules enforced by this file:
//   - Unmapped missions are ABSENT, not guessed. Story-shaped scripts
//     with no autosplitter id (finale endings, Michael's family
//     Strangers & Freaks, drf1-5, fbi4_prep3, jewelry_prep1a,
//     jewelry_prep2a) do not appear here — see MAPPING-REPORT.md §6.
//   - Protagonist is the PLAYABLE protagonist(s), e.g. "Michael,
//     Franklin". It is filled only where a source states it; blank ("")
//     means unknown or "any protagonist can do this prep" (the Blitz
//     Play / Big Score prep missions) — never guessed from the script
//     name. Callers must treat blank as "unknown — no protagonist
//     switch".
//   - missionId is the autosplitter id (vars.missions). Unknown = -1
//     (StorySyncEvents.MissionIdUnknown); never invent an id.
//   - Three entries share the script name "finale_heist_prepc"
//     (Gauntlet A/B/C, ids 80/81/82 — the A/B/C assignment rests on
//     the FHPC1/2/3 -> 80/81/82 ordering matching the autosplitter's
//     A/B/C -> 80/81/82 ordering). ByScript("finale_heist_prepc")
//     returns only the first; use ById for Gauntlet missions.
//   - This file is data only: no GTA natives, no RAGECOOP references, so
//     it compiles into the server DLL as well as the client DLL.

using System.Collections.Generic;

namespace StorySync
{
    /// <summary>
    /// One verified (or lower-confidence) story mission: the script name to
    /// pass to START_NEW_SCRIPT, the display name, and the protagonist(s).
    /// Protagonist is the design §2.2 string (e.g. "Michael, Franklin");
    /// use Involves() to test one protagonist — never compare the whole
    /// string for equality.
    /// </summary>
    public sealed class MissionScriptInfo
    {
        public readonly int MissionId;
        public readonly string ScriptName;
        public readonly string DisplayName;
        public readonly string Protagonist;
        public readonly MissionConfidence Confidence;

        public MissionScriptInfo(int missionId, string scriptName, string displayName,
            string protagonist, MissionConfidence confidence)
        {
            MissionId = missionId;
            ScriptName = scriptName;
            DisplayName = displayName;
            Protagonist = protagonist ?? "";
            Confidence = confidence;
        }

        /// <summary>
        /// True when this mission involves the named protagonist
        /// ("Franklin" / "Michael" / "Trevor"). Same substring convention
        /// as CutsceneSync.ResolveFromMap. False when the protagonist is
        /// unknown (blank) — never guess.
        /// </summary>
        public bool Involves(string protagonist)
        {
            if (string.IsNullOrEmpty(protagonist) || string.IsNullOrEmpty(Protagonist))
            {
                return false;
            }
            return Protagonist.IndexOf(protagonist, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    public enum MissionConfidence
    {
        /// <summary>
        /// Verified by the v2 team against the decompiled mission script,
        /// the autosplitter mission-id table, and the cutscene name list.
        /// </summary>
        Verified,

        /// <summary>
        /// Recorded in CUTSCENE-MAP.md from the same procedure but NOT
        /// re-verified. Do not treat as verified; confirm in-game before
        /// relying on it (e.g. before START_NEW_SCRIPT on this name).
        /// </summary>
        LowerConfidence
    }

    public static class MissionScripts
    {
        // The 77 VERIFIED missions: the 13 verified by the v2 team
        // (design §2.2 / research A §4a), then the 64 mapped 2026-12-01
        // in story order (research/MAPPING-REPORT.md).
        public static readonly MissionScriptInfo[] AllVerified = new MissionScriptInfo[]
        {
            new MissionScriptInfo(53, "prologue1", "Prologue", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(0, "armenian1", "Franklin and Lamar", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(1, "armenian2", "Repossession", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(40, "franklin0", "Chop", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(2, "armenian3", "Complications", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(17, "family1", "Father/Son", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(19, "family3", "Marriage Counseling", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(18, "family2", "Daddy's Little Girl", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(44, "lester1", "Friend Request", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(86, "jewelry_setup1", "Casing the Jewel Store", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(90, "jewelry_heist", "The Jewel Store Job", "Michael, Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(62, "trevor1", "Mr. Philips", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(63, "trevor2", "Nervous Ron", "Trevor", MissionConfidence.Verified),
            // Mapped 2026-12-01, in story order.
            new MissionScriptInfo(89, "jewelry_prep1b", "Carbine Rifles", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(41, "franklin1", "Hood Safari", "Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(43, "lamar1", "The Long Stretch", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(12, "chinese1", "Trevor Philips Industries", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(13, "chinese2", "Crystal Maze", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(64, "trevor3", "Friends Reunited", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(20, "family4", "Fame or Shame", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(29, "fbi1", "Dead Man Walking", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(30, "fbi2", "Three's Company", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(31, "fbi3", "By The Book", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(71, "docks_setup", "Scouting the Port", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(72, "docks_prep1", "Minisub", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(73, "docks_prep2b", "Cargobob (Merryweather Heist)", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(74, "docks_heista", "Merryweather Heist (Freighter)", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(75, "docks_heistb", "Merryweather Heist (Offshore)", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(21, "family5", "Did Somebody Say Yoga?", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(3, "assassin_valet", "The Hotel Assassination", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(32, "fbi4_intro", "Blitz Play Intro", "", MissionConfidence.Verified),
            new MissionScriptInfo(33, "fbi4_prep1", "Garbage Truck", "", MissionConfidence.Verified),
            new MissionScriptInfo(34, "fbi4_prep2", "Tow Truck", "", MissionConfidence.Verified),
            new MissionScriptInfo(36, "fbi4_prep4", "Masks", "", MissionConfidence.Verified),
            new MissionScriptInfo(37, "fbi4_prep5", "Boiler Suits", "", MissionConfidence.Verified),
            new MissionScriptInfo(38, "fbi4", "Blitz Play Finale", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(8, "carsteal1", "I Fought The Law", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(9, "carsteal2", "Eye in the Sky", "Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(59, "solomon1", "Mr. Richards", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(45, "martin1", "Caida Libre", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(10, "carsteal3", "Deep Inside", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(14, "exile1", "Minor Turbulence", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(91, "rural_bank_setup", "Paleto Score Setup", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(92, "rural_bank_prep1", "Military Hardware", "", MissionConfidence.Verified),
            new MissionScriptInfo(15, "exile2", "Predator", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(93, "rural_bank_heist", "Paleto Score", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(16, "exile3", "Derailed", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(39, "fbi5a", "Monkey Business", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(65, "trevor4", "Hang Ten", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(76, "finale_heist1", "Surveying the Score", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(46, "michael1", "Bury the Hatchet", "Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(11, "carsteal4", "Pack Man", "Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(47, "michael2", "Fresh Meat", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(66, "agency_heist1", "Cleaning out the Bureau", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(67, "agency_heist2", "Architect's Plans", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(68, "agency_prep1", "Fire Truck (Bureau Raid)", "", MissionConfidence.Verified),
            new MissionScriptInfo(22, "family6", "Reuniting the Family", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(69, "agency_heist3a", "Bureau Raid (Covert)", "Michael, Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(70, "agency_heist3b", "Bureau Raid (Roof)", "Michael, Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(48, "michael3", "The Wrap Up", "Michael, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(42, "franklin2", "Lamar Down", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(60, "solomon2", "Ballad of Rocco", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(61, "solomon3", "Legal Trouble", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(49, "michael4", "Meltdown", "Michael", MissionConfidence.Verified),
            new MissionScriptInfo(77, "finale_heist2_intro", "Big Score Intro", "", MissionConfidence.Verified),
            new MissionScriptInfo(78, "finale_heist_prepa", "Stingers", "", MissionConfidence.Verified),
            new MissionScriptInfo(79, "finale_heist_prepb", "Driller", "", MissionConfidence.Verified),
            new MissionScriptInfo(80, "finale_heist_prepc", "Gauntlet A", "", MissionConfidence.Verified),
            new MissionScriptInfo(81, "finale_heist_prepc", "Gauntlet B", "", MissionConfidence.Verified),
            new MissionScriptInfo(82, "finale_heist_prepc", "Gauntlet C", "", MissionConfidence.Verified),
            new MissionScriptInfo(83, "finale_heist_prepd", "Sidetracked", "", MissionConfidence.Verified),
            new MissionScriptInfo(84, "finale_heist2a", "Big Score (Subtle)", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(85, "finale_heist2b", "Big Score (Obvious)", "Michael, Franklin, Trevor", MissionConfidence.Verified),
            new MissionScriptInfo(4, "assassin_multi", "The Multi-Target Assassination", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(5, "assassin_hooker", "The Vice Assassination", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(6, "assassin_bus", "The Bus Assassination", "Franklin", MissionConfidence.Verified),
            new MissionScriptInfo(7, "assassin_construction", "The Construction Assassination", "Franklin", MissionConfidence.Verified),
        };

        // LOWER-CONFIDENCE mappings: none remain. The 3 entries that were
        // here were all resolved 2026-12-01: (41, franklin1) and
        // (43, lamar1) were confirmed by their intro cutscenes and
        // promoted to Verified above (with protagonists filled); the
        // (12, trevor3) entry was WRONG and is replaced above by
        // (12, chinese1) and (64, trevor3). The array is kept (empty) so
        // the All/ById/ByScript structure is unchanged.
        public static readonly MissionScriptInfo[] LowerConfidence = new MissionScriptInfo[]
        {
        };

        /// <summary>
        /// All 77 entries: the verified ones first, then the (currently
        /// empty) lower-confidence ones. Never iterate this expecting only
        /// verified entries — check Confidence.
        /// </summary>
        public static MissionScriptInfo[] All
        {
            get
            {
                MissionScriptInfo[] all = new MissionScriptInfo[AllVerified.Length + LowerConfidence.Length];
                AllVerified.CopyTo(all, 0);
                LowerConfidence.CopyTo(all, AllVerified.Length);
                return all;
            }
        }

        /// <summary>
        /// Lookup by autosplitter mission id. Returns null when the id is
        /// not in this table — that means "unmapped", not "unknown
        /// mission": the mission exists in the game, we just have no
        /// verified script name for it. Callers must handle null.
        /// </summary>
        public static MissionScriptInfo ById(int missionId)
        {
            if (missionId < 0)
            {
                return null;
            }
            foreach (MissionScriptInfo m in All)
            {
                if (m.MissionId == missionId)
                {
                    return m;
                }
            }
            return null;
        }

        /// <summary>
        /// Lookup by script name (case-insensitive — script names are
        /// lowercase by convention, but never assume the caller got the
        /// case right). Returns null when the name is not in this table.
        /// </summary>
        public static MissionScriptInfo ByScript(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName))
            {
                return null;
            }
            foreach (MissionScriptInfo m in All)
            {
                if (string.Equals(m.ScriptName, scriptName, System.StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
            }
            return null;
        }
    }
}
