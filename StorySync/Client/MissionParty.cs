// StorySync — MissionParty (RDR2-coop party-UX pattern, reimplemented).
//
// What it is: the mission-party UX from RDR2-coop (MissionParty.cs —
// GPL-3.0, patterns only, NO code copied), adapted to the PARALLEL model.
// In RDR2-coop the party is host-owned: the host's game runs the mission,
// members get a black screen + freeze during host cutscenes, then teleport
// to ~2.5 m behind the host, with a follow prompt for far members. Here
// BOTH players run the same mission script locally, so the join IS the
// teleport (the parallel client teleports the non-host next to the host
// when the local instance starts) — this class supplies the pieces around
// that join, client-side only, with NO new wire events:
//
//   (a) Screen fade out/in around the parallel-join teleport and around
//       cutscene transitions the parallel client reports. Fades use
//       DO_SCREEN_FADE_OUT / DO_SCREEN_FADE_IN — both VERIFIED present in
//       the bundled SHVDN3 .188 Hash enum by reflection (2026-12-03):
//       DO_SCREEN_FADE_OUT 0x891B5B39AC6302AF,
//       DO_SCREEN_FADE_IN  0xD4E8E24955024033.
//       (No fade helper exists on GTA.Game — reflection found no Fade
//       members — so the natives are called directly via Function.Call.)
//   (b) "Follow the host" prompt: while a parallel mission is active, if
//       the local player is > 100 m from the host for more than 15 s, a
//       throttled notification ("Follow the host — <name> is <dist>m away")
//       fires at most once per 30 s. Host position comes from API.Players
//       (same source as SharedMissionClient.TryGetHostPosition — the live
//       RAGECOOP player list, ~1 Hz; good enough for a distance prompt).
//   (c) Party banner on join: "StorySync: parallel mission —
//       <display name> with <host>".
//
// OUT OF SCOPE — companion play (RDR2-coop's MissionCompanion.cs: a guest
// drives one of the host mission's companion peds on the host's game) is
// explicitly NOT built here. It is the expensive piece (guest input routed
// to a host mission ped + ped handover) and, in the parallel model, the
// guest already drives their OWN local copy of that ped in their own
// instance — companion play answers a host-model problem we do not have.
// Recorded as out of scope, not as a missing piece.
//
// HOOK (same teammate pattern as CutsceneSync / SharedMissionClient —
// constructed in MissionSyncClient.OnStart, ticked in OnTick while on a
// server, stopped in OnStop; all methods below run on the SCRIPT thread):
//       _party = new MissionParty(LogInfo);
//       _party.Tick();                       // in OnTick, while on a server
//       _party.Stop();                       // in OnStop
//   The parallel client calls JoinParty(hostName, hostId, displayName)
//   when the parallel join begins (fade-out covers its teleport), then
//   FadeIn() once the teleport has landed; BeginCutsceneTransition /
//   EndCutsceneTransition bracket cutscene transitions it reports; and
//   LeaveParty() on mission end / host transfer / disconnect.
//   No MissionSyncClient wiring is applied in this prototype — the
//   parallel client owns the calls; the signatures are the contract.
//
// C# 7.3, net48 (matches StorySync.Client). Nothing in this file throws
// out of a public method.

using GTA;
using GTA.Math;
using GTA.Native;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public sealed class MissionParty
    {
        // ------------------------------------------------------------------
        // Tuning constants (RDR2-coop values where they transfer, else ours)
        // ------------------------------------------------------------------

        /// <summary>
        /// Follow prompt: distance (m) beyond which the player counts as
        /// "far from the host". RDR2-coop's companion-play radius is 100 m;
        /// the same radius is used here for the follow prompt.
        /// </summary>
        public const float FollowDistanceM = 100f;

        /// <summary>
        /// Follow prompt: how long (Game.GameTime ms) the player must stay
        /// beyond FollowDistanceM before the first prompt fires.
        /// </summary>
        public const int FollowDelayMs = 15000;

        /// <summary>
        /// Follow prompt: minimum gap (Game.GameTime ms) between prompts.
        /// </summary>
        public const int FollowNotifyCooldownMs = 30000;

        /// <summary>Fade duration (ms) for DO_SCREEN_FADE_OUT / IN.</summary>
        public const int FadeDurationMs = 500;

        private readonly Action<string> _log;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        // Party state.
        private bool _partyActive;
        private string _hostName = "";
        private int _hostId;
        private string _missionDisplayName = "";

        // Follow-prompt state (Game.GameTime ms).
        private int _farSinceGameTime;      // 0 = not currently far
        private int _lastFollowNotifyGameTime;

        // Fade state (tracked locally; IS_SCREEN_FADED_OUT is the native
        // check, used only as a guard inside FadeIn).
        private bool _isFadedOut;

        public MissionParty(Action<string> log)
        {
            _log = log ?? delegate { };
        }

        /// <summary>True while a parallel mission party is active.</summary>
        public bool IsPartyActive
        {
            get { return _partyActive; }
        }

        /// <summary>True while the screen is faded out by this class.</summary>
        public bool IsFadedOut
        {
            get { return _isFadedOut; }
        }

        // ------------------------------------------------------------------
        // Join / leave
        // ------------------------------------------------------------------

        /// <summary>
        /// Start the party: show the banner and fade out so the parallel
        /// client's teleport (the join) happens behind a black screen.
        /// The parallel client calls FadeIn() once the teleport has landed.
        /// Script thread only. Never throws.
        /// </summary>
        public void JoinParty(string hostName, int hostId, string missionDisplayName)
        {
            JoinPartyCore(hostName, hostId, missionDisplayName, true);
        }

        /// <summary>
        /// Start the party WITHOUT fading out: the banner only. Used
        /// when the non-host adopts an already-running local instance
        /// (v4.2) — there is no teleport to cover, so fading out would
        /// only black the screen over the mission's own cutscene.
        /// Script thread only. Never throws.
        /// </summary>
        public void JoinPartyNoFade(string hostName, int hostId, string missionDisplayName)
        {
            JoinPartyCore(hostName, hostId, missionDisplayName, false);
        }

        private void JoinPartyCore(string hostName, int hostId, string missionDisplayName, bool fadeOut)
        {
            try
            {
                _partyActive = true;
                _hostName = hostName ?? "";
                _hostId = hostId;
                _missionDisplayName = missionDisplayName ?? "";
                _farSinceGameTime = 0;
                _lastFollowNotifyGameTime = 0;

                string label = string.IsNullOrEmpty(_missionDisplayName)
                    ? "parallel mission"
                    : _missionDisplayName;
                _log("StorySync party: joined " + label + " with host " + _hostName
                    + " (" + _hostId + ").");
                Notify("~g~StorySync:~s~ Parallel mission — " + label + " with " + _hostName + ".");
                if (fadeOut)
                {
                    FadeOut();
                }
            }
            catch (Exception ex)
            {
                LogOnce("join", "MissionParty: JoinParty failed: " + ex.Message);
            }
        }

        /// <summary>
        /// End the party: fade back in if needed, clear state. Called on
        /// mission end, host transfer, and disconnect. Script thread only.
        /// Never throws.
        /// </summary>
        public void LeaveParty(string reason)
        {
            try
            {
                if (!_partyActive && !_isFadedOut)
                {
                    return;
                }
                _partyActive = false;
                _hostName = "";
                _hostId = 0;
                _missionDisplayName = "";
                _farSinceGameTime = 0;
                FadeIn();
                _log("StorySync party: left (" + (reason ?? "") + ").");
            }
            catch (Exception ex)
            {
                LogOnce("leave", "MissionParty: LeaveParty failed: " + ex.Message);
            }
        }

        /// <summary>Stop hook for MissionSyncClient.OnStop: same as leaving. Never throws.</summary>
        public void Stop()
        {
            try
            {
                LeaveParty("stopped");
            }
            catch (Exception ex)
            {
                LogOnce("stop", "MissionParty: Stop failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Fade (brackets the parallel-join teleport + cutscene transitions)
        // ------------------------------------------------------------------

        /// <summary>
        /// Fade the screen out (DO_SCREEN_FADE_OUT, 500 ms). Called by
        /// JoinParty and by BeginCutsceneTransition; the parallel client
        /// may also call it directly around its teleport. Never throws.
        /// </summary>
        public void FadeOut()
        {
            try
            {
                Function.Call(Hash.DO_SCREEN_FADE_OUT, FadeDurationMs);
                _isFadedOut = true;
            }
            catch (Exception ex)
            {
                LogOnce("fade-out", "MissionParty: DO_SCREEN_FADE_OUT failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Fade the screen back in (DO_SCREEN_FADE_IN, 500 ms). Called by
        /// the parallel client after its teleport has landed, when a
        /// teleport is abandoned, and by EndCutsceneTransition.
        /// v4.1: ALWAYS issues the native, even when this class thinks
        /// the screen is already in — a fade-in issued while a cutscene
        /// is active may be swallowed by the cutscene, and the parallel
        /// client retries after the cutscene ends; an early return on
        /// the local flag would make every retry a no-op. Fading in an
        /// already-visible screen is harmless. Never throws.
        /// </summary>
        public void FadeIn()
        {
            try
            {
                Function.Call(Hash.DO_SCREEN_FADE_IN, FadeDurationMs);
                _isFadedOut = false;
            }
            catch (Exception ex)
            {
                LogOnce("fade-in", "MissionParty: DO_SCREEN_FADE_IN failed: " + ex.Message);
                _isFadedOut = false;
            }
        }

        /// <summary>
        /// Cutscene transition reported by the parallel client: fade out
        /// with a reason line (RDR2-coop covers host cutscenes with a black
        /// screen + reason; in the parallel model each client plays its own
        /// cutscene, so the fade covers the transition, not a remote play).
        /// The parallel client calls EndCutsceneTransition() when the
        /// cutscene is done. Never throws.
        /// </summary>
        public void BeginCutsceneTransition(string reason)
        {
            try
            {
                _log("StorySync party: cutscene transition (" + (reason ?? "") + ") — fading out.");
                Notify("~y~StorySync:~s~ Cutscene — " + (reason ?? "please wait") + ".");
                FadeOut();
            }
            catch (Exception ex)
            {
                LogOnce("cutscene-begin", "MissionParty: BeginCutsceneTransition failed: " + ex.Message);
            }
        }

        /// <summary>End a cutscene transition: fade back in. Never throws.</summary>
        public void EndCutsceneTransition()
        {
            try
            {
                FadeIn();
            }
            catch (Exception ex)
            {
                LogOnce("cutscene-end", "MissionParty: EndCutsceneTransition failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Tick — follow-the-host prompt
        // ------------------------------------------------------------------

        /// <summary>
        /// Called every tick (script thread) while on a server. While the
        /// party is active, if the local player is &gt; FollowDistanceM from
        /// the host for more than FollowDelayMs, show "Follow the host —
        /// &lt;name&gt; is &lt;dist&gt;m away" at most once per
        /// FollowNotifyCooldownMs. Resets when the player comes back within
        /// range. Never throws.
        /// </summary>
        public void Tick()
        {
            try
            {
                if (!_partyActive)
                {
                    return;
                }
                Vector3 hostPos;
                if (!TryGetHostPosition(out hostPos))
                {
                    // Host position unknown (not synced yet): cannot judge
                    // distance — wait for the next tick, do not prompt.
                    return;
                }
                Ped character = null;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                }
                catch (Exception ex)
                {
                    LogOnce("character", "MissionParty: could not read player character: " + ex.Message);
                    return;
                }
                if (character == null || !EntityStillExists(character))
                {
                    return;
                }
                float distance;
                try
                {
                    distance = character.Position.DistanceTo(hostPos);
                }
                catch (Exception ex)
                {
                    LogOnce("distance", "MissionParty: distance check failed: " + ex.Message);
                    return;
                }

                int now = Game.GameTime;
                if (distance <= FollowDistanceM)
                {
                    _farSinceGameTime = 0;
                    return;
                }
                if (_farSinceGameTime == 0)
                {
                    _farSinceGameTime = now;
                    return;
                }
                int farFor = ElapsedMs(now, _farSinceGameTime);
                if (farFor < FollowDelayMs)
                {
                    return;
                }
                int sinceNotify = ElapsedMs(now, _lastFollowNotifyGameTime);
                if (_lastFollowNotifyGameTime != 0 && sinceNotify < FollowNotifyCooldownMs)
                {
                    return;
                }
                _lastFollowNotifyGameTime = now;
                int distM = (int)Math.Round(distance);
                _log("StorySync party: local player " + distM + " m from host " + _hostName
                    + " for " + farFor + " ms — follow prompt shown.");
                Notify("~y~StorySync:~s~ Follow the host — " + _hostName
                    + " is " + distM + "m away.");
            }
            catch (Exception ex)
            {
                LogOnce("tick", "MissionParty: Tick failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        // Host position from the live RAGECOOP player list — same source as
        // SharedMissionClient.TryGetHostPosition (API.Players[hostId].
        // Position, ~1 Hz). Vector3.Zero means "unknown yet".
        private bool TryGetHostPosition(out Vector3 position)
        {
            position = Vector3.Zero;
            try
            {
                if (_hostId == 0)
                {
                    return false;
                }
                // NOTE: RageCoop.Client.Player, NOT GTA.Player — both
                // namespaces are in scope, so the type is fully qualified.
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null)
                {
                    return false;
                }
                RageCoop.Client.Player host;
                if (!players.TryGetValue(_hostId, out host) || host == null)
                {
                    return false;
                }
                Vector3 pos = host.Position;
                if (pos == Vector3.Zero)
                {
                    return false;
                }
                position = pos;
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("hostpos", "MissionParty: could not read host position: " + ex.Message);
                return false;
            }
        }

        // Game.GameTime wraps after ~24 days; treat a wrap as "elapsed",
        // same as MissionSyncClient's edge guard.
        private static int ElapsedMs(int now, int since)
        {
            int elapsed = now - since;
            if (elapsed < 0)
            {
                elapsed = int.MaxValue;
            }
            return elapsed;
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

        private void Notify(string message)
        {
            try
            {
                GTA.UI.Notification.Show(message);
            }
            catch (Exception ex)
            {
                LogOnce("notify", "MissionParty: notification failed: " + ex.Message);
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
                _log(message);
            }
            catch (Exception)
            {
                // Logging must never throw.
            }
        }
    }
}
