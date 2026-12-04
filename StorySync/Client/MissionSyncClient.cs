// StorySync — client side (RAGECOOP resource, net48).
//
// Watches GTA.Game.IsMissionActive and tells the server when it flips.
// The server owns the lock; this client only reports edges and shows
// what the server decides. It cannot stop a mission that has already
// started locally — if you walk into a trigger while someone else holds
// the lock, the best this script can do is warn you loudly.
//
// v2 — session host: only the SESSION host reports a mission flag.
// MissionStartRequest is sent only when _amSessionHost is true; a
// non-host's local mission is ignored (their flag is still tracked
// locally so the false edge is seen, but nothing is sent). The
// MissionGate bridge (RageCoop.Client.MissionGate, teammate file)
// mirrors the lock state for the entity filter: MissionActive = a
// mission is currently locked, IsMissionHost = this client is the
// mission host. It is set from every handler that changes lock state
// and from OnTick.
//
// Teammate classes (their files exist at assembly time):
//   StorySync.Client.CutsceneSync  — cutscene detect/ready/skip sync.
//   StorySync.Client.SpawnParking  — join-spawn parking by slot.
// Both are constructed in OnStart, ticked in OnTick (only while on a
// server) and stopped in OnStop. The parking slot comes from the
// HostAssigned / HostChanged / MissionState payloads.
//
// Threading (read this before touching the code):
//  - OnStart()/OnStop() run on a background thread. Only subscribe and
//    register handlers there; never call GTA natives directly in OnStart.
//  - API.Events.OnTick runs on the script thread: GTA natives are safe
//    there (Game.IsMissionActive, Game.Player.Character.Position).
//  - Custom-event handlers run on a background thread (see
//    API.RegisterCustomEventHandler docs). They must use
//    API.QueueAction() for anything that touches the game — including
//    GTA.UI.Notification.Show. Plain field updates are fine directly.
//  - This script starts NO background threads/tasks, so OnStop() only
//    unsubscribes from OnTick (and stops the teammate classes).
//
// Edge handling: only send on a real change, and only after the new
// value has held for 500 ms (Game.GameTime). A flicker that flips back
// inside 500 ms is dropped and nothing is sent.

using GTA;
using GTA.Math;
using RageCoop.Client;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public class MissionSyncClient : ClientScript
    {
        private const int EdgeGuardMs = 500;

        private bool _stopped;
        private bool _wasMissionActive;   // last mission state we saw locally
        private bool? _pendingEdge;       // edge waiting out the 500 ms guard
        private int _pendingSinceGameTime;
        private int _lastSentGameTime;

        // True when the server has heard about my current mission (a
        // MissionStartRequest was sent for this active period). Reset
        // when the mission ends or the lock clears. Used to re-report a
        // mission that went true while I was a non-host, if I later
        // become the session host mid-mission (see OnTick).
        private bool _startReported;

        // What the server last told us.
        private bool _amMissionHost;
        private bool _missionLocked;      // someone else holds the lock
        private string _lockedHostName = "";
        private int _lockedHostId;

        // Session host (v2): the first player to connect. Only the
        // session host may start a mission; the mission host IS the
        // session host.
        private string _sessionHostName = "";
        private int _sessionHostId;
        private bool _amSessionHost;

        // Teammate classes (their files exist at assembly time).
        private CutsceneSync _cutsceneSync;
        private SpawnParking _spawnParking;
        private SharedMissionClient _sharedMission; // v3
        private ParallelMissionClient _parallel; // v4

        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        public override void OnStart()
        {
            try
            {
                API.RegisterCustomEventHandler(StorySyncEvents.MissionGranted, OnMissionGranted);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionDenied, OnMissionDenied);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionStarted, OnMissionStarted);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionEndedBroadcast, OnMissionEnded);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionHostTransferred, OnMissionHostTransferred);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionState, OnMissionState);
                API.RegisterCustomEventHandler(StorySyncEvents.HostAssigned, OnHostAssigned);
                API.RegisterCustomEventHandler(StorySyncEvents.HostChanged, OnHostChanged);
                // v4: parallel instances — StageUpdate / MissionFailed /
                // CarChoice relayed between parallel clients, and
                // CheckpointResync routed to one client.
                API.RegisterCustomEventHandler(StorySyncEvents.StageUpdate, OnStageUpdate);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionFailed, OnMissionFailedEvent);
                API.RegisterCustomEventHandler(StorySyncEvents.CarChoice, OnCarChoice);
                API.RegisterCustomEventHandler(StorySyncEvents.ProgressFlag, OnProgressFlag); // v4.3
                API.RegisterCustomEventHandler(StorySyncEvents.CheckpointResync, OnCheckpointResync);

                API.Events.OnTick += OnTick;

                // Teammate classes: cutscene sync + spawn parking.
                // Their log delegates log DIRECTLY (LogInfo) — NOT via
                // LogOnce, which dedupes by key and would swallow every
                // log line after the first. The username provider must
                // never throw.
                try
                {
                    _cutsceneSync = new CutsceneSync(
                        LogInfo,
                        () =>
                        {
                            try
                            {
                                return API.Config.Username ?? "";
                            }
                            catch (Exception)
                            {
                                return "";
                            }
                        });
                    _cutsceneSync.RegisterHandlers();
                }
                catch (Exception ex)
                {
                    LogOnce("cutscene-init", "StorySync: CutsceneSync setup failed: " + ex);
                }
                try
                {
                    _spawnParking = new SpawnParking(LogInfo);
                }
                catch (Exception ex)
                {
                    LogOnce("parking-init", "StorySync: SpawnParking setup failed: " + ex);
                }
                // v3: shared-mission teammate (ghost mode + local instance).
                // Same pattern as CutsceneSync above: direct LogInfo, and
                // a username provider that must never throw.
                try
                {
                    _sharedMission = new SharedMissionClient(
                        LogInfo,
                        () =>
                        {
                            try
                            {
                                return API.Config.Username ?? "";
                            }
                            catch (Exception)
                            {
                                return "";
                            }
                        });
                }
                catch (Exception ex)
                {
                    LogOnce("shared-init", "StorySync: SharedMissionClient setup failed: " + ex);
                }
                // v4: parallel-mission teammate. Same pattern as the v3
                // setup above: direct LogInfo + a username provider that
                // must never throw. It takes the CutsceneSync instance so
                // it can set CutsceneSync.ParallelMode on join/leave.
                try
                {
                    _parallel = new ParallelMissionClient(
                        LogInfo,
                        () =>
                        {
                            try
                            {
                                return API.Config.Username ?? "";
                            }
                            catch (Exception)
                            {
                                return "";
                            }
                        },
                        _cutsceneSync);
                }
                catch (Exception ex)
                {
                    LogOnce("parallel-init", "StorySync: ParallelMissionClient setup failed: " + ex);
                }

                Logger?.Info("StorySync client loaded: watching for mission starts.");
            }
            catch (Exception ex)
            {
                // OnStart runs on a background thread; never let it throw.
                LogOnce("onstart", "StorySync: OnStart failed: " + ex);
            }
        }

        public override void OnStop()
        {
            // No background threads were started, so there is nothing to
            // terminate. Just stop polling and stop the teammate classes.
            _stopped = true;
            try
            {
                API.Events.OnTick -= OnTick;
            }
            catch (Exception ex)
            {
                LogOnce("onstop", "StorySync: OnStop failed: " + ex);
            }
            try
            {
                if (_cutsceneSync != null)
                {
                    _cutsceneSync.Stop();
                }
            }
            catch (Exception ex)
            {
                LogOnce("cutscene-stop", "StorySync: CutsceneSync.Stop failed: " + ex);
            }
            try
            {
                if (_spawnParking != null)
                {
                    _spawnParking.Stop();
                }
            }
            catch (Exception ex)
            {
                LogOnce("parking-stop", "StorySync: SpawnParking.Stop failed: " + ex);
            }
            try
            {
                if (_sharedMission != null)
                {
                    _sharedMission.Stop();
                }
            }
            catch (Exception ex)
            {
                LogOnce("shared-stop", "StorySync: SharedMissionClient.Stop failed: " + ex);
            }
            try
            {
                if (_parallel != null)
                {
                    _parallel.Stop();
                }
            }
            catch (Exception ex)
            {
                LogOnce("parallel-stop", "StorySync: ParallelMissionClient.Stop failed: " + ex);
            }
            _cutsceneSync = null;
            _spawnParking = null;
            _sharedMission = null;
            _parallel = null;
        }

        // ------------------------------------------------------------------
        // Tick: poll the mission flag (script thread — natives are safe)
        // ------------------------------------------------------------------

        private void OnTick()
        {
            if (_stopped)
            {
                return;
            }

            try
            {
                if (!API.IsOnServer)
                {
                    // Not connected: forget any pending edge and the last
                    // reported state, so reconnecting starts clean.
                    _pendingEdge = null;
                    _wasMissionActive = false;
                    _startReported = false;
                    _amMissionHost = false;
                    _missionLocked = false;
                    _sessionHostName = "";
                    _sessionHostId = 0;
                    _amSessionHost = false;
                    // v4.1: reset the parallel client's per-session
                    // state too (save-backup attempt, rogue guard).
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.OnDisconnected();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-disc", "StorySync: ParallelMissionClient.OnDisconnected failed: " + ex);
                    }
                    UpdateMissionGate();
                    return;
                }

                PollMissionFlag();

                // v4.1: keep the parallel client current on session-host
                // state (its non-host local-start guard and its
                // connect-time save backup both need it) and attempt the
                // connect-time backup.
                try
                {
                    if (_parallel != null)
                    {
                        _parallel.NoteSessionHost(_sessionHostId, _amSessionHost);
                        _parallel.TryBackupSaveOnConnect();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("parallel-host", "StorySync: parallel session-host/backup update failed: " + ex);
                }

                // Teammate ticks — only while on a server, after the
                // mission-flag polling above. They run on EVERY tick,
                // including steady-state ticks where the flag did not
                // change (PollMissionFlag returns early in that case).
                try
                {
                    if (_cutsceneSync != null)
                    {
                        // v4.3: stuck-cutscene watchdog (safety net) —
                        // on while on a server, so a game-level cutscene
                        // stall is cleared in ~10 s instead of wedging
                        // the join / screen (Dec 3 run 2: 119 s black).
                        _cutsceneSync.WatchdogEnabled = true;
                        _cutsceneSync.Tick();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("cutscene-tick", "StorySync: CutsceneSync.Tick failed: " + ex);
                }
                try
                {
                    if (_spawnParking != null)
                    {
                        _spawnParking.Tick();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("parking-tick", "StorySync: SpawnParking.Tick failed: " + ex);
                }
                try
                {
                    if (_sharedMission != null)
                    {
                        _sharedMission.Tick();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("shared-tick", "StorySync: SharedMissionClient.Tick failed: " + ex);
                }
                try
                {
                    if (_parallel != null)
                    {
                        _parallel.Tick();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("parallel-tick", "StorySync: ParallelMissionClient.Tick failed: " + ex);
                }
                UpdateMissionGate();
            }
            catch (Exception ex)
            {
                // A tick handler must never throw: it would break the
                // whole RAGECOOP tick for every resource.
                LogOnce("ontick", "StorySync: OnTick failed: " + ex);
            }
        }

        // Poll Game.IsMissionActive and report real edges to the server.
        // Early returns here are normal (no change / still inside the
        // guard window) — OnTick still runs the teammate ticks after
        // this returns.
        private void PollMissionFlag()
        {
            bool current;
            try
            {
                current = Game.IsMissionActive;
            }
            catch (Exception ex)
            {
                LogOnce("ismissionactive", "StorySync: Game.IsMissionActive failed: " + ex);
                return;
            }

            int now = Game.GameTime;

            // Reconciliation: I became the session host while my
            // mission flag was already true — it went true while I
            // was a non-host, so nothing was sent for it. Report it
            // like a fresh edge; the 500 ms guard below still applies.
            // (Only fires when no edge is already pending and the
            // server has not heard about this active period.)
            // v3 ghost guard: a ghost-joined client's flag is the
            // ghost flag, not a mission start — never report it.
            // v4 parallel guard: same shape — a parallel-joined client's
            // flag is its local instance's, not a fresh start.
            if (current && _wasMissionActive && _amSessionHost && !_startReported
                && !_pendingEdge.HasValue
                && (_sharedMission == null || !_sharedMission.IsGhostJoined)
                && (_parallel == null || !_parallel.IsParallelJoined))
            {
                _pendingEdge = true;
                _pendingSinceGameTime = now;
            }

            if (current != _wasMissionActive && !_pendingEdge.HasValue)
            {
                // New edge: start the 500 ms guard, do not send yet.
                _pendingEdge = current;
                _pendingSinceGameTime = now;
                return;
            }

            if (current == _wasMissionActive)
            {
                // Flicker flipped back (or nothing changed): drop the
                // pending edge, nothing to report — unless the
                // reconciliation above just armed one (pending value
                // equals the current flag), in which case fall
                // through to the guard check below.
                if (!_pendingEdge.HasValue || _pendingEdge.Value != current)
                {
                    _pendingEdge = null;
                    return;
                }
            }

            if (!_pendingEdge.HasValue)
            {
                return;
            }

            int elapsed = now - _pendingSinceGameTime;
            if (elapsed < 0)
            {
                // Game.GameTime wrapped around; treat the guard as met
                // rather than waiting ~24 days.
                elapsed = EdgeGuardMs;
            }
            if (elapsed < EdgeGuardMs)
            {
                return; // still inside the guard window
            }

            bool toSend = _pendingEdge.Value;
            _pendingEdge = null;

            // Re-read: if it flipped again during the guard, drop it.
            bool fresh;
            try
            {
                fresh = Game.IsMissionActive;
            }
            catch (Exception ex)
            {
                LogOnce("ismissionactive", "StorySync: Game.IsMissionActive failed: " + ex);
                return;
            }
            if (fresh != toSend)
            {
                return; // flicker — mission started and ended in <500 ms
            }

            if (toSend)
            {
                // v4: while parallel-joined, the flag edge is the local
                // instance's — the parallel client owns the mission
                // lifecycle (it sends the extended MissionEnded). Never
                // report it as a fresh start.
                if (_amSessionHost && (_parallel == null || !_parallel.IsParallelJoined))
                {
                    SendMissionStart();
                }
                else
                {
                    // Non-host: my mission is ignored server-side, so
                    // send nothing — but track it locally so the false
                    // edge below is still seen.
                    _wasMissionActive = true;
                    _lastSentGameTime = Game.GameTime;
                }
            }
            else
            {
                // v4: while parallel-joined, the parallel client sends
                // the extended MissionEnded with the inferred outcome —
                // never send the bare v2 MissionEnded as well.
                if (_amMissionHost && (_parallel == null || !_parallel.IsParallelJoined))
                {
                    // Only the mission host's end matters: it ends
                    // the lock. (A transfer target learns it is host
                    // via MissionHostTransferred, so its end is sent
                    // too, even though it never sent a start.)
                    SendMissionEnded();
                }
                else
                {
                    // Not the mission host: nothing to end server-side.
                    _wasMissionActive = false;
                    _lastSentGameTime = Game.GameTime;
                }
            }
        }

        private void SendMissionStart()
        {
            try
            {
                Vector3 pos = Vector3.Zero;
                try
                {
                    Ped character = Game.Player != null ? Game.Player.Character : null;
                    if (character != null && character.Exists())
                    {
                        pos = character.Position;
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("position", "StorySync: could not read player position: " + ex);
                }

                string username = "";
                try
                {
                    username = API.Config.Username ?? "";
                }
                catch (Exception ex)
                {
                    LogOnce("username", "StorySync: could not read username: " + ex);
                }

                // v3: report mission identity with the start request
                // (design §4 step 2). Host only, script thread — safe
                // here. A v2 server ignores the extra args; a v3 server
                // relays them in MissionStarted. Identity detection is
                // NEEDS-WINDOWS-TEST.
                MissionScriptInfo started = SharedMissionClient.IdentifyRunningMission();
                int missionId = started != null ? started.MissionId : StorySyncEvents.MissionIdUnknown;
                string missionScript = started != null ? started.ScriptName : "";
                string displayName = started != null ? started.DisplayName : "";
                string protagonist = started != null ? started.Protagonist : "";
                // v4: the story table has no S&F missions, so a tonya
                // host would report missionId -1 and the non-host could
                // never resolve the profile. Fall back to scanning the
                // parallel profiles (same thread-count native).
                if (started == null)
                {
                    MissionProfile parallelProfile =
                        ParallelMissionClient.IdentifyRunningParallelMission();
                    if (parallelProfile != null)
                    {
                        missionId = ParallelMissionClient.ProfileMissionId(parallelProfile);
                        missionScript = parallelProfile.ScriptName;
                        displayName = parallelProfile.DisplayName;
                        protagonist = parallelProfile.Protagonist;
                    }
                }
                // v4: parallelCapable (arg 6) — 1 when the identified
                // mission has a parallel profile, else 0. A v3 server
                // ignores the extra arg.
                int parallelCapable = 0;
                try
                {
                    parallelCapable = !string.IsNullOrEmpty(missionScript)
                        && MissionProfiles.HasParallelProfile(missionScript)
                        ? StorySyncEvents.ParallelCapableYes : StorySyncEvents.ParallelCapableNo;
                }
                catch (Exception ex)
                {
                    LogOnce("parallelcapable", "StorySync: parallel-capability check failed: " + ex);
                }
                API.SendCustomEvent(StorySyncEvents.MissionStartRequest, username, pos,
                    missionId, missionScript, displayName, protagonist, parallelCapable);
                _wasMissionActive = true;
                _startReported = true;
                _lastSentGameTime = Game.GameTime;
                // v4: the host enters parallel mode for a parallel-capable
                // mission (no switch/teleport/instance — its own trigger
                // started the script). If the server later denies the
                // start, OnMissionDenied leaves parallel mode again.
                if (parallelCapable == StorySyncEvents.ParallelCapableYes && _parallel != null)
                {
                    try
                    {
                        _parallel.HandleHostMissionStart(missionId, missionScript, displayName, protagonist);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-hoststart", "StorySync: ParallelMissionClient.HandleHostMissionStart failed: " + ex);
                    }
                }
            }
            catch (Exception ex)
            {
                // Don't mark it sent: re-arm the guard so we retry in 500 ms.
                LogOnce("sendstart", "StorySync: sending MissionStartRequest failed: " + ex);
                _pendingEdge = true;
                _pendingSinceGameTime = Game.GameTime;
            }
        }

        private void SendMissionEnded()
        {
            try
            {
                string username = "";
                try
                {
                    username = API.Config.Username ?? "";
                }
                catch (Exception ex)
                {
                    LogOnce("username", "StorySync: could not read username: " + ex);
                }

                API.SendCustomEvent(StorySyncEvents.MissionEnded, username);
                _wasMissionActive = false;
                _startReported = false;
                _amMissionHost = false;
                _lastSentGameTime = Game.GameTime;
            }
            catch (Exception ex)
            {
                // Don't mark it sent: re-arm the guard so we retry in 500 ms.
                LogOnce("sendend", "StorySync: sending MissionEnded failed: " + ex);
                _pendingEdge = false;
                _pendingSinceGameTime = Game.GameTime;
            }
        }

        // ------------------------------------------------------------------
        // Server -> client events (background thread: QueueAction for UI)
        // ------------------------------------------------------------------

        private void OnMissionGranted(CustomEventReceivedArgs e)
        {
            try
            {
                string hostName;
                int hostId;
                if (!TryHostArgs(e, out hostName, out hostId))
                {
                    return;
                }
                _amMissionHost = true;
                _missionLocked = false;
                _lockedHostName = hostName;
                _lockedHostId = hostId;
                _startReported = true; // the server heard about my mission
                UpdateMissionGate();
                API.QueueAction(() =>
                {
                    try
                    {
                        GTA.UI.Notification.Show(
                            "~g~StorySync:~s~ You are the mission host. "
                            + "Your friends have been told not to start a mission.");
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("granted", "StorySync: OnMissionGranted failed: " + ex);
            }
        }

        private void OnMissionDenied(CustomEventReceivedArgs e)
        {
            try
            {
                string hostName;
                int hostId;
                if (!TryHostArgs(e, out hostName, out hostId))
                {
                    return;
                }
                _amMissionHost = false;
                _missionLocked = true;
                _lockedHostName = hostName;
                _lockedHostId = hostId;
                UpdateMissionGate();

                // v4: a deny means I am not the mission host after all —
                // leave parallel mode if it was entered optimistically
                // in SendMissionStart (host-mode entry).
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.LeaveParallelMode("mission denied");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-denied", "StorySync: ParallelMissionClient.LeaveParallelMode failed: " + ex);
                    }
                });

                // If my own flag is already true, my mission is already
                // running locally — the deny could not stop it. Say so.
                bool alreadyInMission = _wasMissionActive;
                API.QueueAction(() =>
                {
                    try
                    {
                        // The denied name is the SESSION host: only they
                        // may start a mission, whether or not one is
                        // already running.
                        string msg = "~y~StorySync:~s~ Only the session host ("
                            + hostName + ") can start a mission.";
                        if (alreadyInMission)
                        {
                            msg += " You already triggered one — it may duplicate. "
                                + "Fail it and rejoin the host if you can.";
                        }
                        else
                        {
                            msg += " Don't trigger a mission or entities will duplicate.";
                        }
                        GTA.UI.Notification.Show(msg);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
                Logger?.Info("StorySync: mission denied, session host is " + hostName + ".");
            }
            catch (Exception ex)
            {
                LogOnce("denied", "StorySync: OnMissionDenied failed: " + ex);
            }
        }

        private void OnMissionStarted(CustomEventReceivedArgs e)
        {
            try
            {
                string hostName;
                int hostId;
                if (!TryHostArgs(e, out hostName, out hostId))
                {
                    return;
                }
                _missionLocked = true;
                _lockedHostName = hostName;
                _lockedHostId = hostId;
                UpdateMissionGate();

                // v3: extended identity (args 2-5), read defensively.
                // A 2-arg (v2) payload means "unknown identity" — ghost
                // join still proceeds. Handle* runs on the script thread.
                // v4: parallelCapable (arg 6), read defensively; a
                // 6-arg (v3) payload means "unknown capability" (0).
                int missionId = StorySyncEvents.MissionIdUnknown;
                string missionScript = "";
                string displayName = "";
                string protagonist = "";
                int parallelCapable = StorySyncEvents.ParallelCapableNo;
                if (e.Args.Length >= 6)
                {
                    StorySyncEvents.TryGetInt(e.Args, 2, out missionId);
                    StorySyncEvents.TryGetString(e.Args, 3, out missionScript);
                    StorySyncEvents.TryGetString(e.Args, 4, out displayName);
                    StorySyncEvents.TryGetString(e.Args, 5, out protagonist);
                }
                if (e.Args.Length >= 7)
                {
                    StorySyncEvents.TryGetInt(e.Args, 6, out parallelCapable);
                }
                API.QueueAction(() =>
                {
                    try
                    {
                        // v4: route to parallel FIRST — it decides
                        // parallel vs ghost. When it takes the mission it
                        // must suppress the ghost join for that mission,
                        // so the ghost call only runs when parallel
                        // returns false.
                        bool tookParallel = false;
                        if (_parallel != null)
                        {
                            tookParallel = _parallel.TryHandleMissionStarted(hostName, hostId,
                                missionId, missionScript, displayName, protagonist, parallelCapable);
                        }
                        if (!tookParallel && _sharedMission != null)
                        {
                            _sharedMission.HandleMissionStarted(hostName, hostId,
                                missionId, missionScript, displayName, protagonist);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("shared-started", "StorySync: SharedMissionClient.HandleMissionStarted failed: " + ex);
                    }
                });
                API.QueueAction(() =>
                {
                    try
                    {
                        // In parallel mode the player is about to start
                        // their own instance — "don't trigger one" would
                        // be the wrong advice.
                        if (_parallel != null && _parallel.IsParallelJoined)
                        {
                            return;
                        }
                        GTA.UI.Notification.Show("~y~StorySync:~s~ " + hostName
                            + " started a mission. Don't trigger one.");
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("started", "StorySync: OnMissionStarted failed: " + ex);
            }
        }

        private void OnMissionEnded(CustomEventReceivedArgs e)
        {
            try
            {
                string hostName;
                int hostId;
                string reason;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out hostName)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out hostId)
                    || !StorySyncEvents.TryGetString(e.Args, 2, out reason))
                {
                    LogOnce("ended-args", "StorySync: MissionEnded had bad args, ignoring.");
                    return;
                }

                _amMissionHost = false;
                _missionLocked = false;
                _lockedHostName = "";
                _lockedHostId = 0;
                _startReported = false;
                UpdateMissionGate();

                // v3: extended outcome (args 3-4), read defensively.
                // A 3-arg (v2) payload means unknown mission / unknown
                // pass. NoteMissionEnded runs on the script thread (it
                // starts the v3 grace period); ClearShadowsFromWorld is
                // handled inside LeaveGhostMode — do not call it twice.
                int missionId = StorySyncEvents.MissionIdUnknown;
                int passedState = StorySyncEvents.PassedUnknown;
                if (e.Args.Length >= 5)
                {
                    StorySyncEvents.TryGetInt(e.Args, 3, out missionId);
                    StorySyncEvents.TryGetInt(e.Args, 4, out passedState);
                }
                API.QueueAction(() =>
                {
                    try
                    {
                        MissionGateV3.NoteMissionEnded(Game.GameTime);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("gate-ended", "StorySync: MissionGateV3.NoteMissionEnded failed: " + ex);
                    }
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleMissionEnded(hostName, hostId,
                                reason, missionId, passedState);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-ended", "StorySync: ParallelMissionClient.HandleMissionEnded failed: " + ex);
                    }
                    try
                    {
                        if (_sharedMission != null)
                        {
                            _sharedMission.HandleMissionEnded(hostName, hostId,
                                reason, missionId, passedState);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("shared-ended", "StorySync: SharedMissionClient.HandleMissionEnded failed: " + ex);
                    }
                });
                API.QueueAction(() =>
                {
                    try
                    {
                        GTA.UI.Notification.Show("~g~StorySync:~s~ Mission ended ("
                            + reason + "). You can start a mission now.");
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("ended", "StorySync: OnMissionEnded failed: " + ex);
            }
        }

        private void OnMissionHostTransferred(CustomEventReceivedArgs e)
        {
            try
            {
                string oldHost;
                string newHost;
                int newHostId;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out oldHost)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out newHost)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out newHostId))
                {
                    LogOnce("transfer-args", "StorySync: MissionHostTransferred had bad args, ignoring.");
                    return;
                }

                _lockedHostName = newHost;
                _lockedHostId = newHostId;
                _missionLocked = true;

                bool iAmNewHost = IsLocalPlayer(newHostId);
                _amMissionHost = iAmNewHost;
                UpdateMissionGate();

                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleMissionHostTransferred(oldHost, newHost, newHostId);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-transfer", "StorySync: ParallelMissionClient.HandleMissionHostTransferred failed: " + ex);
                    }
                    try
                    {
                        if (_sharedMission != null)
                        {
                            _sharedMission.HandleMissionHostTransferred(oldHost, newHost, newHostId);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("shared-transfer", "StorySync: SharedMissionClient.HandleMissionHostTransferred failed: " + ex);
                    }
                });
                API.QueueAction(() =>
                {
                    try
                    {
                        if (iAmNewHost)
                        {
                            GTA.UI.Notification.Show("~g~StorySync:~s~ " + oldHost
                                + " left. You are now the mission host.");
                        }
                        else
                        {
                            GTA.UI.Notification.Show("~y~StorySync:~s~ " + oldHost
                                + " left. " + newHost + " is now the mission host.");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("transfer", "StorySync: OnMissionHostTransferred failed: " + ex);
            }
        }

        private void OnMissionState(CustomEventReceivedArgs e)
        {
            // Sent once on connect (OnPlayerReady) so a late joiner learns
            // the lock state. Args: (string state, string hostUsername, int hostPlayerId)
            // v2 extends it with: (string sessionHostUsername, int sessionHostPlayerId,
            // int parkingSlotIndex) — older payloads may have only 3 args.
            try
            {
                string state;
                string hostName;
                int hostId;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out state)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out hostName)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out hostId))
                {
                    LogOnce("state-args", "StorySync: MissionState had bad args, ignoring.");
                    return;
                }

                // v2 extras — read defensively; a 3-arg (v1) payload
                // simply leaves the session-host fields as they are.
                if (e.Args.Length >= 6)
                {
                    string sessionHostName;
                    int sessionHostId;
                    int slot;
                    if (StorySyncEvents.TryGetString(e.Args, 3, out sessionHostName)
                        && StorySyncEvents.TryGetInt(e.Args, 4, out sessionHostId)
                        && StorySyncEvents.TryGetInt(e.Args, 5, out slot))
                    {
                        _sessionHostName = sessionHostName;
                        _sessionHostId = sessionHostId;
                        _amSessionHost = IsLocalPlayer(sessionHostId);
                        SetParkingSlot(slot);
                    }
                }

                if (state == StorySyncEvents.StateActive)
                {
                    _missionLocked = true;
                    _lockedHostName = hostName;
                    _lockedHostId = hostId;
                    API.QueueAction(() =>
                    {
                        try
                        {
                            GTA.UI.Notification.Show("~y~StorySync:~s~ " + hostName
                                + " is already in a mission. Don't trigger one.");
                        }
                        catch (Exception ex)
                        {
                            LogOnce("notify", "StorySync: notification failed: " + ex);
                        }
                    });
                }
                else
                {
                    _missionLocked = false;
                    _lockedHostName = "";
                    _lockedHostId = 0;
                    _startReported = false;
                }

                // v3: extended identity (args 6-9), read defensively.
                // A 6-arg (v2) payload means "unknown identity" — a late
                // joiner ghost-joins without a label or protagonist
                // switch. Handle* runs on the script thread.
                // v4: parallelCapable (arg 10), read defensively; a
                // 10-arg (v3) payload means "unknown capability" (0).
                int missionId = StorySyncEvents.MissionIdUnknown;
                string missionScript = "";
                string displayName = "";
                string protagonist = "";
                int parallelCapable = StorySyncEvents.ParallelCapableNo;
                if (e.Args.Length >= 10)
                {
                    StorySyncEvents.TryGetInt(e.Args, 6, out missionId);
                    StorySyncEvents.TryGetString(e.Args, 7, out missionScript);
                    StorySyncEvents.TryGetString(e.Args, 8, out displayName);
                    StorySyncEvents.TryGetString(e.Args, 9, out protagonist);
                }
                if (e.Args.Length >= 11)
                {
                    StorySyncEvents.TryGetInt(e.Args, 10, out parallelCapable);
                }
                API.QueueAction(() =>
                {
                    try
                    {
                        // v4: route to parallel FIRST (same decision as
                        // MissionStarted); ghost only when parallel
                        // returns false.
                        bool tookParallel = false;
                        if (_parallel != null)
                        {
                            tookParallel = _parallel.TryHandleMissionState(state, hostName, hostId,
                                missionId, missionScript, displayName, protagonist, parallelCapable);
                        }
                        if (!tookParallel && _sharedMission != null)
                        {
                            _sharedMission.HandleMissionState(state, hostName, hostId,
                                missionId, missionScript, displayName, protagonist);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("shared-state", "StorySync: SharedMissionClient.HandleMissionState failed: " + ex);
                    }
                });
                UpdateMissionGate();
            }
            catch (Exception ex)
            {
                LogOnce("state", "StorySync: OnMissionState failed: " + ex);
            }
        }

        private void OnHostAssigned(CustomEventReceivedArgs e)
        {
            // Sent on connect and on ready: who the session host is and
            // THIS client's parking slot. Args: (string hostUsername,
            // int hostPlayerId, int parkingSlotIndex)
            try
            {
                string hostName;
                int hostId;
                int slot;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out hostName)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out hostId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out slot))
                {
                    LogOnce("hostassigned-args", "StorySync: HostAssigned had bad args, ignoring.");
                    return;
                }

                // Only notify when the host actually changed — the server
                // sends this twice per connect (connect + ready).
                bool changed = hostName != _sessionHostName || hostId != _sessionHostId;
                _sessionHostName = hostName;
                _sessionHostId = hostId;
                _amSessionHost = IsLocalPlayer(hostId);
                SetParkingSlot(slot);
                UpdateMissionGate();

                if (!changed)
                {
                    return;
                }
                bool iAmHost = _amSessionHost;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (iAmHost)
                        {
                            GTA.UI.Notification.Show("~g~StorySync:~s~ You are the session host.");
                        }
                        else
                        {
                            GTA.UI.Notification.Show("~y~StorySync:~s~ " + hostName
                                + " is the session host.");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("hostassigned", "StorySync: OnHostAssigned failed: " + ex);
            }
        }

        private void OnHostChanged(CustomEventReceivedArgs e)
        {
            // Session host changed. Args: (string oldHostUsername,
            // string newHostUsername, int newHostPlayerId, int parkingSlotIndex)
            // newHostUsername "" and newHostPlayerId 0 mean "no host".
            try
            {
                string oldHost;
                string newHost;
                int newHostId;
                int slot;
                if (e == null || e.Args == null || e.Args.Length < 4
                    || !StorySyncEvents.TryGetString(e.Args, 0, out oldHost)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out newHost)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out newHostId)
                    || !StorySyncEvents.TryGetInt(e.Args, 3, out slot))
                {
                    LogOnce("hostchanged-args", "StorySync: HostChanged had bad args, ignoring.");
                    return;
                }

                _sessionHostName = newHost;
                _sessionHostId = newHostId;
                _amSessionHost = IsLocalPlayer(newHostId);
                SetParkingSlot(slot);
                UpdateMissionGate();

                bool noHost = string.IsNullOrEmpty(newHost) || newHostId == 0;
                bool iAmHost = _amSessionHost;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (noHost)
                        {
                            GTA.UI.Notification.Show("~y~StorySync:~s~ " + oldHost
                                + " left. There is no session host.");
                        }
                        else if (iAmHost)
                        {
                            GTA.UI.Notification.Show("~g~StorySync:~s~ " + oldHost
                                + " left. You are now the session host.");
                        }
                        else
                        {
                            GTA.UI.Notification.Show("~y~StorySync:~s~ " + oldHost
                                + " left. " + newHost + " is now the session host.");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("notify", "StorySync: notification failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("hostchanged", "StorySync: OnHostChanged failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // v4 parallel events (background thread: parse, then QueueAction
        // into ParallelMissionClient, same discipline as the v2/v3
        // handlers above).
        // ------------------------------------------------------------------

        private void OnStageUpdate(CustomEventReceivedArgs e)
        {
            try
            {
                string username;
                int missionId;
                int stageIndex;
                int checkpointIndex;
                string blipSignature;
                if (e == null || e.Args == null || e.Args.Length < 5
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out missionId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out stageIndex)
                    || !StorySyncEvents.TryGetInt(e.Args, 3, out checkpointIndex)
                    || !StorySyncEvents.TryGetString(e.Args, 4, out blipSignature))
                {
                    LogOnce("stageupdate-args", "StorySync: StageUpdate had bad args, ignoring.");
                    return;
                }
                string u = username;
                int m = missionId;
                int s = stageIndex;
                int c = checkpointIndex;
                string b = blipSignature;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleStageUpdate(u, m, s, c, b);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-stageupdate", "StorySync: ParallelMissionClient.HandleStageUpdate failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("stageupdate", "StorySync: OnStageUpdate failed: " + ex);
            }
        }

        private void OnMissionFailedEvent(CustomEventReceivedArgs e)
        {
            try
            {
                string username;
                int missionId;
                int failCode;
                int checkpointIndex;
                if (e == null || e.Args == null || e.Args.Length < 4
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out missionId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out failCode)
                    || !StorySyncEvents.TryGetInt(e.Args, 3, out checkpointIndex))
                {
                    LogOnce("missionfailed-args", "StorySync: MissionFailed had bad args, ignoring.");
                    return;
                }
                string u = username;
                int m = missionId;
                int f = failCode;
                int c = checkpointIndex;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleMissionFailed(u, m, f, c);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-missionfailed", "StorySync: ParallelMissionClient.HandleMissionFailed failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("missionfailed", "StorySync: OnMissionFailedEvent failed: " + ex);
            }
        }

        // v4.3 — progress-flag relayed from the host: replicate the
        // condition in the local game (see ParallelMissionClient).
        private void OnProgressFlag(CustomEventReceivedArgs e)
        {
            try
            {
                string username;
                int missionId;
                int flagId;
                int value;
                if (e == null || e.Args == null || e.Args.Length < 4
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out missionId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out flagId)
                    || !StorySyncEvents.TryGetInt(e.Args, 3, out value))
                {
                    LogOnce("progressflag-args", "StorySync: ProgressFlag had bad args, ignoring.");
                    return;
                }
                string u = username;
                int m = missionId;
                int f = flagId;
                int v = value;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleProgressFlag(u, m, f, v);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-progressflag", "StorySync: ParallelMissionClient.HandleProgressFlag failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("progressflag", "StorySync: OnProgressFlag failed: " + ex);
            }
        }

        private void OnCarChoice(CustomEventReceivedArgs e)
        {
            try
            {
                string username;
                int missionId;
                int carChoice;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out missionId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out carChoice))
                {
                    LogOnce("carchoice-args", "StorySync: CarChoice had bad args, ignoring.");
                    return;
                }
                string u = username;
                int m = missionId;
                int c = carChoice;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleCarChoice(u, m, c);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-carchoice", "StorySync: ParallelMissionClient.HandleCarChoice failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("carchoice", "StorySync: OnCarChoice failed: " + ex);
            }
        }

        private void OnCheckpointResync(CustomEventReceivedArgs e)
        {
            try
            {
                string targetUsername;
                int missionId;
                int checkpointIndex;
                if (e == null || e.Args == null || e.Args.Length < 3
                    || !StorySyncEvents.TryGetString(e.Args, 0, out targetUsername)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out missionId)
                    || !StorySyncEvents.TryGetInt(e.Args, 2, out checkpointIndex))
                {
                    LogOnce("resync-args", "StorySync: CheckpointResync had bad args, ignoring.");
                    return;
                }
                string t = targetUsername;
                int m = missionId;
                int c = checkpointIndex;
                API.QueueAction(() =>
                {
                    try
                    {
                        if (_parallel != null)
                        {
                            _parallel.HandleCheckpointResync(t, m, c);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("parallel-resync", "StorySync: ParallelMissionClient.HandleCheckpointResync failed: " + ex);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("resync", "StorySync: OnCheckpointResync failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static bool TryHostArgs(CustomEventReceivedArgs e, out string hostName, out int hostId)
        {
            hostName = "";
            hostId = 0;
            if (e == null || e.Args == null || e.Args.Length < 2)
            {
                return false;
            }
            return StorySyncEvents.TryGetString(e.Args, 0, out hostName)
                && StorySyncEvents.TryGetInt(e.Args, 1, out hostId);
        }

        // True when the given player id is this client's own player id.
        // Player id 0 means "no player" and is never local.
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
                LogOnce("localid", "StorySync: could not read LocalPlayerID: " + ex);
                return false;
            }
        }

        private void SetParkingSlot(int slot)
        {
            try
            {
                if (_spawnParking != null)
                {
                    _spawnParking.SetSlot(slot);
                }
            }
            catch (Exception ex)
            {
                LogOnce("parking-slot", "StorySync: SpawnParking.SetSlot failed: " + ex);
            }
        }

        // Mirror the lock state into the MissionGate bridge
        // (RageCoop.Client.MissionGate, teammate file) for the entity
        // filter: MissionActive = a mission is currently locked (by me
        // or by someone else); IsMissionHost = I am the mission host.
        // v3: also mirror the split gate (RageCoop.Client.MissionGateV3,
        // compiled into RageCoop.Client.dll — NOT into this assembly).
        // _wasMissionActive is the local flag as polled every tick, so it
        // is the LocalMissionActive source (design §6). While
        // ghost-joined it reads true because of the ghost flag — that is
        // the correct gate row (Shared=true, Local=true → never delete).
        private void UpdateMissionGate()
        {
            try
            {
                MissionGate.MissionActive = _missionLocked || _amMissionHost;
                MissionGate.IsMissionHost = _amMissionHost;
                // v3:
                MissionGateV3.UpdateFromClient(_missionLocked, _wasMissionActive,
                    _amMissionHost, _lockedHostId);
            }
            catch (Exception ex)
            {
                LogOnce("missiongate", "StorySync: MissionGate update failed: " + ex);
            }
        }

        // Direct (non-deduped) logging for the teammate classes'
        // event-driven messages. LogOnce is for errors that may repeat
        // every tick; these messages must all reach the log.
        private void LogInfo(string message)
        {
            try
            {
                if (Logger != null)
                {
                    Logger.Info(message);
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
                if (Logger != null)
                {
                    Logger.Error(message);
                }
            }
            catch (Exception)
            {
                // Logging must never throw.
            }
        }
    }
}
