// StorySync — server side (RAGECOOP resource, net10.0).
//
// Single mission lock for a whole server, held by the SESSION HOST.
// The session host is the first player to connect; everyone else is a
// player. The mission lock is host-only: only the session host can
// start a mission, and the mission host IS the session host.
//
// HOST SELECTION (v2 default, decided): first player to connect wins.
// Connect order is tracked in _connectOrder (appended on
// API.Events.OnPlayerConnected, removed on disconnect). When the host
// disconnects, the host passes to the longest-connected remaining
// player — the first still-connected entry in _connectOrder — and the
// change is broadcast (HostChanged). If nobody remains, the host is
// cleared. There is no vote, no console override, and no way for a
// player to take the host role while the current host is connected.
// If that default ever needs changing, this is the one place to do it:
// OnPlayerConnected (who becomes host) and OnPlayerDisconnected (who
// inherits it).
//
// Parking slots: each client's slot is its index in _connectOrder at
// the time it is sent (host = 0). Slots are never reused or renumbered
// within a session — a disconnect leaves a gap, and a reconnecting
// player is appended and gets a new slot. Every HostAssigned /
// HostChanged / MissionState send carries the RECIPIENT's own slot, so
// those sends are per-client, never a single broadcast with one slot
// value in it.
//
// State machine: Idle -> Active -> Ended -> Idle.
// "Ended" is a real state but transient: EndMission() records the last
// mission, broadcasts, then immediately returns to Idle. It is NOT a
// "passed" state — pass vs. fail cannot be known from the mission flag
// alone, so MissionEnded only ever means "the host's flag went false".
//
// NOTE on _alsoInMission (v1, REMOVED): v1 kept a set of players whose
// own mission flag went true while the lock was held, so a host
// disconnect could transfer the lock to one of them. That set is gone
// in v2 because non-host clients no longer report a local mission flag
// at all — the client gates MissionStartRequest to the session host
// only, so the server never learns who else is in a mission, and there
// is no "also in mission" population to transfer to. Host disconnect
// mid-mission now transfers the mission to the new session host (the
// longest-connected remaining player), which is the only transfer
// candidate the server can know. A bystander is never made host.
//
// Threading: RAGECOOP invokes custom-event handlers and player events
// from network/listener threads, and InvokeCustomEventReceived does NOT
// wrap handlers in try/catch — a throw here would propagate into the
// network code. Every handler therefore takes the lock, validates its
// args, and try/catches everything. No background threads are started
// by this script, so OnStop() has nothing to terminate.
//
// NOTE: API.Host is the weather/time-sync host. It is a different
// concept from the StorySync session host. This script never reads or
// writes API.Host.
//
// Cutscene relay: this is a partial class. RegisterCutsceneHandlers()
// and the CutsceneDetected / CutsceneReady / CutsceneSkipped handlers
// live in Server/CutsceneRelay.cs (written by a teammate) — they are
// NOT implemented here, only called from OnStart below.

using RageCoop.Core.Scripting;
using RageCoop.Server;
using RageCoop.Server.Scripting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StorySync.Server
{
    public partial class MissionSyncServer : ServerScript
    {
        // Keep the enum the task asked for. Ended is transient (see above).
        private enum MissionState { Idle, Active, Ended }

        private readonly object _lock = new object();

        private MissionState _state = MissionState.Idle;
        private Client _host;               // null unless Active
        private string _hostName = "";
        private int _hostId;                // Client.Player.ID

        // ---- Session host (v2). Field names are part of the contract
        // with Server/CutsceneRelay.cs (teammate file) — do not rename. ----
        private Client _sessionHost;        // null when nobody is connected
        private string _sessionHostName = "";
        private int _sessionHostId;         // Client.Player.ID

        // Connect order, longest-connected first. Appended on
        // OnPlayerConnected, removed on disconnect. A client's parking
        // slot is its index here; slots are never renumbered, so a
        // disconnect leaves a gap and a reconnect appends a new slot.
        private readonly List<Client> _connectOrder = new List<Client>();

        private DateTime _startedAtUtc;

        // ---- v3: mission identity, relayed from the host's
        // MissionStartRequest (args 2-5) and stored with the mission
        // state. Defaults are "unknown" (MissionIdUnknown / ""). The
        // server stores and relays only — it does NOT verify the
        // identity against the MissionScripts table (no validation),
        // so MissionScripts.cs is NOT compiled into the server DLL.
        private int _missionId = StorySyncEvents.MissionIdUnknown;
        private string _missionScript = "";
        private string _missionDisplayName = "";
        private string _missionProtagonist = "";

        // ---- v4: parallel mode. Whether the host client has a
        // parallel profile for the active mission (MissionStartRequest
        // arg 6). Stored with the mission state and relayed in
        // MissionStarted arg 6. ----
        private bool _parallelCapable;

        // Last mission, kept for "/mission status" after the lock clears.
        private string _lastHostName = "";
        private string _lastDisplayName = "";
        private DateTime _lastEndedAtUtc;
        private string _lastEndedReason = "";

        public override void OnStart()
        {
            try
            {
                API.RegisterCustomEventHandler(StorySyncEvents.MissionStartRequest, OnMissionStartRequest);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionEnded, OnMissionEnded);

                // v4: parallel-instances director handlers live in
                // Server/MissionDirector.cs (same partial class).
                API.RegisterCustomEventHandler(StorySyncEvents.StageUpdate, OnStageUpdate);
                API.RegisterCustomEventHandler(StorySyncEvents.MissionFailed, OnMissionFailed);
                API.RegisterCustomEventHandler(StorySyncEvents.CarChoice, OnCarChoice);
                API.RegisterCustomEventHandler(StorySyncEvents.ProgressFlag, OnProgressFlag); // v4.3

                API.Events.OnPlayerConnected += OnPlayerConnected;
                API.Events.OnPlayerReady += OnPlayerReady;
                API.Events.OnPlayerDisconnected += OnPlayerDisconnected;

                // One command with subcommands: /mission, /mission status, /mission abort
                API.RegisterCommand("mission", OnMissionCommand);
                // Anyone may ask who the session host is.
                API.RegisterCommand("host", OnHostCommand);

                // Cutscene relay handlers live in Server/CutsceneRelay.cs
                // (teammate file, same partial class) — NOT implemented here.
                RegisterCutsceneHandlers();

                Logger?.Info("StorySync server loaded: mission lock ready (v2: session host = first player to connect). Use /mission status.");
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnStart failed: " + ex);
            }
        }

        public override void OnStop()
        {
            // No background threads/tasks were started, so there is
            // nothing to terminate. Just drop the lock state.
            try
            {
                lock (_lock)
                {
                    _state = MissionState.Idle;
                    _host = null;
                    _hostName = "";
                    _hostId = 0;
                    _missionId = StorySyncEvents.MissionIdUnknown;
                    _missionScript = "";
                    _missionDisplayName = "";
                    _missionProtagonist = "";
                    _parallelCapable = false;
                    ClearDirectorStateLocked();
                    _sessionHost = null;
                    _sessionHostName = "";
                    _sessionHostId = 0;
                    _connectOrder.Clear();
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnStop failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Client -> server events
        // ------------------------------------------------------------------

        private void OnMissionStartRequest(CustomEventReceivedArgs e)
        {
            try
            {
                if (e == null || e.Client == null)
                {
                    return;
                }

                string username;
                if (!StorySyncEvents.TryGetString(e.Args, 0, out username) || string.IsNullOrEmpty(username))
                {
                    username = e.Client.Username ?? "Unknown";
                }
                // Position (args[1], Vector3) is accepted for logging/debugging
                // only. The server is authoritative on WHO the host is, not where.
                // v3: mission identity (args 2-5), read defensively. A
                // 2-arg (v2) request means "unknown identity" — the
                // mission is stored and relayed without a label.
                int missionId = StorySyncEvents.MissionIdUnknown;
                string missionScript = "";
                string displayName = "";
                string protagonist = "";
                // v4: parallel capability (arg 6), read defensively. A
                // 6-arg (v3) request means "not parallel-capable".
                int parallelCapable = StorySyncEvents.ParallelCapableNo;
                if (e.Args != null && e.Args.Length >= 6)
                {
                    StorySyncEvents.TryGetInt(e.Args, 2, out missionId);
                    StorySyncEvents.TryGetString(e.Args, 3, out missionScript);
                    StorySyncEvents.TryGetString(e.Args, 4, out displayName);
                    StorySyncEvents.TryGetString(e.Args, 5, out protagonist);
                }
                if (e.Args != null && e.Args.Length >= 7)
                {
                    StorySyncEvents.TryGetInt(e.Args, 6, out parallelCapable);
                }

                lock (_lock)
                {
                    // Host-only lock (v2): only the session host may start
                    // a mission. A non-host request is denied with the
                    // session host's name/id — even when no mission is
                    // running, because starting one is the host's job.
                    // (Non-host clients should never send this at all —
                    // the client gates it — so a denial here means a
                    // stale, spoofed, or older client.)
                    if (!SamePlayer(e.Client, _sessionHostId))
                    {
                        SendTo(e.Client, StorySyncEvents.MissionDenied, _sessionHostName, _sessionHostId);
                        Logger?.Info("StorySync: denied mission start from " + username
                            + " — only the session host (" + _sessionHostName + ") can start a mission.");
                        return;
                    }

                    if (_state == MissionState.Active)
                    {
                        // Duplicate request from the host itself (re-send / race):
                        // re-grant, do not broadcast, do not change state.
                        if (SamePlayer(e.Client, _hostId))
                        {
                            SendTo(e.Client, StorySyncEvents.MissionGranted, _hostName, _hostId);
                            return;
                        }

                        // Unreachable in v2: the mission host IS the session
                        // host, so a request from the session host while
                        // Active is always the duplicate above. Kept as a
                        // guard so a future host change cannot silently
                        // hand the lock to a second player.
                        SendTo(e.Client, StorySyncEvents.MissionDenied, _hostName, _hostId);
                        Logger?.Info("StorySync: denied mission start from " + username
                            + " — mission already hosted by " + _hostName + ".");
                        return;
                    }

                    // Idle: the session host starts the mission and
                    // becomes the mission host (they are the same player).
                    _host = e.Client;
                    _hostName = username;
                    _hostId = PlayerIdOf(e.Client);
                    _startedAtUtc = DateTime.UtcNow;
                    _state = MissionState.Active;
                    // v3: store the reported identity with the mission state.
                    _missionId = missionId;
                    _missionScript = missionScript;
                    _missionDisplayName = displayName;
                    _missionProtagonist = protagonist;
                    // v4: store the reported parallel capability.
                    _parallelCapable = parallelCapable == StorySyncEvents.ParallelCapableYes;

                    SendTo(e.Client, StorySyncEvents.MissionGranted, _hostName, _hostId);
                    BroadcastExcept(_host, StorySyncEvents.MissionStarted, _hostName, _hostId,
                        _missionId, _missionScript, _missionDisplayName, _missionProtagonist,
                        _parallelCapable ? StorySyncEvents.ParallelCapableYes : StorySyncEvents.ParallelCapableNo);
                    // v4: when the mission is parallel-capable, non-hosts
                    // join in parallel (same mission, their own instance)
                    // instead of being told not to trigger a mission.
                    if (_parallelCapable)
                    {
                        API.SendChatMessage("Mission started — host is " + _hostName
                            + ". Parallel mode: join the same mission yourself (your own instance), don't start a different one.",
                            null, "StorySync");
                    }
                    else
                    {
                        API.SendChatMessage("Mission started — host is " + _hostName
                            + ". Don't trigger a mission or entities will duplicate.",
                            null, "StorySync");
                    }
                    Logger?.Info("StorySync: mission started, host=" + _hostName
                        + " (id " + _hostId + ")."
                        + (string.IsNullOrEmpty(_missionDisplayName)
                            ? "" : " Mission: " + _missionDisplayName));
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnMissionStartRequest failed: " + ex);
            }
        }

        private void OnMissionEnded(CustomEventReceivedArgs e)
        {
            try
            {
                if (e == null || e.Client == null)
                {
                    return;
                }

                lock (_lock)
                {
                    if (_state != MissionState.Active)
                    {
                        // Stale end (e.g. after an abort already cleared the lock).
                        return;
                    }

                    if (SamePlayer(e.Client, _hostId))
                    {
                        // v4: mission id + pass state (args 1-2), read
                        // defensively. A 1-arg (v2/v3) payload still
                        // works and means PassedUnknown.
                        int passedState = StorySyncEvents.PassedUnknown;
                        if (e.Args != null && e.Args.Length >= 3)
                        {
                            StorySyncEvents.TryGetInt(e.Args, 2, out passedState);
                        }
                        EndMissionLocked(StorySyncEvents.ReasonEnded, passedState);
                        return;
                    }

                    // A non-host's MissionEnded (stale / older client):
                    // the mission belongs to the session host, so ignore it.
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnMissionEnded failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Player lifecycle
        // ------------------------------------------------------------------

        private void OnPlayerConnected(object sender, Client client)
        {
            try
            {
                if (client == null)
                {
                    return;
                }
                lock (_lock)
                {
                    // Track connect order. Guard against a duplicate
                    // connect event for the same client object: the slot
                    // is the first-seen position, never re-assigned.
                    if (!_connectOrder.Contains(client))
                    {
                        _connectOrder.Add(client);
                    }

                    if (_sessionHost == null)
                    {
                        // First player to connect becomes the session host.
                        // (v2 default — see the header comment.)
                        _sessionHost = client;
                        _sessionHostName = client.Username ?? "Unknown";
                        _sessionHostId = PlayerIdOf(client);
                        BroadcastHostAssigned();
                        API.SendChatMessage(_sessionHostName
                            + " is the session host.", null, "StorySync");
                        Logger?.Info("StorySync: session host is " + _sessionHostName
                            + " (id " + _sessionHostId + ", first to connect).");
                    }
                    else
                    {
                        // Tell the newcomer who the host is and which
                        // parking slot they hold. (This may arrive before
                        // their client resource loads; OnPlayerReady
                        // re-sends it, plus the full MissionState.)
                        SendHostAssigned(client);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnPlayerConnected failed: " + ex);
            }
        }

        private void OnPlayerReady(object sender, Client client)
        {
            try
            {
                if (client == null)
                {
                    return;
                }
                lock (_lock)
                {
                    // Re-send the host assignment: the connect-time send
                    // may have arrived before this client's resource
                    // loaded, and Ready is the first moment it can
                    // reliably hear us.
                    SendHostAssigned(client);

                    // Late joiner: tell them the current lock state so they
                    // don't walk into a mission trigger blind. The
                    // extended payload also carries the session host and
                    // this client's parking slot.
                    SendMissionStateTo(client);
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnPlayerReady failed: " + ex);
            }
        }

        private void OnPlayerDisconnected(object sender, Client client)
        {
            try
            {
                if (client == null)
                {
                    return;
                }

                lock (_lock)
                {
                    int id = PlayerIdOf(client);
                    bool wasSessionHost = SamePlayer(client, _sessionHostId);
                    bool wasMissionHost = _state == MissionState.Active && SamePlayer(client, _hostId);

                    // Remove from connect order. Match by reference, or
                    // by player id as a fallback (a fresh Client object
                    // for the same player must not leave a stale slot).
                    // Slots are never renumbered: survivors keep their
                    // index, the gap is left behind.
                    _connectOrder.RemoveAll(c => c == null || c == client
                        || (id != 0 && PlayerIdOf(c) == id));

                    // v4: drop the leaver's director entry so no stale
                    // Client reference is kept past the session.
                    NoteDirectorDisconnectLocked(id);

                    if (!wasSessionHost && !wasMissionHost)
                    {
                        return; // a plain player left — nothing else to do.
                    }

                    if (wasSessionHost)
                    {
                        string oldSessionHostName = _sessionHostName;
                        if (_connectOrder.Count > 0)
                        {
                            // Host passes to the longest-connected remaining
                            // player: first still-connected entry.
                            Client next = _connectOrder[0];
                            _sessionHost = next;
                            _sessionHostName = next.Username ?? "Unknown";
                            _sessionHostId = PlayerIdOf(next);
                            BroadcastHostChanged(oldSessionHostName, _sessionHostName, _sessionHostId);
                            API.SendChatMessage(_sessionHostName
                                + " is now the session host.", null, "StorySync");
                            Logger?.Info("StorySync: session host left, new host is "
                                + _sessionHostName + " (id " + _sessionHostId + ").");

                            if (wasMissionHost)
                            {
                                // The new session host becomes mission host
                                // too. The mission itself never ended.
                                TransferMissionLocked(oldSessionHostName, _sessionHost, _sessionHostName, _sessionHostId);
                            }
                        }
                        else
                        {
                            // Nobody remains: the host is cleared.
                            _sessionHost = null;
                            _sessionHostName = "";
                            _sessionHostId = 0;
                            BroadcastHostChanged(oldSessionHostName, "", 0);
                            Logger?.Info("StorySync: session host left, nobody remains — host cleared.");

                            if (wasMissionHost)
                            {
                                EndMissionLocked(StorySyncEvents.ReasonHostLeft);
                            }
                        }
                        return;
                    }

                    // Defensive only: the mission host left but was NOT
                    // the session host. Unreachable in v2 (mission host
                    // == session host), but if the invariant ever breaks,
                    // hand the mission to the session host rather than
                    // stranding it — or abort it if there is no host.
                    if (_sessionHost != null)
                    {
                        TransferMissionLocked(_hostName, _sessionHost, _sessionHostName, _sessionHostId);
                    }
                    else
                    {
                        EndMissionLocked(StorySyncEvents.ReasonHostLeft);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnPlayerDisconnected failed: " + ex);
            }
        }

        // Moves the mission lock to a new host. Callers must hold _lock
        // and have checked _state == Active. _state stays Active and
        // _startedAtUtc stays as the original start — the mission itself
        // never ended.
        private void TransferMissionLocked(string oldHostName, Client next, string nextName, int nextId)
        {
            _host = next;
            _hostName = nextName;
            _hostId = nextId;
            BroadcastAll(StorySyncEvents.MissionHostTransferred,
                oldHostName, nextName, nextId);
            API.SendChatMessage("Mission host left. " + nextName
                + " is now the mission host.", null, "StorySync");
            Logger?.Info("StorySync: host left, transferred mission to "
                + nextName + " (id " + nextId + ").");
        }

        // ------------------------------------------------------------------
        // Commands: /mission [status|abort], /host
        // ------------------------------------------------------------------

        private void OnMissionCommand(CommandContext ctx)
        {
            try
            {
                string sub = "";
                if (ctx != null && ctx.Args != null && ctx.Args.Length > 0
                    && !string.IsNullOrEmpty(ctx.Args[0]))
                {
                    sub = ctx.Args[0].Trim().ToLowerInvariant();
                }

                if (sub == "abort")
                {
                    AbortCommand(ctx);
                    return;
                }

                // "status", no args, and anything unknown all show status.
                StatusCommand(ctx);
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: /mission failed: " + ex);
            }
        }

        private void OnHostCommand(CommandContext ctx)
        {
            try
            {
                string msg;
                lock (_lock)
                {
                    if (_sessionHost == null || string.IsNullOrEmpty(_sessionHostName))
                    {
                        msg = "StorySync: no session host yet.";
                    }
                    else
                    {
                        msg = "StorySync: session host is " + _sessionHostName
                            + " (id " + _sessionHostId + ").";
                    }
                }
                Reply(ctx, msg);
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: /host failed: " + ex);
            }
        }

        private void StatusCommand(CommandContext ctx)
        {
            string msg;
            lock (_lock)
            {
                if (_state == MissionState.Active)
                {
                    msg = "StorySync: mission ACTIVE — host " + _hostName
                        + " (id " + _hostId + ")"
                        + (string.IsNullOrEmpty(_missionDisplayName)
                            ? "" : ", mission: " + _missionDisplayName)
                        + ", started "
                        + _startedAtUtc.ToString("HH:mm:ss") + " UTC."
                        + " Don't trigger a mission."
                        + DirectorStatusLineLocked();
                }
                else if (!string.IsNullOrEmpty(_lastHostName))
                {
                    msg = "StorySync: no mission in progress. Last mission: host "
                        + _lastHostName
                        + (string.IsNullOrEmpty(_lastDisplayName)
                            ? "" : " (" + _lastDisplayName + ")")
                        + ", ended "
                        + _lastEndedAtUtc.ToString("HH:mm:ss") + " UTC ("
                        + _lastEndedReason + "). You can start a mission.";
                }
                else
                {
                    msg = "StorySync: no mission in progress. You can start a mission.";
                }
            }
            Reply(ctx, msg);
        }

        private void AbortCommand(CommandContext ctx)
        {
            lock (_lock)
            {
                if (_state != MissionState.Active)
                {
                    Reply(ctx, "StorySync: no mission in progress — nothing to abort.");
                    return;
                }

                // Server console (ctx.Client == null) may always abort.
                // A player may only abort their own mission. (In v2 the
                // mission host IS the session host, so this is also the
                // session-host check.)
                if (ctx != null && ctx.Client != null && !SamePlayer(ctx.Client, _hostId))
                {
                    Reply(ctx, "StorySync: only the mission host (" + _hostName
                        + ") can abort. Ask them to run /mission abort.");
                    return;
                }

                EndMissionLocked(StorySyncEvents.ReasonAborted);
                Reply(ctx, "StorySync: mission aborted. You can start a mission now.");
            }
        }

        // ------------------------------------------------------------------
        // Helpers — all assume the caller holds _lock unless noted
        // ------------------------------------------------------------------

        // Ends the active mission: records it, broadcasts, returns to Idle.
        // Callers must hold _lock and have checked _state == Active.
        // v4: passedState is the host client's REPORTED outcome
        // (MissionEnded arg 2); callers that have no reported outcome
        // (abort, host-left) pass PassedUnknown via the default.
        private void EndMissionLocked(string reason, int passedState = StorySyncEvents.PassedUnknown)
        {
            string endedHost = _hostName;
            int endedId = _hostId;
            // v3: capture the stored identity before clearing it.
            int endedMissionId = _missionId;
            string endedDisplayName = _missionDisplayName;

            _state = MissionState.Ended; // transient, recorded state
            _lastHostName = endedHost;
            _lastDisplayName = endedDisplayName;
            _lastEndedAtUtc = DateTime.UtcNow;
            _lastEndedReason = reason;

            // v3/v4: broadcast the stored mission id and the pass state.
            // Pass/fail is best-effort until proven on Windows — a
            // reported PassedPassed is the host client's inference from
            // the mission globals, and the cosmetic push refuses
            // anything but PassedPassed, so an unknown pass is safe by
            // construction.
            BroadcastAll(StorySyncEvents.MissionEndedBroadcast, endedHost, endedId, reason,
                endedMissionId, passedState);
            API.SendChatMessage("Mission ended (" + reason + ") — host was "
                + endedHost + ". You can start a mission now.", null, "StorySync");
            Logger?.Info("StorySync: mission ended (" + reason + "), host was "
                + endedHost + ".");

            _host = null;
            _hostName = "";
            _hostId = 0;
            _missionId = StorySyncEvents.MissionIdUnknown;
            _missionScript = "";
            _missionDisplayName = "";
            _missionProtagonist = "";
            _parallelCapable = false;
            ClearDirectorStateLocked();
            _state = MissionState.Idle;
        }

        // This client's parking slot: its index in _connectOrder.
        // Returns 0 if the client is somehow not tracked (should not
        // happen — every send follows an OnPlayerConnected append).
        private int SlotOf(Client c)
        {
            if (c == null)
            {
                return 0;
            }
            int slot = _connectOrder.IndexOf(c);
            return slot < 0 ? 0 : slot;
        }

        // Tell one client who the session host is and which parking
        // slot THEY hold.
        private void SendHostAssigned(Client target)
        {
            SendTo(target, StorySyncEvents.HostAssigned,
                _sessionHostName, _sessionHostId, SlotOf(target));
        }

        // HostAssigned to every connected client, each with their own slot.
        private void BroadcastHostAssigned()
        {
            foreach (Client c in _connectOrder.ToList())
            {
                if (c != null)
                {
                    SendHostAssigned(c);
                }
            }
        }

        // HostChanged to every connected client, each with their own
        // parking slot. newHostName "" / newHostId 0 means "no host".
        private void BroadcastHostChanged(string oldHostName, string newHostName, int newHostId)
        {
            foreach (Client c in _connectOrder.ToList())
            {
                if (c != null)
                {
                    SendTo(c, StorySyncEvents.HostChanged,
                        oldHostName, newHostName, newHostId, SlotOf(c));
                }
            }
        }

        // Full lock + session-host state to one client (late joiner /
        // OnPlayerReady). Extended v2 payload: the first three args are
        // the v1 MissionState layout, the last three are new. v3 appends
        // the stored mission identity as args 6-9 (unknown = -1 / ""
        // when Idle or when the host reported no identity).
        private void SendMissionStateTo(Client target)
        {
            if (_state == MissionState.Active)
            {
                SendTo(target, StorySyncEvents.MissionState,
                    StorySyncEvents.StateActive, _hostName, _hostId,
                    _sessionHostName, _sessionHostId, SlotOf(target),
                    _missionId, _missionScript, _missionDisplayName, _missionProtagonist);
            }
            else
            {
                SendTo(target, StorySyncEvents.MissionState,
                    StorySyncEvents.StateIdle, "", 0,
                    _sessionHostName, _sessionHostId, SlotOf(target),
                    StorySyncEvents.MissionIdUnknown, "", "", "");
            }
        }

        private void Reply(CommandContext ctx, string message)
        {
            try
            {
                if (ctx != null && ctx.Client != null)
                {
                    ctx.Client.SendChatMessage(message, "StorySync");
                }
                else
                {
                    // Server console: log it and tell everyone.
                    Logger?.Info(message);
                    API.SendChatMessage(message, null, "StorySync");
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: reply failed: " + ex);
            }
        }

        private static int PlayerIdOf(Client c)
        {
            try
            {
                if (c != null && c.Player != null)
                {
                    return c.Player.ID;
                }
            }
            catch (Exception)
            {
                // Fall through to 0 — a client with no ped yet.
            }
            return 0;
        }

        private static bool SamePlayer(Client c, int id)
        {
            if (c == null || id == 0)
            {
                return false;
            }
            return PlayerIdOf(c) == id;
        }

        // Send to one client. Uses the queued variant so the handler runs
        // on the client's script thread.
        private void SendTo(Client target, int hash, params object[] args)
        {
            if (target == null)
            {
                return;
            }
            try
            {
                API.SendCustomEventQueued(new List<Client> { target }, hash, args);
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: send to " + (target.Username ?? "?") + " failed: " + ex);
            }
        }

        // Broadcast to everyone. targets=null means "all" in the API.
        private void BroadcastAll(int hash, params object[] args)
        {
            try
            {
                API.SendCustomEventQueued(null, hash, args);
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: broadcast failed: " + ex);
            }
        }

        // Broadcast to everyone except one client. Never pass null here —
        // null means "all", so build the list explicitly and skip the send
        // entirely when it would be empty.
        private void BroadcastExcept(Client except, int hash, params object[] args)
        {
            try
            {
                List<Client> targets = new List<Client>();
                Dictionary<int, Client> all = API.GetAllClients();
                if (all != null)
                {
                    foreach (Client c in all.Values)
                    {
                        if (c != null && c != except)
                        {
                            targets.Add(c);
                        }
                    }
                }
                if (targets.Count == 0)
                {
                    return;
                }
                API.SendCustomEventQueued(targets, hash, args);
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: broadcast-except failed: " + ex);
            }
        }
    }
}
