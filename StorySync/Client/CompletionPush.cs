// StorySync v3 — CompletionPush (client side, cosmetic-only stat push).
//
// DISPLAY-ONLY. This file does NOT unlock the next mission, does NOT
// advance story progression, and does NOT write a per-mission completion
// flag — because no such flag exists to write (research/C-completion-push.md
// §2: mission unlocking is driven by the mission scripts' own saved state —
// script globals in the save file — not by stats, and spstatssetup.xml
// contains no per-mission completion stat; the MS_* stats are gold-medal
// challenge metrics, not completion flags). Everything here changes pause-
// menu numbers only. Every public method carries that warning in its XML
// comment, and the in-game notification says it too.
//
// What it does, on an extended MissionEnded with passed == PassedPassed
// (design §5.3), ONLY when Enabled is true (opt-in, off by default):
//   1. STAT_GET_INT / STAT_SET_INT(save: true) for MISSIONS_PASSED and
//      PERCENT_STORY_MISSIONS (+1 each), and STAT_SET_GXT_LABEL for
//      LAST_MISSION_NAME / SP_LAST_MISSION_NAME.
//   2. Optionally STAT_SAVE + a polled STAT_SAVE_PENDING wait (driven by
//      Tick() — never blocking).
//   3. Direct achievement award via GIVE_ACHIEVEMENT_TO_PLAYER, data-driven
//      through an (EMPTY) verified index table: no verified index is shipped,
//      so it does nothing until a mapping is verified (research C §7 T5).
//
// Per-protagonist: MISSIONS_PASSED / LAST_MISSION_NAME are per-character
// stats (characterStat="true" in spstatssetup.xml), so the push applies to
// the CURRENT protagonist's slot — the game applies stat writes to the
// current character. The protagonist is resolved at push time for the
// notification only; nothing here hardcodes Franklin, Michael, or Trevor.
//
// Native hashes (all VERIFIED-HERE, research C §1, re-verified by reflection
// against bundled SHVDN3 3.7.0.188 on 2026-12-01 — see PROTOTYPE.md):
//   STAT_GET_INT 0x767FBC2AC802EF3D, STAT_SET_INT 0xB3271D7AB655B441,
//   STAT_SET_GXT_LABEL 0x17695002FD8B2AE0, STAT_SAVE 0xE07BCA305B82D2FD,
//   STAT_SAVE_PENDING 0x7D3A583856F2C5AC,
//   HAS_ACHIEVEMENT_BEEN_PASSED 0x867365E111A3B6EB,
//   GIVE_ACHIEVEMENT_TO_PLAYER 0xBEC7076D64130195.
// Signatures per the LCPDFR native DB (SOURCED-WEB, research C §1/§4):
//   STAT_GET_INT(Hash, int*) -> BOOL; STAT_SET_INT(Hash, int, BOOL) -> BOOL;
//   STAT_SAVE(int, BOOL, int, Any) -> BOOL — parameter meanings in SP are
//   undocumented; the (0, true, 0, 0) call used here is research C §7 T2's
//   first variant, NEEDS-WINDOWS-TEST. Calls go through Function.Call with
//   the stat name hashed via Game.GenerateHash (joaat) — there is no SHVDN3
//   Stats/Achievement wrapper class (research C §1).
//
// C# 7.3, net48 (matches StorySync.Client). Tick() never throws.

using GTA;
using GTA.Native;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public sealed class CompletionPush
    {
        // ---- Stat names (SOURCED-WEB — Rockstar's common.rpf/data/
        // spstatssetup.xml, research C §2). Names only; no values invented.
        private const string StatMissionsPassed = "MISSIONS_PASSED";
        private const string StatPercentStoryMissions = "PERCENT_STORY_MISSIONS";
        private const string StatLastMissionName = "LAST_MISSION_NAME";
        private const string StatSpLastMissionName = "SP_LAST_MISSION_NAME";

        // How long to wait for STAT_SAVE_PENDING() == false after STAT_SAVE.
        private const int SaveWaitTimeoutMs = 5000;

        // ---- Verified achievement index table (research C §3, §7 T5) ----
        // EMPTY BY DESIGN. The index -> achievement-name mapping is NOT
        // verified: do not guess that e.g. index N is "To Live or Die in
        // Los Santos". An entry may only be added here after it is verified
        // from decompiled scripts that call GIVE_ACHIEVEMENT_TO_PLAYER with
        // that constant, plus a Windows pop check. Until then
        // TryAwardAchievementForMission always returns false and awards
        // nothing. Most story missions have no achievement of their own;
        // only milestones (e.g. the finale) do.
        private static readonly Dictionary<int, int> VerifiedMissionAchievements =
            new Dictionary<int, int>
            {
                // missionId -> achievement index. Intentionally empty.
            };

        private readonly Action<string> _log;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        private bool _stopped;

        // STAT_SAVE wait state (driven by Tick(), never blocking).
        private bool _savePending;
        private int _saveStartedGameTime;
        private string _saveMissionDisplayName = "";

        /// <summary>
        /// Opt-in master switch. OFF by default: the cosmetic push never
        /// runs unless the player (or a future setting) enables it.
        /// </summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// Also call STAT_SAVE after the stat writes and wait on
        /// STAT_SAVE_PENDING. Off by default: STAT_SET_INT(save: true) is
        /// meant to persist on its own (research C §4), and STAT_SAVE's
        /// parameter meanings in single-player are undocumented
        /// (NEEDS-WINDOWS-TEST, research C §7 T2).
        /// </summary>
        public bool SaveAfterPush { get; set; }

        public CompletionPush(Action<string> log)
        {
            _log = log ?? delegate (string s) { };
        }

        public void Stop()
        {
            _stopped = true;
            _savePending = false;
        }

        /// <summary>
        /// DISPLAY-ONLY — does NOT unlock the next mission and does NOT
        /// advance story progression. Bumps the cosmetic counters
        /// (MISSIONS_PASSED, PERCENT_STORY_MISSIONS) by 1 and sets the
        /// last-mission labels for the CURRENT protagonist's stat slot.
        /// Runs only when Enabled is true and passedState ==
        /// StorySyncEvents.PassedPassed. On an unconfirmed pass (unknown /
        /// failed) it does nothing — the push must not run on a pass that
        /// was never confirmed (design §5.3).
        /// Never throws. Call from the script thread (Tick / QueueAction).
        /// </summary>
        public bool TryPushCompletion(int missionId, string displayName, int passedState)
        {
            if (_stopped || !Enabled)
            {
                return false;
            }
            if (passedState != StorySyncEvents.PassedPassed)
            {
                // Unknown or failed pass: never push on an unconfirmed pass.
                return false;
            }

            string protagonist = CutsceneSync.ResolveCurrentProtagonist();
            string name = string.IsNullOrEmpty(displayName) ? ("mission " + missionId) : displayName;

            bool ok = true;
            ok = IncrementStat(StatMissionsPassed) && ok;
            ok = IncrementStat(StatPercentStoryMissions) && ok;
            ok = SetLabelStat(StatLastMissionName, name) && ok;
            ok = SetLabelStat(StatSpLastMissionName, name) && ok;

            if (SaveAfterPush && ok)
            {
                BeginSaveWait(name);
            }

            Log("CompletionPush: cosmetic-only push for '" + name + "'"
                + (string.IsNullOrEmpty(protagonist) ? "" : " (" + protagonist + ")")
                + (ok ? " applied." : " PARTIALLY FAILED — see log.")
                + " Display-only: your next mission is NOT unlocked.");
            Notify("~y~StorySync:~s~ Marked '" + name + "' complete in your stats."
                + " Your next mission is NOT unlocked — play it yourself or wait for the host.");
            return ok;
        }

        /// <summary>
        /// DISPLAY-ONLY — does NOT unlock the next mission and does NOT
        /// advance story progression. Awards the platform achievement for
        /// a milestone mission (e.g. the finale) via
        /// GIVE_ACHIEVEMENT_TO_PLAYER, looked up in the verified index
        /// table. That table is EMPTY (no index is verified), so this
        /// method currently does nothing and returns false for every
        /// mission. It will only award once an index is verified
        /// (research C §7 T5) and added to VerifiedMissionAchievements.
        /// Awarding the platform achievement does not advance in-game
        /// story. Never throws.
        /// </summary>
        public bool TryAwardAchievementForMission(int missionId)
        {
            if (_stopped || !Enabled)
            {
                return false;
            }
            int achievementId;
            if (!VerifiedMissionAchievements.TryGetValue(missionId, out achievementId))
            {
                Log("CompletionPush: no verified achievement index for mission "
                    + missionId + " — nothing awarded (mapping unverified, research C §7 T5).");
                return false;
            }
            return TryAwardAchievement(achievementId);
        }

        /// <summary>
        /// DISPLAY-ONLY — does NOT unlock the next mission. Raw award path:
        /// checks HAS_ACHIEVEMENT_BEEN_PASSED first, then calls
        /// GIVE_ACHIEVEMENT_TO_PLAYER(achievementId). Private: only
        /// reachable through the verified index table above, so no caller
        /// can award by guessing an index. Whether the Steam/Rockstar pop
        /// appears for a script-initiated award on Legacy PC is
        /// NEEDS-WINDOWS-TEST (research C §7 T5). Never throws.
        /// </summary>
        private bool TryAwardAchievement(int achievementId)
        {
            try
            {
                // VERIFIED-HERE, research C §1:
                // HAS_ACHIEVEMENT_BEEN_PASSED 0x867365E111A3B6EB.
                bool alreadyPassed = false;
                try
                {
                    alreadyPassed = Function.Call<bool>(Hash.HAS_ACHIEVEMENT_BEEN_PASSED, achievementId);
                }
                catch (Exception ex)
                {
                    LogOnce("haspassed", "CompletionPush: HAS_ACHIEVEMENT_BEEN_PASSED failed: " + ex.Message);
                    return false;
                }
                if (alreadyPassed)
                {
                    Log("CompletionPush: achievement " + achievementId + " already passed — not re-awarding.");
                    return true;
                }
                // VERIFIED-HERE, research C §1:
                // GIVE_ACHIEVEMENT_TO_PLAYER 0xBEC7076D64130195.
                bool awarded = Function.Call<bool>(Hash.GIVE_ACHIEVEMENT_TO_PLAYER, achievementId);
                Log("CompletionPush: GIVE_ACHIEVEMENT_TO_PLAYER(" + achievementId + ") returned " + awarded + ".");
                return awarded;
            }
            catch (Exception ex)
            {
                LogOnce("award", "CompletionPush: award failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Runs on the script thread (MissionSyncClient.OnTick, via the
        /// v3 wiring). Drives the STAT_SAVE_PENDING wait started by
        /// BeginSaveWait. Never throws.
        /// </summary>
        public void Tick()
        {
            if (_stopped || !_savePending)
            {
                return;
            }
            try
            {
                bool pending = true;
                try
                {
                    // VERIFIED-HERE, research C §1:
                    // STAT_SAVE_PENDING 0x7D3A583856F2C5AC.
                    pending = Function.Call<bool>(Hash.STAT_SAVE_PENDING);
                }
                catch (Exception ex)
                {
                    LogOnce("savepending", "CompletionPush: STAT_SAVE_PENDING failed: " + ex.Message);
                    _savePending = false;
                    return;
                }
                if (!pending)
                {
                    _savePending = false;
                    Log("CompletionPush: STAT_SAVE finished for '" + _saveMissionDisplayName + "'.");
                    return;
                }
                if (ElapsedMs(Game.GameTime, _saveStartedGameTime) >= SaveWaitTimeoutMs)
                {
                    _savePending = false;
                    Log("CompletionPush: STAT_SAVE still pending after " + SaveWaitTimeoutMs
                        + "ms for '" + _saveMissionDisplayName + "' — giving up the wait (stats may still save via STAT_SET_INT).");
                }
            }
            catch (Exception ex)
            {
                LogOnce("tick", "CompletionPush: Tick failed: " + ex.Message);
                _savePending = false;
            }
        }

        // ------------------------------------------------------------------
        // Stat helpers (script thread). Never throw.
        // ------------------------------------------------------------------

        private bool IncrementStat(string statName)
        {
            int current;
            if (!TryGetStatInt(statName, out current))
            {
                return false;
            }
            // VERIFIED-HERE, research C §1: STAT_SET_INT 0xB3271D7AB655B441.
            // Signature (SOURCED-WEB, LCPDFR): BOOL STAT_SET_INT(Hash, int, BOOL save).
            try
            {
                bool ok = Function.Call<bool>(Hash.STAT_SET_INT,
                    Game.GenerateHash(statName), current + 1, true);
                if (!ok)
                {
                    LogOnce("set-" + statName, "CompletionPush: STAT_SET_INT(" + statName + ") returned false.");
                }
                return ok;
            }
            catch (Exception ex)
            {
                LogOnce("set-" + statName, "CompletionPush: STAT_SET_INT(" + statName + ") failed: " + ex.Message);
                return false;
            }
        }

        private bool TryGetStatInt(string statName, out int value)
        {
            value = 0;
            OutputArgument outValue = null;
            try
            {
                outValue = new OutputArgument();
                // VERIFIED-HERE, research C §1: STAT_GET_INT 0x767FBC2AC802EF3D.
                // Signature (SOURCED-WEB, LCPDFR): BOOL STAT_GET_INT(Hash, int*).
                bool ok = Function.Call<bool>(Hash.STAT_GET_INT,
                    Game.GenerateHash(statName), outValue);
                if (!ok)
                {
                    LogOnce("get-" + statName, "CompletionPush: STAT_GET_INT(" + statName + ") returned false.");
                    return false;
                }
                value = outValue.GetResult<int>();
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("get-" + statName, "CompletionPush: STAT_GET_INT(" + statName + ") failed: " + ex.Message);
                return false;
            }
            finally
            {
                try { if (outValue != null) outValue.Dispose(); } catch (Exception) { /* ignore */ }
            }
        }

        private bool SetLabelStat(string statName, string label)
        {
            try
            {
                // VERIFIED-HERE, research C §1: STAT_SET_GXT_LABEL 0x17695002FD8B2AE0.
                // Signature (SOURCED-WEB, native DB): void STAT_SET_GXT_LABEL(Hash, const char*).
                // The label is the mission display name; whether the game shows it
                // verbatim or needs a GXT key is NEEDS-WINDOWS-TEST (research C §7 T1/T6).
                Function.Call(Hash.STAT_SET_GXT_LABEL, Game.GenerateHash(statName), label ?? "");
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("label-" + statName, "CompletionPush: STAT_SET_GXT_LABEL(" + statName + ") failed: " + ex.Message);
                return false;
            }
        }

        private void BeginSaveWait(string missionDisplayName)
        {
            try
            {
                // VERIFIED-HERE, research C §1: STAT_SAVE 0xE07BCA305B82D2FD.
                // Signature (SOURCED-WEB, LCPDFR): BOOL STAT_SAVE(int, BOOL, int, Any).
                // Parameter meanings in SP are undocumented; (0, true, 0, 0) is
                // research C §7 T2's first variant — NEEDS-WINDOWS-TEST.
                bool ok = Function.Call<bool>(Hash.STAT_SAVE, 0, true, 0, 0);
                if (!ok)
                {
                    Log("CompletionPush: STAT_SAVE returned false for '" + missionDisplayName + "'.");
                    return;
                }
                _saveMissionDisplayName = missionDisplayName;
                _saveStartedGameTime = Game.GameTime;
                _savePending = true;
            }
            catch (Exception ex)
            {
                LogOnce("save", "CompletionPush: STAT_SAVE failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static int ElapsedMs(int now, int since)
        {
            int elapsed = now - since;
            if (elapsed < 0)
            {
                return int.MaxValue; // Game.GameTime wrapped (~24 days)
            }
            return elapsed;
        }

        private void Notify(string message)
        {
            try
            {
                GTA.UI.Notification.Show(message);
            }
            catch (Exception ex)
            {
                LogOnce("notify", "CompletionPush: notification failed: " + ex.Message);
            }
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
                Log(message);
            }
            catch (Exception)
            {
                // Logging must never throw.
            }
        }
    }
}
