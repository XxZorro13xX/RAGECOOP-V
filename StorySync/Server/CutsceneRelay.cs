// StorySync v2 — CutsceneRelay (host cutscene broadcast, server side).
//
// Partial-class part of MissionSyncServer (the rest lives in
// Server/MissionSyncServer.cs, which calls RegisterCutsceneHandlers()
// from OnStart). This file owns the cutscene handshake on the server:
//
//   CutsceneDetected (client -> server)
//     Only the SESSION host's reports are honored. On a valid host
//     report, CutsceneBroadcast is sent to everyone EXCEPT the host
//     (the host is already watching its own cutscene) and the active
//     cutscene is recorded (name + set of ready client ids).
//   CutsceneReady (client -> server)
//     Records that client as ready for the active cutscene. When ALL
//     currently-connected non-host clients are ready, OR 10 seconds
//     have elapsed since the broadcast, CutsceneGo is sent (to
//     everyone except the host — the host is already watching) and the
//     active cutscene is marked Go-sent.
//   CutsceneSkipped (client -> server)
//     Only the session host's skip is honored. On a valid host skip,
//     CutsceneSkipBroadcast is sent to ALL clients and the active
//     cutscene is cleared.
//
// NO SERVER TICK: the server has no tick, so the 10 s Go timeout is
// driven from incoming events — every CutsceneReady re-checks it, and
// every CutsceneDetected re-checks the PREVIOUS active cutscene
// before replacing it. Consequences, documented honestly:
//   - If no client ever sends CutsceneReady, Go never fires until
//     some other cutscene event arrives (the next CutsceneDetected
//     re-check fires it for the old scene — late, and the new
//     broadcast supersedes it on the clients, so the late Go is
//     harmless — or the host's skip, which clears instead).
//   - If a cutscene ends naturally before Go (no skip event exists
//     for a natural end), the active cutscene stays recorded until
//     the next CutsceneDetected supersedes it. A Go fired by that
//     re-check plays a scene the host already finished; the new
//     broadcast immediately supersedes it on the clients, so the
//     worst case is a brief false start, not a stuck state.
//   - If a client never becomes ready, Go still fires on timeout —
//     that client just does not play (it never loaded the scene).
//   - A late joiner mid-cutscene gets nothing: no cutscene state is
//     sent on connect/ready. They rejoin freeroam and catch the next
//     cutscene.
//
// A host disconnect mid-cutscene is NOT cleaned up here: the active
// cutscene is only cleared by a host skip or superseded by the next
// CutsceneDetected. (This part cannot hook OnPlayerDisconnected —
// that lives in the main file, owned by the same partial class.)
// A stale active cutscene can therefore only cause a late Go on the
// next CutsceneDetected, which the new broadcast supersedes.
//
// Threading: same discipline as the main file — every handler takes
// _lock, validates args, and try/catches everything. No background
// threads are started.
//
// C# 7.3 (matches the server project, net10.0 — no newer syntax is
// used, so the file also reads cleanly next to the net48 client).

using RageCoop.Core.Scripting;
using RageCoop.Server;
using RageCoop.Server.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Server
{
    public partial class MissionSyncServer
    {
        // ---- Active cutscene (guarded by _lock) ----

        private string _activeCutsceneName; // null when none is active
        private string _activeCutsceneProtagonist = "";
        private float _activeCutsceneOriginX;
        private float _activeCutsceneOriginY;
        private float _activeCutsceneOriginZ;
        private int _activeCutsceneDurationMs;
        private DateTime _activeCutsceneBroadcastAtUtc;
        private readonly HashSet<int> _activeCutsceneReadyIds = new HashSet<int>();
        private bool _activeCutsceneGoSent;

        // Go fires when all non-host clients are ready, or this long
        // after the broadcast, whichever comes first.
        private const int CutsceneReadyTimeoutSeconds = 10;

        // Delay the server asks clients to wait after receiving Go, so
        // the message lands on all clients before playback starts.
        private const int CutsceneGoStartDelayMs = 2000;

        /// <summary>
        /// Registers the cutscene handlers. Called from OnStart in
        /// MissionSyncServer.cs (same partial class).
        /// </summary>
        public void RegisterCutsceneHandlers()
        {
            try
            {
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneDetected, OnCutsceneDetected);
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneReady, OnCutsceneReady);
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneSkipped, OnCutsceneSkipped);
                Logger?.Info("StorySync: cutscene broadcast handlers registered.");
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: RegisterCutsceneHandlers failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Client -> server events
        // ------------------------------------------------------------------

        private void OnCutsceneDetected(CustomEventReceivedArgs e)
        {
            try
            {
                if (e == null || e.Client == null)
                {
                    return;
                }

                string username;
                string cutsceneName;
                string protagonist;
                int totalDurationMs;
                float originX;
                float originY;
                float originZ;
                if (e.Args == null || e.Args.Length < 7
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out cutsceneName)
                    || !StorySyncEvents.TryGetString(e.Args, 2, out protagonist)
                    || !StorySyncEvents.TryGetInt(e.Args, 3, out totalDurationMs)
                    || !StorySyncEvents.TryGetFloat(e.Args, 4, out originX)
                    || !StorySyncEvents.TryGetFloat(e.Args, 5, out originY)
                    || !StorySyncEvents.TryGetFloat(e.Args, 6, out originZ))
                {
                    return; // bad args — ignore silently
                }

                lock (_lock)
                {
                    // Only the session host's cutscenes broadcast. A
                    // non-host's local cutscene is theirs alone — the
                    // watcher reports on ANY client, the relay filters.
                    if (!SamePlayer(e.Client, _sessionHostId))
                    {
                        return;
                    }
                    if (_sessionHost == null)
                    {
                        // Inconsistent state: an id but no client object.
                        // BroadcastExcept(null) would mean "everyone",
                        // which would send the broadcast to the host too.
                        Logger?.Error("StorySync: session host id set but _sessionHost is null; ignoring cutscene report.");
                        return;
                    }

                    // A new start implies the previous scene ended. If
                    // its Go never fired, re-check the timeout first
                    // (the server has no tick — this is one of the two
                    // places the timeout is evaluated). Go may still
                    // fire for the old scene; the broadcast below
                    // supersedes it on the clients, so it is harmless.
                    if (!string.IsNullOrEmpty(_activeCutsceneName))
                    {
                        CheckCutsceneGoLocked();
                        ClearActiveCutsceneLocked();
                    }

                    _activeCutsceneName = cutsceneName;
                    _activeCutsceneProtagonist = protagonist ?? "";
                    _activeCutsceneOriginX = originX;
                    _activeCutsceneOriginY = originY;
                    _activeCutsceneOriginZ = originZ;
                    _activeCutsceneDurationMs = totalDurationMs;
                    _activeCutsceneBroadcastAtUtc = DateTime.UtcNow;
                    _activeCutsceneReadyIds.Clear();
                    _activeCutsceneGoSent = false;

                    BroadcastExcept(_sessionHost, StorySyncEvents.CutsceneBroadcast,
                        cutsceneName, _activeCutsceneProtagonist,
                        originX, originY, originZ, totalDurationMs);
                    Logger?.Info("StorySync: cutscene broadcast: " + cutsceneName
                        + " (host " + username + ", protagonist " + _activeCutsceneProtagonist
                        + ", origin " + originX + "," + originY + "," + originZ
                        + ", durationMs " + totalDurationMs + ").");

                    // Vacuous all-ready (host alone): Go fires now. The
                    // send is a no-op — BroadcastExcept with no other
                    // clients sends nothing — but the state is consistent.
                    CheckCutsceneGoLocked();
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnCutsceneDetected failed: " + ex);
            }
        }

        private void OnCutsceneReady(CustomEventReceivedArgs e)
        {
            try
            {
                if (e == null || e.Client == null)
                {
                    return;
                }

                string username;
                string cutsceneName;
                if (e.Args == null || e.Args.Length < 2
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out cutsceneName))
                {
                    return;
                }

                lock (_lock)
                {
                    if (string.IsNullOrEmpty(_activeCutsceneName))
                    {
                        return; // stale ready — no active cutscene
                    }
                    if (!string.Equals(cutsceneName, _activeCutsceneName, StringComparison.Ordinal))
                    {
                        return; // ready for an old / superseded scene
                    }
                    _activeCutsceneReadyIds.Add(PlayerIdOf(e.Client));
                    // Every Ready re-checks the Go condition (all ready
                    // or 10 s elapsed) — the server has no tick.
                    CheckCutsceneGoLocked();
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnCutsceneReady failed: " + ex);
            }
        }

        private void OnCutsceneSkipped(CustomEventReceivedArgs e)
        {
            try
            {
                if (e == null || e.Client == null)
                {
                    return;
                }

                string username;
                string cutsceneName;
                if (e.Args == null || e.Args.Length < 2
                    || !StorySyncEvents.TryGetString(e.Args, 0, out username)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out cutsceneName))
                {
                    return;
                }

                lock (_lock)
                {
                    // Only the session host's skip relays. A non-host
                    // skipping locally just ends their own playback;
                    // the server drops their CutsceneSkipped here.
                    if (!SamePlayer(e.Client, _sessionHostId))
                    {
                        return;
                    }
                    BroadcastAll(StorySyncEvents.CutsceneSkipBroadcast, cutsceneName, username);
                    Logger?.Info("StorySync: cutscene skip broadcast: " + cutsceneName
                        + " (skipped by " + username + ").");
                    ClearActiveCutsceneLocked();
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnCutsceneSkipped failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Helpers — callers must hold _lock
        // ------------------------------------------------------------------

        // Sends CutsceneGo when all currently-connected non-host clients
        // are ready, or when 10 s have elapsed since the broadcast.
        // Does nothing when there is no active cutscene or Go was already
        // sent. The active cutscene is NOT cleared here — it stays
        // recorded so a later host skip can still relay, and so the next
        // CutsceneDetected supersedes it cleanly.
        private void CheckCutsceneGoLocked()
        {
            if (string.IsNullOrEmpty(_activeCutsceneName) || _activeCutsceneGoSent)
            {
                return;
            }
            if (_sessionHost == null)
            {
                return;
            }

            bool allReady = true;
            int expectedCount = 0;
            Dictionary<int, Client> all = null;
            try
            {
                all = API.GetAllClients();
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: GetAllClients failed during cutscene Go check: " + ex);
            }
            if (all != null)
            {
                foreach (Client c in all.Values)
                {
                    if (c == null)
                    {
                        continue;
                    }
                    int id = PlayerIdOf(c);
                    if (id == 0 || SamePlayer(c, _sessionHostId))
                    {
                        continue; // the host never sends Ready
                    }
                    expectedCount++;
                    if (!_activeCutsceneReadyIds.Contains(id))
                    {
                        allReady = false;
                    }
                }
            }
            else
            {
                // Cannot enumerate clients: cannot prove all-ready.
                // Rely on the timeout only.
                allReady = false;
            }

            bool timedOut = (DateTime.UtcNow - _activeCutsceneBroadcastAtUtc).TotalSeconds
                >= CutsceneReadyTimeoutSeconds;

            if (!allReady && !timedOut)
            {
                return;
            }

            // Go to everyone except the host: the host is already
            // watching its own cutscene natively. (The shared doc says
            // "everyone"; the host's client would ignore it anyway — it
            // has no pending broadcast — but there is nothing for the
            // host to start.)
            BroadcastExcept(_sessionHost, StorySyncEvents.CutsceneGo,
                _activeCutsceneName, CutsceneGoStartDelayMs);
            Logger?.Info("StorySync: cutscene Go for " + _activeCutsceneName
                + " (" + (allReady ? "all " + expectedCount + " ready" : "10s timeout") + ").");
            _activeCutsceneGoSent = true;
        }

        private void ClearActiveCutsceneLocked()
        {
            _activeCutsceneName = null;
            _activeCutsceneProtagonist = "";
            _activeCutsceneOriginX = 0f;
            _activeCutsceneOriginY = 0f;
            _activeCutsceneOriginZ = 0f;
            _activeCutsceneDurationMs = 0;
            _activeCutsceneReadyIds.Clear();
            _activeCutsceneGoSent = false;
        }
    }
}
