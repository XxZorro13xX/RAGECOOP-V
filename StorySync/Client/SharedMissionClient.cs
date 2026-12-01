// StorySync v3 — SharedMissionClient (client side, ghost mode + local instance).
//
// v3 PRIMARY PATH — GHOST MODE (design §2.3 item 1, §4): when the host starts
// a mission, a non-host does NOT run the mission script — it sets the
// mission flag, sets the mission-name label, teleports next to the host, and
// plays inside the host's already-synced mission entities, with mission
// identity and outcome relayed from the host. No duplicate entities by
// construction. Every piece exists; the whole is NEEDS-WINDOWS-TEST
// (research A §7 T6): does a set flag with no local script stay stable?
// Does the non-host's game tolerate it? Can the non-host damage/enter host
// mission entities?
//
// CRITICAL PROTOCOL DETAIL (research A §5, design §4.3c): the client's own
// flag edge must NOT be mistaken for a mission start. This class tracks
// ghost state separately (IsGhostJoined) so MissionSyncClient.PollMissionFlag
// can tell "flag set by ghost-join" from "flag set by my own trigger":
// while IsGhostJoined is true, PollMissionFlag must not send a
// MissionStartRequest (and, on host transfer mid-mission, must not use the
// reconciliation branch to report the ghost flag as a fresh start — see
// EntityPool-v3-PATCH-NOTE.md for the exact wiring). Ghost join/leave is
// driven by the extended MissionStarted / MissionEnded / MissionState
// events; there is no new wire event for ghost join/leave (design §7).
//
// OPT-IN EXPERIMENT — LOCAL INSTANCE (design §2.3 item 2, research A §7
// T1–T5): START_NEW_SCRIPT with the mission's script name, behind
// LocalInstanceEnabled (OFF BY DEFAULT). Even if it works it is a PARALLEL
// mission, not the host's — objectives drift the moment anything differs.
// Guard against double-start with
// GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH; abort with
// TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME (leftovers NEEDS-WINDOWS-TEST).
//
// PROTAGONIST: mission scripts are written for a specific protagonist
// (MissionScripts table). Ghost mode reuses the v2 cutscene-switch
// discipline (CutsceneSync.cs): snapshot model/position/heading/health/
// armor, Game.Player.ChangeModel, restore after. Weapons are NOT
// snapshotted/restored (same as v2). Never hardcode one protagonist.
// A mission whose protagonist string does not include the current
// protagonist switches to the FIRST protagonist named in the mission's
// string; a mission with unknown protagonist ("") switches nobody.
//
// TELEPORT: the host's position comes from the live RAGECOOP player list
// (API.Players[hostId].Position — public API, verified in
// RageCoop.Client/Scripting/API.cs:208 and PlayerList.cs:169). No
// position is carried on the wire. Teleport is deferred while a cutscene
// is active (do not teleport mid-cutscene) and skipped while the local
// player is in a vehicle; the host position may arrive late, so the
// teleport retries for up to 10 s, then gives up with a notification
// (the ghost flag stays set — the player can drive to the host).
//
// HOST-SIDE IDENTITY: IdentifyRunningMission() scans the known script names
// with GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH and returns
// the running mission (or null). Mission identity detection itself is
// NEEDS-WINDOWS-TEST (design §4 step 2) — the host client has no direct
// "which mission am I in?" native.
//
// All Handle* methods must be called on the SCRIPT thread (MissionSyncClient
// calls them from QueueAction). Tick() runs on the script thread.
// Nothing in this file throws out of a handler or Tick().
//
// C# 7.3, net48 (matches StorySync.Client).

using GTA;
using GTA.Math;
using GTA.Native;
using RageCoop.Client;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public sealed class SharedMissionClient
    {
        // ------------------------------------------------------------------
        // Tuning constants
        // ------------------------------------------------------------------

        // How long to keep retrying the ghost teleport while the host
        // position is unknown / a cutscene is playing (Game.GameTime ms).
        private const int TeleportRetryTimeoutMs = 10000;

        // How long to wait for a requested script to load (HAS_SCRIPT_LOADED).
        private const int ScriptLoadTimeoutMs = 10000;

        // How long to wait for a protagonist model to load before giving up.
        private const int ModelLoadTimeoutMs = 3000;

        // Teleport offset from the host (metres, world axes). We have the
        // host's position but not their heading (API.Players carries no
        // heading), so the offset is a fixed 2 m — close enough to see the
        // host and their mission, far enough not to stand inside them.
        // Tune in testing if it lands the ghost in walls / traffic.
        private static readonly Vector3 TeleportOffset = new Vector3(2f, 0f, 0f);

        // Stack size for START_NEW_SCRIPT. The ONLY observed value is 1828
        // (for mission_stat_watcher — research A §2/§5); do NOT invent a
        // number. The Windows test tries 1828 first, then the value from
        // the script's own metadata (research A §7 T1).
        private const int LocalInstanceStackSize = 1828;

        // ------------------------------------------------------------------
        // State
        // ------------------------------------------------------------------

        private enum LocalInstanceState
        {
            Idle,           // no local instance
            WaitingLoad,    // REQUEST_SCRIPT sent, polling HAS_SCRIPT_LOADED
            Running         // START_NEW_SCRIPT returned a live thread id
        }

        private struct ProtagonistSnapshot
        {
            public bool Valid;
            public int ModelHash;
            public Vector3 Position;
            public float Heading;
            public int Health;
            public int Armor;
        }

        private readonly Action<string> _log;
        private readonly Func<string> _usernameProvider;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        private bool _stopped;

        // Ghost state (tracked separately from "my own trigger" — see the
        // header note; MissionSyncClient.PollMissionFlag reads IsGhostJoined).
        private bool _ghostJoined;
        private int _ghostMissionId = StorySyncEvents.MissionIdUnknown;
        private string _ghostMissionScript = "";
        private string _ghostDisplayName = "";
        private string _ghostProtagonist = "";
        private string _ghostHostName = "";
        private int _ghostHostId;
        private bool _ghostFlagSetByUs;

        // Ghost teleport retry.
        private bool _teleportPending;
        private int _teleportStartedGameTime;

        // Protagonist switch (CutsceneSync discipline).
        private ProtagonistSnapshot _snapshot;
        private bool _switched; // ChangeModel succeeded; a restore is owed
        private Model _switchModel;
        private int _switchStartedGameTime;
        private bool _switchPending;

        // Restore owed after a switch (polled in Tick, independent of state).
        private bool _restorePending;
        private ProtagonistSnapshot _restoreSnapshot;
        private Model _restoreModel;
        private int _restoreStartedGameTime;

        // Local-instance experiment state.
        private LocalInstanceState _localState = LocalInstanceState.Idle;
        private string _localScript = "";
        private int _localThreadId;
        private int _localRequestStartedGameTime;

        // Cosmetic completion push (design §5.3 — display-only, opt-in).
        private readonly CompletionPush _completionPush;

        /// <summary>
        /// Ghost join on MissionStarted / MissionState. Default true:
        /// ghost mode is the v3 default (design §11 decision 1,
        /// recommended). Turn off to fall back to v2 behaviour (non-hosts
        /// are locked out and only watch).
        /// </summary>
        public bool GhostJoinEnabled { get; set; }

        /// <summary>
        /// The START_NEW_SCRIPT local-instance path. OFF BY DEFAULT: it
        /// creates a parallel mission, not the host's (design §2.3 item 2).
        /// </summary>
        public bool LocalInstanceEnabled { get; set; }

        /// <summary>
        /// True while this client is ghost-joined to the host's mission.
        /// MissionSyncClient.PollMissionFlag MUST read this: while true, a
        /// mission-flag edge is the ghost flag, not a mission start — never
        /// send MissionStartRequest for it, and never let the host-transfer
        /// reconciliation report it as a fresh start.
        /// </summary>
        public bool IsGhostJoined
        {
            get { return _ghostJoined; }
        }

        /// <summary>The cosmetic completion push (display-only, opt-in).</summary>
        public CompletionPush CompletionPush
        {
            get { return _completionPush; }
        }

        public SharedMissionClient(Action<string> log, Func<string> usernameProvider)
        {
            _log = log ?? delegate (string s) { };
            _usernameProvider = usernameProvider;
            _completionPush = new CompletionPush(_log);
            GhostJoinEnabled = true;
            LocalInstanceEnabled = false;
        }

        public void Stop()
        {
            _stopped = true;
            try
            {
                if (_ghostJoined)
                {
                    LeaveGhostMode("stopping");
                }
            }
            catch (Exception ex)
            {
                LogOnce("stop", "SharedMission: Stop failed: " + ex.Message);
            }
            try
            {
                AbortLocalInstance();
            }
            catch (Exception ex)
            {
                LogOnce("stop", "SharedMission: abort on Stop failed: " + ex.Message);
            }
            try
            {
                _completionPush.Stop();
            }
            catch (Exception ex)
            {
                LogOnce("stop", "SharedMission: CompletionPush.Stop failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Runs on the script thread (MissionSyncClient.OnTick). Drives the
        /// ghost teleport retry, the protagonist switch/restore, and the
        /// local-instance state machine. Never throws.
        /// </summary>
        public void Tick()
        {
            if (_stopped)
            {
                return;
            }
            try
            {
                try
                {
                    _completionPush.Tick();
                }
                catch (Exception ex)
                {
                    LogOnce("push-tick", "SharedMission: CompletionPush.Tick failed: " + ex.Message);
                }
                if (_restorePending)
                {
                    DriveRestore();
                }
                if (_teleportPending)
                {
                    DriveTeleportRetry();
                }
                if (_switchPending)
                {
                    DriveModelLoad();
                }
                if (_localState != LocalInstanceState.Idle)
                {
                    DriveLocalInstance();
                }
            }
            catch (Exception ex)
            {
                LogOnce("tick", "SharedMission: Tick failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Host-side mission identity (called by the HOST client before it
        // sends MissionStartRequest — see the patch note for wiring).
        // ------------------------------------------------------------------

        /// <summary>
        /// Identify the mission currently running in THIS game by scanning
        /// the known script names with
        /// GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH
        /// (research A §1). Returns the running mission, or null when no
        /// known mission script is running (unknown / unmapped mission, or
        /// the scan failed). Mission identity detection itself is
        /// NEEDS-WINDOWS-TEST (design §4 step 2). Never throws.
        /// </summary>
        public static MissionScriptInfo IdentifyRunningMission()
        {
            try
            {
                // Verified scripts first, then lower-confidence ones — a
                // running thread of a lower-confidence name is still an
                // identification, just a less certain one.
                foreach (MissionScriptInfo mission in MissionScripts.AllVerified)
                {
                    if (IsScriptRunning(mission.ScriptName))
                    {
                        return mission;
                    }
                }
                foreach (MissionScriptInfo mission in MissionScripts.LowerConfidence)
                {
                    if (IsScriptRunning(mission.ScriptName))
                    {
                        return mission;
                    }
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsScriptRunning(string scriptName)
        {
            try
            {
                // VERIFIED-HERE, research A §1:
                // GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH
                // 0x2C83A9DA6BFFC4F9. Takes a script-name hash (joaat).
                //
                // NOTE on the hash source: research A §7 T1 suggests
                // GET_HASH_OF_THIS_SCRIPT_NAME for the hash, but that native
                // takes NO arguments — it returns the calling thread's own
                // script hash, not the hash of an arbitrary name. The hash
                // of an arbitrary script name is Game.GenerateHash (joaat),
                // which is what is used here. If a Windows test shows the
                // guard miscounting, this is the first thing to re-check.
                int scriptHash = Game.GenerateHash(scriptName);
                int running = Function.Call<int>(
                    Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, scriptHash);
                return running > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Server -> client events (called on the script thread via
        // MissionSyncClient's QueueAction — see the patch note).
        // ------------------------------------------------------------------

        /// <summary>
        /// Extended MissionStarted (design §7): (hostUsername, hostPlayerId,
        /// missionId, missionScript, displayName, protagonist). A non-host
        /// ghost-joins; the host ignores it (they are already in the
        /// mission). A missionId of -1 / empty script means "unknown" —
        /// ghost join still proceeds (flag + teleport), just without a
        /// mission-name label or protagonist switch.
        /// </summary>
        public void HandleMissionStarted(string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist)
        {
            try
            {
                if (IsLocalPlayer(hostPlayerId))
                {
                    return; // I am the host: I play normally, no ghost join.
                }
                if (!GhostJoinEnabled)
                {
                    Log("SharedMission: ghost join is disabled — watching only (v2 behaviour).");
                    return;
                }
                EnterGhostMode(hostUsername, hostPlayerId, missionId,
                    missionScript, displayName, protagonist);
            }
            catch (Exception ex)
            {
                LogOnce("started", "SharedMission: HandleMissionStarted failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Extended MissionEnded (design §7): (hostUsername, hostPlayerId,
        /// reason, missionId, passedState). A ghost-joined non-host leaves
        /// ghost mode (flag cleared, shadows un-hidden, protagonist
        /// restored) and, on a CONFIRMED pass only, runs the cosmetic
        /// completion push (display-only — it does NOT unlock the next
        /// mission). A MissionEnded for a different host / mission than the
        /// one we joined is ignored.
        /// </summary>
        public void HandleMissionEnded(string hostUsername, int hostPlayerId,
            string reason, int missionId, int passedState)
        {
            try
            {
                if (!_ghostJoined)
                {
                    return;
                }
                // Only leave for OUR mission: same host, and (when both are
                // known) same mission id. A stale end for another mission
                // must not drop us out of the live one.
                if (hostPlayerId != 0 && _ghostHostId != 0 && hostPlayerId != _ghostHostId)
                {
                    return;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _ghostMissionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _ghostMissionId)
                {
                    return;
                }

                string displayName = _ghostDisplayName;
                int endedMissionId = _ghostMissionId;
                LeaveGhostMode("mission ended (" + reason + ")");

                // Cosmetic push, confirmed pass only (design §5.3). Runs
                // only when CompletionPush.Enabled is true (opt-in, off by
                // default) and passedState == PassedPassed. Unknown/failed
                // passes never push.
                try
                {
                    _completionPush.TryPushCompletion(endedMissionId, displayName, passedState);
                    _completionPush.TryAwardAchievementForMission(endedMissionId);
                }
                catch (Exception ex)
                {
                    LogOnce("push", "SharedMission: completion push failed: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                LogOnce("ended", "SharedMission: HandleMissionEnded failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Extended MissionState for a late joiner (design §7): (state,
        /// missionHostUsername, missionHostPlayerId, sessionHostUsername,
        /// sessionHostPlayerId, parkingSlotIndex, missionId, missionScript,
        /// displayName, protagonist). Active + non-host = ghost-join now;
        /// Idle + ghost-joined = leave (the mission ended while we were away).
        /// </summary>
        public void HandleMissionState(string state, string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist)
        {
            try
            {
                if (state == StorySyncEvents.StateActive)
                {
                    if (IsLocalPlayer(hostPlayerId))
                    {
                        return; // I am the host.
                    }
                    if (_ghostJoined)
                    {
                        return; // already joined
                    }
                    if (!GhostJoinEnabled)
                    {
                        return;
                    }
                    EnterGhostMode(hostUsername, hostPlayerId, missionId,
                        missionScript, displayName, protagonist);
                }
                else if (_ghostJoined)
                {
                    LeaveGhostMode("mission state is Idle");
                }
            }
            catch (Exception ex)
            {
                LogOnce("state", "SharedMission: HandleMissionState failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Mission host transferred (host disconnected mid-mission). If I am
        /// the new host, I leave ghost mode: my local mission entities are
        /// now the source of truth (shadows are un-hidden at once). If
        /// someone else is the new host, I stay ghost-joined but re-target
        /// the teleport / host tracking at them.
        /// </summary>
        public void HandleMissionHostTransferred(string oldHostUsername,
            string newHostUsername, int newHostPlayerId)
        {
            try
            {
                if (!_ghostJoined)
                {
                    return;
                }
                if (IsLocalPlayer(newHostPlayerId))
                {
                    // I am the new host: leave ghost mode. My locals are
                    // now the source of truth; shadows un-hide in
                    // LeaveGhostMode. MissionSyncClient must ALSO make sure
                    // its PollMissionFlag reconciliation does not report the
                    // ghost flag as a fresh start (see the patch note).
                    LeaveGhostMode("became mission host (" + oldHostUsername + " left)");
                    return;
                }
                // Still a non-host, new host to follow.
                _ghostHostName = newHostUsername ?? "";
                _ghostHostId = newHostPlayerId;
                _teleportPending = true;
                _teleportStartedGameTime = Game.GameTime;
                Log("SharedMission: mission host is now " + newHostUsername + " — re-targeting ghost join.");
            }
            catch (Exception ex)
            {
                LogOnce("transfer", "SharedMission: HandleMissionHostTransferred failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Ghost mode — join / leave (script thread)
        // ------------------------------------------------------------------

        private void EnterGhostMode(string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist)
        {
            if (_ghostJoined)
            {
                return; // already joined (duplicate broadcast)
            }

            MissionScriptInfo info = null;
            if (missionId != StorySyncEvents.MissionIdUnknown)
            {
                info = MissionScripts.ById(missionId);
            }
            if (info == null && !string.IsNullOrEmpty(missionScript))
            {
                info = MissionScripts.ByScript(missionScript);
            }
            // Trust the wire first, fall back to the table for blanks.
            string script = !string.IsNullOrEmpty(missionScript)
                ? missionScript : (info != null ? info.ScriptName : "");
            string name = !string.IsNullOrEmpty(displayName)
                ? displayName : (info != null ? info.DisplayName : "");
            string protag = !string.IsNullOrEmpty(protagonist)
                ? protagonist : (info != null ? info.Protagonist : "");
            int id = missionId != StorySyncEvents.MissionIdUnknown
                ? missionId : (info != null ? info.MissionId : StorySyncEvents.MissionIdUnknown);

            _ghostHostName = hostUsername ?? "";
            _ghostHostId = hostPlayerId;
            _ghostMissionId = id;
            _ghostMissionScript = script;
            _ghostDisplayName = name;
            _ghostProtagonist = protag;

            // (a) Set the mission flag. VERIFIED-HERE, research A §1:
            // Game.IsMissionActive is the GET_MISSION_FLAG /
            // SET_MISSION_FLAG (0xC4301E5121A0ED73) wrapper; while true the
            // player can't save (SOURCED-WEB). Whether a set flag with no
            // local script stays stable is NEEDS-WINDOWS-TEST (research A §7 T6).
            bool wasActive = false;
            try
            {
                wasActive = Game.IsMissionActive;
            }
            catch (Exception ex)
            {
                LogOnce("flag-read", "SharedMission: Game.IsMissionActive read failed: " + ex.Message);
            }
            _ghostFlagSetByUs = !wasActive;
            if (!wasActive)
            {
                try
                {
                    Game.IsMissionActive = true;
                }
                catch (Exception ex)
                {
                    LogOnce("flag-set", "SharedMission: setting the mission flag failed: " + ex.Message);
                }
            }

            // Mission-name label. VERIFIED-HERE, research A §1:
            // SET_MISSION_NAME 0x5F28ECF5FC84772F exists. Effect is
            // NEEDS-WINDOWS-TEST — the label may need a GXT key rather
            // than a display name; if nothing shows, that is the fix.
            if (!string.IsNullOrEmpty(name))
            {
                try
                {
                    Function.Call(Hash.SET_MISSION_NAME, name);
                }
                catch (Exception ex)
                {
                    LogOnce("missionname", "SharedMission: SET_MISSION_NAME failed: " + ex.Message);
                }
            }

            _ghostJoined = true;
            Log("SharedMission: ghost-joined '" + (string.IsNullOrEmpty(name) ? "unknown mission" : name)
                + "' (host " + _ghostHostName + ", missionId " + _ghostMissionId + ").");
            Notify("~y~StorySync:~s~ " + _ghostHostName + " started a mission"
                + (string.IsNullOrEmpty(name) ? "." : " (" + name + ").")
                + " You joined as a ghost — fight alongside the host.");

            // Protagonist switch first (CutsceneSync discipline), then
            // teleport: teleporting before the switch would move the wrong
            // character's ped. If no switch is needed, teleport at once.
            if (!BeginProtagonistSwitch(protag))
            {
                BeginTeleport();
            }
        }

        private void LeaveGhostMode(string reason)
        {
            if (!_ghostJoined)
            {
                return;
            }
            _ghostJoined = false;
            _teleportPending = false;
            _switchPending = false;
            if (_switchModel != null)
            {
                try { _switchModel.MarkAsNoLongerNeeded(); } catch (Exception) { }
                _switchModel = null;
            }

            // Un-hide all shadows immediately (design §6: the grace period
            // delays only deletion, never un-hiding).
            try
            {
                MissionGateV3.ClearShadowsFromWorld();
            }
            catch (Exception ex)
            {
                LogOnce("clearshadows", "SharedMission: ClearShadows failed: " + ex.Message);
            }

            // Clear the flag we set — but ONLY if we set it. If the player
            // triggered their own (rogue) mission while ghost-joined, the
            // flag was already true when their mission started and clearing
            // it here would clear their mission's flag too. That edge is
            // accepted in the prototype (design §6 rogue-during-shared):
            // the flag is shared state and cannot tell the two apart.
            // Clearing is still the design §4 step 5 behaviour.
            if (_ghostFlagSetByUs)
            {
                try
                {
                    Game.IsMissionActive = false;
                }
                catch (Exception ex)
                {
                    LogOnce("flag-clear", "SharedMission: clearing the mission flag failed: " + ex.Message);
                }
            }
            _ghostFlagSetByUs = false;

            // Restore the protagonist (polled in Tick if the model is not
            // loaded yet). RestoreSnapshot is a no-op when no switch happened.
            RestoreSnapshot();

            Log("SharedMission: left ghost mode (" + reason + ").");
            Notify("~g~StorySync:~s~ Mission ended (" + reason + "). You left ghost mode.");
        }

        // ------------------------------------------------------------------
        // Ghost teleport (script thread, polled in Tick)
        // ------------------------------------------------------------------

        private void BeginTeleport()
        {
            _teleportPending = true;
            _teleportStartedGameTime = Game.GameTime;
            DriveTeleportRetry();
        }

        private void DriveTeleportRetry()
        {
            if (!_teleportPending || !_ghostJoined)
            {
                _teleportPending = false;
                return;
            }

            // Do not teleport mid-cutscene (design §4.3b): wait it out.
            bool cutsceneActive = false;
            try
            {
                cutsceneActive = Game.IsCutsceneActive;
            }
            catch (Exception)
            {
                // Best effort; a failed read does not block the teleport.
            }
            if (cutsceneActive)
            {
                if (ElapsedMs(Game.GameTime, _teleportStartedGameTime) >= TeleportRetryTimeoutMs)
                {
                    _teleportPending = false;
                    Log("SharedMission: cutscene never ended — ghost teleport abandoned (drive to the host).");
                    Notify("~y~StorySync:~s~ Could not teleport to the host (cutscene). Drive to them.");
                }
                return;
            }

            Ped character = null;
            try
            {
                character = Game.Player != null ? Game.Player.Character : null;
            }
            catch (Exception ex)
            {
                LogOnce("character", "SharedMission: could not read player character: " + ex.Message);
                _teleportPending = false;
                return;
            }
            if (character == null || !EntityStillExists(character))
            {
                _teleportPending = false;
                return;
            }

            // Never teleport a player who is driving: moving their car
            // under them mid-mission is wrong. They keep the ghost flag
            // and drive to the host instead.
            bool inVehicle = false;
            try
            {
                inVehicle = character.IsInVehicle();
            }
            catch (Exception)
            {
                // Best effort.
            }
            if (inVehicle)
            {
                _teleportPending = false;
                Log("SharedMission: you are in a vehicle — ghost teleport skipped, drive to the host.");
                return;
            }

            Vector3 hostPos;
            if (!TryGetHostPosition(out hostPos))
            {
                if (ElapsedMs(Game.GameTime, _teleportStartedGameTime) >= TeleportRetryTimeoutMs)
                {
                    _teleportPending = false;
                    Log("SharedMission: host position never arrived — ghost teleport abandoned (drive to the host).");
                    Notify("~y~StorySync:~s~ Could not find the host to teleport to. Drive to them.");
                }
                return; // retry next tick
            }

            try
            {
                character.Position = hostPos + TeleportOffset;
            }
            catch (Exception ex)
            {
                LogOnce("teleport", "SharedMission: teleport failed: " + ex.Message);
                _teleportPending = false;
                return;
            }
            _teleportPending = false;
            Log("SharedMission: teleported next to the host (" + hostPos + ").");
        }

        private bool TryGetHostPosition(out Vector3 position)
        {
            position = Vector3.Zero;
            try
            {
                // API.Players is the public RAGECOOP player list
                // (API.cs:208); Player.Position has a public getter
                // (PlayerList.cs:169). The position updates from sync
                // packets (~1 Hz in the player list) — good enough to land
                // next to the host.
                // NOTE: RageCoop.Client.Player, NOT GTA.Player — both
                // namespaces are in scope (GTA.* for the game, RageCoop.*
                // for the mod), so the type must be fully qualified.
                Dictionary<int, RageCoop.Client.Player> players = API.Players;
                if (players == null)
                {
                    return false;
                }
                RageCoop.Client.Player host;
                if (!players.TryGetValue(_ghostHostId, out host) || host == null)
                {
                    return false;
                }
                Vector3 pos = host.Position;
                if (pos == Vector3.Zero)
                {
                    return false; // no sync yet
                }
                position = pos;
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("hostpos", "SharedMission: could not read host position: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Protagonist switch — CutsceneSync snapshot/restore discipline
        // ------------------------------------------------------------------

        /// <summary>
        /// Returns true when a switch was STARTED (teleport waits for it);
        /// false when no switch is needed (teleport may run at once) or the
        /// switch could not start. A mission whose protagonist string does
        /// not include the current protagonist switches to the FIRST
        /// protagonist named in the mission's string; unknown protagonist
        /// ("") switches nobody.
        /// </summary>
        private bool BeginProtagonistSwitch(string missionProtagonist)
        {
            if (string.IsNullOrEmpty(missionProtagonist))
            {
                return false; // unknown — no switch
            }
            string mine = CutsceneSync.ResolveCurrentProtagonist();
            if (string.IsNullOrEmpty(mine))
            {
                return false; // not on a protagonist model — nothing to switch from
            }
            MissionScriptInfo probe = new MissionScriptInfo(-1, "", "", missionProtagonist,
                MissionConfidence.Verified);
            if (probe.Involves(mine))
            {
                return false; // already the right protagonist (or one of them)
            }
            string target = FirstProtagonist(missionProtagonist);
            if (string.IsNullOrEmpty(target))
            {
                return false;
            }
            Model model = CutsceneSync.ModelForProtagonist(target);
            if (model == null)
            {
                return false;
            }
            SnapshotCurrentProtagonist();
            if (!_snapshot.Valid)
            {
                Log("SharedMission: could not snapshot current character — no protagonist switch.");
                return false;
            }
            try
            {
                model.Request(500);
            }
            catch (Exception ex)
            {
                LogOnce("modelrequest", "SharedMission: model Request failed: " + ex.Message);
            }
            _switchModel = model;
            _switchStartedGameTime = Game.GameTime;
            _switchPending = true;
            Log("SharedMission: switching protagonist " + mine + " -> " + target + " for the mission.");
            return true;
        }

        private void DriveModelLoad()
        {
            if (_switchModel == null)
            {
                _switchPending = false;
                BeginTeleport();
                return;
            }
            bool loaded = false;
            try
            {
                loaded = _switchModel.IsLoaded;
            }
            catch (Exception ex)
            {
                LogOnce("modelload", "SharedMission: model IsLoaded check failed: " + ex.Message);
            }
            if (loaded)
            {
                Model model = _switchModel;
                _switchModel = null;
                _switchPending = false;
                bool ok = false;
                try
                {
                    ok = Game.Player.ChangeModel(model);
                }
                catch (Exception ex)
                {
                    LogOnce("changemodel", "SharedMission: ChangeModel failed: " + ex.Message);
                }
                try
                {
                    model.MarkAsNoLongerNeeded();
                }
                catch (Exception)
                {
                    // Best effort.
                }
                if (!ok)
                {
                    Log("SharedMission: protagonist switch failed — staying as-is, teleporting anyway.");
                    _snapshot = new ProtagonistSnapshot();
                    BeginTeleport();
                    return;
                }
                _switched = true;
                Log("SharedMission: protagonist switched for ghost mode.");
                BeginTeleport();
                return;
            }
            if (ElapsedMs(Game.GameTime, _switchStartedGameTime) >= ModelLoadTimeoutMs)
            {
                try
                {
                    _switchModel.MarkAsNoLongerNeeded();
                }
                catch (Exception)
                {
                    // Best effort.
                }
                _switchModel = null;
                _switchPending = false;
                _snapshot = new ProtagonistSnapshot();
                Log("SharedMission: protagonist model did not load in time — staying as-is, teleporting anyway.");
                BeginTeleport();
            }
        }

        private void SnapshotCurrentProtagonist()
        {
            _snapshot = new ProtagonistSnapshot();
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !EntityStillExists(character))
                {
                    return;
                }
                _snapshot.ModelHash = character.Model.Hash;
                _snapshot.Position = character.Position;
                _snapshot.Heading = character.Heading;
                _snapshot.Health = character.Health;
                _snapshot.Armor = character.Armor;
                _snapshot.Valid = true;
            }
            catch (Exception ex)
            {
                LogOnce("snapshot", "SharedMission: snapshot failed: " + ex.Message);
                _snapshot = new ProtagonistSnapshot();
            }
        }

        private void RestoreSnapshot()
        {
            if (!_snapshot.Valid)
            {
                return;
            }
            if (!_switched)
            {
                // Snapshot taken but the model never changed: nothing to undo.
                _snapshot = new ProtagonistSnapshot();
                return;
            }
            _switched = false;
            _restoreSnapshot = _snapshot;
            _snapshot = new ProtagonistSnapshot();

            Model model = null;
            try
            {
                model = new Model((PedHash)_restoreSnapshot.ModelHash);
                model.Request(500);
            }
            catch (Exception ex)
            {
                LogOnce("restore", "SharedMission: restore model Request failed: " + ex.Message);
            }
            if (model == null)
            {
                _restorePending = false;
                Log("SharedMission: could not restore protagonist model — player keeps the switched character.");
                Notify("~r~StorySync:~s~ Could not restore your character after the mission. Switch characters in story mode to fix it.");
                return;
            }
            _restoreModel = model;
            _restoreStartedGameTime = Game.GameTime;
            _restorePending = true;
            DriveRestore(); // usually completes on the same tick
        }

        private void DriveRestore()
        {
            if (_restoreModel == null)
            {
                _restorePending = false;
                return;
            }
            bool loaded = false;
            try
            {
                loaded = _restoreModel.IsLoaded;
            }
            catch (Exception ex)
            {
                LogOnce("restore", "SharedMission: restore model IsLoaded check failed: " + ex.Message);
            }
            if (!loaded)
            {
                if (ElapsedMs(Game.GameTime, _restoreStartedGameTime) >= ModelLoadTimeoutMs)
                {
                    try
                    {
                        _restoreModel.MarkAsNoLongerNeeded();
                    }
                    catch (Exception)
                    {
                        // Best effort.
                    }
                    _restoreModel = null;
                    _restorePending = false;
                    Log("SharedMission: protagonist model did not load for restore — player keeps the switched character.");
                    Notify("~r~StorySync:~s~ Could not restore your character after the mission. Switch characters in story mode to fix it.");
                }
                return;
            }
            Model model = _restoreModel;
            _restoreModel = null;
            _restorePending = false;
            bool ok = false;
            try
            {
                ok = Game.Player.ChangeModel(model);
            }
            catch (Exception ex)
            {
                LogOnce("restore", "SharedMission: restore ChangeModel failed: " + ex.Message);
            }
            try
            {
                model.MarkAsNoLongerNeeded();
            }
            catch (Exception)
            {
                // Best effort.
            }
            if (!ok)
            {
                Log("SharedMission: restore ChangeModel failed — player keeps the switched character.");
                Notify("~r~StorySync:~s~ Could not restore your character after the mission. Switch characters in story mode to fix it.");
                return;
            }
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character != null && EntityStillExists(character))
                {
                    try { character.Position = _restoreSnapshot.Position; } catch (Exception) { }
                    try { character.Heading = _restoreSnapshot.Heading; } catch (Exception) { }
                    try
                    {
                        if (_restoreSnapshot.Health > 0)
                        {
                            character.Health = _restoreSnapshot.Health;
                        }
                    }
                    catch (Exception) { }
                    try { character.Armor = _restoreSnapshot.Armor; } catch (Exception) { }
                }
            }
            catch (Exception ex)
            {
                LogOnce("restore", "SharedMission: applying snapshot failed: " + ex.Message);
            }
            Log("SharedMission: protagonist restored.");
        }

        // ------------------------------------------------------------------
        // Local instance — START_NEW_SCRIPT (OFF BY DEFAULT experiment)
        // ------------------------------------------------------------------

        /// <summary>
        /// Starts a LOCAL instance of a mission script (research A §7 T1).
        /// OFF BY DEFAULT (LocalInstanceEnabled == false): this creates a
        /// SECOND, INDEPENDENT instance of the mission — own entities,
        /// objectives, pass/fail — which is the duplication v2 was built to
        /// suppress. Only use it as the opt-in experiment, with the v3 gate
        /// in shared mode (never delete) so the local mission is not
        /// destroyed by its own client. Request-first flow:
        /// DOES_SCRIPT_EXIST -> REQUEST_SCRIPT -> poll HAS_SCRIPT_LOADED ->
        /// guard (threads running == 0) -> START_NEW_SCRIPT(name, 1828) ->
        /// SET_SCRIPT_AS_NO_LONGER_NEEDED. Returns false when disabled,
        /// unknown, already running, or already started. Never throws.
        /// </summary>
        public bool RequestLocalInstance(string missionScript)
        {
            if (_stopped || !LocalInstanceEnabled)
            {
                Log("SharedMission: local instance is disabled (off by default) — not starting " + missionScript + ".");
                return false;
            }
            if (_localState != LocalInstanceState.Idle)
            {
                Log("SharedMission: a local instance is already starting/running — not starting " + missionScript + ".");
                return false;
            }
            MissionScriptInfo info = MissionScripts.ByScript(missionScript);
            if (info == null)
            {
                // Unknown / unmapped script name: never guess, never start.
                Log("SharedMission: '" + missionScript + "' is not a verified mission script — not starting it.");
                return false;
            }
            if (info.Confidence != MissionConfidence.Verified)
            {
                Log("SharedMission: '" + missionScript + "' is a LOWER-CONFIDENCE mapping — not starting it until verified.");
                return false;
            }
            try
            {
                // VERIFIED-HERE, research A §1: DOES_SCRIPT_EXIST 0xFC04745FBE67C19A.
                int scriptHash = Game.GenerateHash(info.ScriptName);
                bool exists = Function.Call<bool>(Hash.DOES_SCRIPT_EXIST, scriptHash);
                if (!exists)
                {
                    Log("SharedMission: script '" + info.ScriptName + "' does not exist in the game files — not starting it.");
                    return false;
                }
                // VERIFIED-HERE, research A §1: REQUEST_SCRIPT 0x6EB5F71AA68F2E8E.
                Function.Call(Hash.REQUEST_SCRIPT, info.ScriptName);
            }
            catch (Exception ex)
            {
                LogOnce("request", "SharedMission: REQUEST_SCRIPT failed for " + info.ScriptName + ": " + ex.Message);
                return false;
            }
            _localScript = info.ScriptName;
            _localRequestStartedGameTime = Game.GameTime;
            _localState = LocalInstanceState.WaitingLoad;
            Log("SharedMission: requesting local instance of '" + info.ScriptName + "' (" + info.DisplayName + ").");
            return true;
        }

        /// <summary>
        /// Aborts a locally-started mission instance (research A §7 T7):
        /// TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME. Whether anything is left
        /// behind (entities, blips, flag state) is NEEDS-WINDOWS-TEST.
        /// Safe to call when no instance is running. Never throws.
        /// </summary>
        public void AbortLocalInstance()
        {
            if (_localState == LocalInstanceState.Idle && string.IsNullOrEmpty(_localScript))
            {
                return;
            }
            string script = _localScript;
            _localState = LocalInstanceState.Idle;
            _localThreadId = 0;
            _localScript = "";
            if (string.IsNullOrEmpty(script))
            {
                return;
            }
            try
            {
                // VERIFIED-HERE, research A §1:
                // TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME 0x9DC711BC69C548DF.
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, script);
                Log("SharedMission: terminated local instance of '" + script + "'.");
            }
            catch (Exception ex)
            {
                LogOnce("abort", "SharedMission: TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME failed for " + script + ": " + ex.Message);
            }
        }

        /// <summary>
        /// True while a local instance is running (thread id from
        /// START_NEW_SCRIPT is still active per IS_THREAD_ACTIVE).
        /// Never throws.
        /// </summary>
        public bool IsLocalInstanceRunning
        {
            get { return _localState == LocalInstanceState.Running; }
        }

        private void DriveLocalInstance()
        {
            try
            {
                if (_localState == LocalInstanceState.WaitingLoad)
                {
                    bool loaded = false;
                    try
                    {
                        // VERIFIED-HERE, research A §1:
                        // HAS_SCRIPT_LOADED 0xE6CC9F3BA0FB9EF1.
                        loaded = Function.Call<bool>(Hash.HAS_SCRIPT_LOADED, _localScript);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("hasloaded", "SharedMission: HAS_SCRIPT_LOADED failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    if (!loaded)
                    {
                        if (ElapsedMs(Game.GameTime, _localRequestStartedGameTime) >= ScriptLoadTimeoutMs)
                        {
                            Log("SharedMission: script '" + _localScript + "' did not load in "
                                + ScriptLoadTimeoutMs + "ms — abandoning local instance.");
                            CancelLocalRequest();
                        }
                        return; // keep polling
                    }

                    // Loaded: guard against double-start, then start.
                    int running = 0;
                    try
                    {
                        int scriptHash = Game.GenerateHash(_localScript);
                        running = Function.Call<int>(
                            Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, scriptHash);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("guard", "SharedMission: thread-count guard failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    if (running > 0)
                    {
                        Log("SharedMission: '" + _localScript + "' is already running (" + running
                            + " thread(s)) — not double-starting.");
                        CancelLocalRequest();
                        return;
                    }
                    int threadId = 0;
                    try
                    {
                        // VERIFIED-HERE, research A §1/§2:
                        // START_NEW_SCRIPT 0xE81651AD79516E48. Returns the
                        // script thread id, 0 on failure. Stack size 1828
                        // is the only observed value (mission_stat_watcher)
                        // — do NOT invent another number.
                        threadId = Function.Call<int>(Hash.START_NEW_SCRIPT,
                            _localScript, LocalInstanceStackSize);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("start", "SharedMission: START_NEW_SCRIPT failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    try
                    {
                        // VERIFIED-HERE, research A §1:
                        // SET_SCRIPT_AS_NO_LONGER_NEEDED 0xC90D2DCACD56184C.
                        Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, _localScript);
                    }
                    catch (Exception)
                    {
                        // Best effort.
                    }
                    if (threadId == 0)
                    {
                        Log("SharedMission: START_NEW_SCRIPT('" + _localScript + "') returned 0 — the mission did not start.");
                        _localState = LocalInstanceState.Idle;
                        _localScript = "";
                        return;
                    }
                    _localThreadId = threadId;
                    _localState = LocalInstanceState.Running;
                    Log("SharedMission: local instance of '" + _localScript + "' started (thread " + threadId + ").");
                    return;
                }

                if (_localState == LocalInstanceState.Running)
                {
                    bool active = false;
                    try
                    {
                        // VERIFIED-HERE, research A §1:
                        // IS_THREAD_ACTIVE 0x46E9AE36D8FA6417.
                        active = Function.Call<bool>(Hash.IS_THREAD_ACTIVE, _localThreadId);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("isactive", "SharedMission: IS_THREAD_ACTIVE failed: " + ex.Message);
                        return; // do not end on a failed read
                    }
                    if (!active)
                    {
                        Log("SharedMission: local instance thread " + _localThreadId + " ended.");
                        _localState = LocalInstanceState.Idle;
                        _localThreadId = 0;
                        _localScript = "";
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("localinstance", "SharedMission: DriveLocalInstance failed: " + ex.Message);
            }
        }

        private void CancelLocalRequest()
        {
            string script = _localScript;
            _localState = LocalInstanceState.Idle;
            _localThreadId = 0;
            _localScript = "";
            if (string.IsNullOrEmpty(script))
            {
                return;
            }
            try
            {
                Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, script);
            }
            catch (Exception)
            {
                // Best effort.
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static string FirstProtagonist(string protagonistString)
        {
            // The first of Franklin / Michael / Trevor named in the string,
            // by position in the string (e.g. "Michael, Franklin" -> Michael).
            int franklin = protagonistString.IndexOf("Franklin", StringComparison.OrdinalIgnoreCase);
            int michael = protagonistString.IndexOf("Michael", StringComparison.OrdinalIgnoreCase);
            int trevor = protagonistString.IndexOf("Trevor", StringComparison.OrdinalIgnoreCase);
            string best = null;
            int bestPos = int.MaxValue;
            if (franklin >= 0 && franklin < bestPos) { best = "Franklin"; bestPos = franklin; }
            if (michael >= 0 && michael < bestPos) { best = "Michael"; bestPos = michael; }
            if (trevor >= 0 && trevor < bestPos) { best = "Trevor"; bestPos = trevor; }
            return best;
        }

        private bool IsLocalPlayer(int playerId)
        {
            if (playerId == 0)
            {
                return false;
            }
            try
            {
                return playerId == API.LocalPlayerID;
            }
            catch (Exception ex)
            {
                LogOnce("localid", "SharedMission: could not read LocalPlayerID: " + ex.Message);
                return false;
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
                LogOnce("notify", "SharedMission: notification failed: " + ex.Message);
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
