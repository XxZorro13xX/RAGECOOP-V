// StorySync v2 — CutsceneSync (host cutscene broadcast, client side).
//
// When a cutscene starts on the SESSION HOST's game, every client plays
// the same cutscene locally, in sync. Non-hosts' cutscenes do NOT
// broadcast (the server only honors the session host's reports — see
// Server/CutsceneRelay.cs). There is no vote in v2.
//
// Handshake (see Shared/StorySyncEvents.cs for the wire layout):
//   1. The host's CutsceneWatcher detects a cutscene and sends
//      CutsceneDetected (name, protagonist, duration, origin). When
//      the watcher cannot name the scene (native-only mode), this
//      class tries the static map (Shared/CutsceneMap.cs) and sends
//      CutsceneDetected itself, with name="" when the map is
//      ambiguous — see ResolveFromMap.
//      v4.1: intro cutscenes are reported too — they start before the
//      mission flag goes true, and the old mission-active gate meant
//      they never broadcast. The server still only honors the session
//      host's reports.
//   2. The server broadcasts CutsceneBroadcast to the non-hosts.
//      This class REQUEST_CUTSCENE(name, 8) and polls
//      HAS_CUTSCENE_LOADED in Tick (never blocking), then replies
//      CutsceneReady(name).
//   3. When all clients are ready (or 10 s elapse — server side),
//      the server sends CutsceneGo(name, startDelayMs). This class
//      starts playback startDelayMs after receipt.
//   4. The host skipping sends CutsceneSkipped; the server relays
//      CutsceneSkipBroadcast; every client stops together.
//
// PLAYBACK NATIVE — VERIFIED, READ THIS:
//   The V2-Prototype called Function.Call(Hash.START_CUTSCENE, 0).
//   That member DOES exist in the bundled assembly after all:
//   libs/ScriptHookVDotNet3.dll (3.7.0.188) defines
//   Hash.START_CUTSCENE = 0x186d5cb5e7b0ff7b (verified by reflection
//   against the bundled DLL, 2026-12-01 — an earlier `strings` check
//   on 2026-11-30 missed it, and the first draft of this comment
//   wrongly said the member was absent). Playback here still uses
//   START_CUTSCENE_AT_COORDS, by choice, not necessity:
//     void START_CUTSCENE_AT_COORDS(float x, float y, float z, int flags)
//     Hash.START_CUTSCENE_AT_COORDS — present in the bundled assembly,
//     signature per the native DB (pyloader cutscene reference,
//     checked 2026-11-30), flags usually 0.
//   It also takes the broadcast origin, which is what we want: the
//   host's position at cutscene start. SET_CUTSCENE_ORIGIN is NOT
//   called as well — START_CUTSCENE_AT_COORDS sets the origin itself.
//   Two more corrections vs the prototype:
//   - HAS_CUTSCENE_LOADED() takes NO arguments per the native DB
//     (hash 0xc59f528e9ab9f339). The prototype's
//     HAS_CUTSCENE_LOADED(name) is the wrong arity; the named check
//     is HAS_THIS_CUTSCENE_LOADED(name). This file uses the no-arg form.
//   - No actor registration (REGISTER_ENTITY_FOR_CUTSCENE): the map's
//     Actors are cutscene handle strings, not ped handles we own.
//     The scene plays with its baked actors; see the protagonist
//     switch note below.
//
// Protagonist switch:
//   Before playing, the client's current protagonist (ped model hash
//   vs PedHash.Franklin / Michael / Trevor) is compared with the
//   broadcast protagonist. If different, the current ped is
//   snapshotted (model, position, heading, health, armor) and the
//   player model is changed with Game.Player.ChangeModel(Model)
//   (SHVDN3: public bool ChangeModel(Model model) — verified in the
//   SHVDN docs and present in the bundled assembly). The snapshot is
//   restored when the local cutscene ends or on skip. If the
//   protagonist already matches, no switch happens. Nobody's story
//   character is ever permanently changed.
//   The model load is polled in Tick (Switching state) — this file
//   never calls Script.Wait: resource ticks run on RAGECOOP's Main
//   script fiber, and blocking it would stall every resource.
//   Weapons are NOT snapshotted/restored (out of scope for v2 — the
//   switch is a model change, not a loadout change).
//
// Skip:
//   Host skip -> CutsceneSkipped -> CutsceneSkipBroadcast -> every
//   client runs STOP_CUTSCENE_IMMEDIATELY + restores its snapshot.
//   A NON-host skipping locally just ends their own playback (the
//   server drops non-host CutsceneSkipped); they desync and rejoin
//   freeroam. That is documented, not fixed: there is no re-sync.
//
// Map fallback (name resolution when the watcher cannot read a name):
//   Current protagonist + mission-active + the cutscene's order within
//   the current mission session, looked up in Shared/CutsceneMap.cs.
//   The result is used ONLY when it yields exactly one candidate
//   cutscene; otherwise name="" is sent (notify-only path: clients
//   show "name unknown" and do not play). The fallback becomes fully
//   reliable once cutscene origins are filled in from watcher logs
//   (a data task, not code) — no origins are invented here.
//
// Limits (documented, not worked around):
//   - A late joiner mid-cutscene gets nothing (the server sends no
//     cutscene state on connect).
//   - If the resource is unloaded mid-cutscene (OnStop), the
//     protagonist snapshot may not be restored — the player keeps the
//     switched model until they switch characters in story mode.
//     Do not unload mid-cutscene.
//   - Origin (0,0,0) means the host's position read failed: playback
//     is skipped with a notification rather than playing at the
//     middle of the ocean.
//   - No actor registration, so scenes that need the local player
//     registered as a cutscene entity may play with the wrong /
//     missing actor. Untested in-game.
//
// Threading (same discipline as MissionSyncClient):
//   - RegisterHandlers() runs on a background thread (OnStart): only
//     registers handlers, never calls natives.
//   - Custom-event handlers run on a background thread: they only
//     parse args, then API.QueueAction() the game-touching work.
//   - Tick() runs on the script thread (OnTick): watcher tick, load
//     wait, Go countdown, model-load wait, end detection, restore.
//   - Nothing in this file throws out of a handler or Tick().
//
// C# 7.3, net48 (matches StorySync.Client).

using GTA;
using GTA.Math;
using GTA.Native;
using RageCoop.Client.Scripting;
using System;
using System.Collections.Generic;

namespace StorySync.Client
{
    public sealed class CutsceneSync
    {
        // ------------------------------------------------------------------
        // Tuning constants
        // ------------------------------------------------------------------

        // How long to wait for HAS_CUTSCENE_LOADED after REQUEST_CUTSCENE.
        private const int LoadTimeoutMs = 10000;

        // How long to wait for a protagonist model to load before giving up.
        private const int ModelLoadTimeoutMs = 3000;

        // flags arg for REQUEST_CUTSCENE — usually 8 (same as the
        // mission scripts and the V2-Prototype).
        private const int RequestFlags = 8;

        // flags arg for START_CUTSCENE_AT_COORDS — usually 0.
        private const int StartFlags = 0;

        // ------------------------------------------------------------------
        // State
        // ------------------------------------------------------------------

        private enum PlaybackState
        {
            Idle,       // nothing pending
            Loading,    // REQUEST_CUTSCENE sent, polling HAS_CUTSCENE_LOADED
            Loaded,     // loaded + CutsceneReady sent, waiting for CutsceneGo
            WaitingGo,  // CutsceneGo received, counting down startDelayMs
            Switching,  // switching protagonist, polling the model load
            Playing     // local cutscene playing, watching for its end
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
        private readonly CutsceneWatcher _watcher;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        private bool _stopped;
        private bool _handlersRegistered;

        private PlaybackState _state = PlaybackState.Idle;

        // The broadcast we are currently working on.
        private string _broadcastName = "";
        private string _broadcastProtagonist = "";
        private Vector3 _broadcastOrigin = Vector3.Zero;
        private int _broadcastDurationMs;

        // Load wait (Loading state).
        private int _loadStartedGameTime;

        // Go countdown (set by HandleGo, consumed by DriveGoCountdown).
        private bool _goPending;
        private int _goReceivedGameTime;
        private int _goDelayMs;

        // Protagonist switch (Switching state).
        private Model _switchModel;
        private int _switchStartedGameTime;
        private ProtagonistSnapshot _snapshot;
        private bool _switched; // ChangeModel succeeded; a restore is owed

        // Currently playing scene.
        private string _playingName = "";

        // Restore owed after a switch (model not yet loaded when the
        // scene ended — polled in Tick, independent of _state).
        private bool _restorePending;
        private ProtagonistSnapshot _restoreSnapshot;
        private Model _restoreModel;
        private int _restoreStartedGameTime;

        // Map fallback: cutscene order within the current mission session.
        private bool _wasMissionActive;
        private int _missionCutsceneIndex;

        // v4 — parallel mode (set by ParallelMissionClient on entering /
        // leaving parallel mode). DECISION (Dec 3): in parallel mode the
        // two instances play their own cutscenes concurrently — when
        // true, HandleBroadcast does NOT auto-play a broadcast cutscene
        // the local instance is also playing (same name, or an active
        // local cutscene whose name the watcher could not read). The
        // shared-skip relay stays active: HandleSkipBroadcast is
        // unchanged, so a skip by one player still stops the other's
        // playback. OPEN QUESTION (go/no-go test F11): whether two
        // clients can play the same cutscene concurrently, and what
        // happens when the two playbacks skew by a few seconds — this
        // guard only skips auto-play when the local instance is ALREADY
        // in a cutscene at broadcast time; if the broadcast arrives
        // first, v2 auto-play runs and the mission script may then play
        // the same scene a second time. The watcher still detects local
        // cutscenes (and still sends CutsceneDetected / CutsceneSkipped)
        // in parallel mode; the server only honors the session host's
        // reports, so a non-host's detection is ignored server-side.
        public bool ParallelMode { get; set; }

        // v4.3 — stuck-cutscene watchdog (safety net; see
        // CutsceneWatcher). Enabled by MissionSyncClient while on a
        // server. Delegates to the watcher, which owns the stall
        // tracking and the stop + fade-in.
        public bool WatchdogEnabled
        {
            get { return _watcher != null && _watcher.WatchdogEnabled; }
            set { if (_watcher != null) { _watcher.WatchdogEnabled = value; } }
        }

        /// <summary>
        /// v4.3 — true when a cutscene is active and its time has not
        /// advanced for at least CutsceneWatcher.StuckCutsceneThresholdMs.
        /// The parallel client uses this to stop waiting on a cutscene
        /// that is not playing. Never throws.
        /// </summary>
        public bool IsCutsceneStuck()
        {
            try
            {
                return _watcher != null && _watcher.IsCutsceneStuck();
            }
            catch (Exception)
            {
                return false;
            }
        }

        public CutsceneSync(Action<string> log, Func<string> usernameProvider)
        {
            _log = log ?? delegate (string s) { };
            _usernameProvider = usernameProvider;
            _watcher = new CutsceneWatcher(_log, _usernameProvider);
            _watcher.SendToServer = true;
            _watcher.CutsceneStarted += OnWatcherCutsceneStarted;
        }

        // ------------------------------------------------------------------
        // Public API — wired by MissionSyncClient (OnStart / OnTick / OnStop)
        // ------------------------------------------------------------------

        public void RegisterHandlers()
        {
            if (_handlersRegistered)
            {
                return;
            }
            _handlersRegistered = true;
            try
            {
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneBroadcast, OnCutsceneBroadcast);
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneGo, OnCutsceneGo);
                API.RegisterCustomEventHandler(StorySyncEvents.CutsceneSkipBroadcast, OnCutsceneSkipBroadcast);
                Log("CutsceneSync: handlers registered.");
            }
            catch (Exception ex)
            {
                LogOnce("register", "CutsceneSync: RegisterHandlers failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Runs on the script thread (MissionSyncClient.OnTick).
        /// Never throws.
        /// </summary>
        public void Tick()
        {
            if (_stopped)
            {
                return;
            }
            try
            {
                _watcher.Tick();

                // v4.1: reset a tentative intro session. OnWatcher-
                // CutsceneStarted treats a cutscene that starts while
                // the mission flag is false as the first cutscene of a
                // possible mission — but if no mission follows (ambient
                // cutscene), the counter must not poison the next real
                // mission's order. Reset once no cutscene is active and
                // no mission is active (during a real mission the flag
                // is true, and during its intro cutscene the cutscene is
                // active, so neither resets mid-mission).
                if (_wasMissionActive && _missionCutsceneIndex > 0)
                {
                    bool missionActiveNow = false;
                    bool cutsceneActiveNow = false;
                    try
                    {
                        missionActiveNow = Game.IsMissionActive;
                    }
                    catch (Exception)
                    {
                        // Best effort; a failed read skips the reset.
                        missionActiveNow = true;
                    }
                    try
                    {
                        cutsceneActiveNow = Game.IsCutsceneActive;
                    }
                    catch (Exception)
                    {
                        // Best effort; a failed read skips the reset.
                        cutsceneActiveNow = true;
                    }
                    if (!missionActiveNow && !cutsceneActiveNow)
                    {
                        _wasMissionActive = false;
                        _missionCutsceneIndex = 0;
                    }
                }

                // A pending protagonist restore runs first and is
                // independent of the playback state machine.
                if (_restorePending)
                {
                    DriveRestore();
                }

                if (_state == PlaybackState.Loading)
                {
                    DriveLoadWait();
                }
                if (_goPending
                    && (_state == PlaybackState.Loaded || _state == PlaybackState.WaitingGo))
                {
                    DriveGoCountdown();
                }
                if (_state == PlaybackState.Switching)
                {
                    DriveModelLoad();
                }
                if (_state == PlaybackState.Playing)
                {
                    DetectLocalEnd();
                }
            }
            catch (Exception ex)
            {
                LogOnce("tick", "CutsceneSync: Tick failed: " + ex.Message);
            }
        }

        public void Stop()
        {
            _stopped = true;
            try
            {
                _watcher.Stop();
            }
            catch (Exception ex)
            {
                LogOnce("stop", "CutsceneSync: watcher Stop failed: " + ex.Message);
            }
            // OnStop runs on a background thread: no natives here. Best
            // effort only — queue the stop for the script thread. If the
            // resource is unloaded mid-cutscene the queued action may
            // never run and the snapshot is NOT restored (see the header
            // limit); the cutscene itself still ends on its own.
            try
            {
                API.QueueAction(() =>
                {
                    try
                    {
                        AbandonCurrent("stopping");
                    }
                    catch (Exception ex)
                    {
                        LogOnce("stop", "CutsceneSync: queued Stop failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("stop", "CutsceneSync: QueueAction in Stop failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Protagonist helpers (also used by CutsceneWatcher for its
        // CutsceneDetected payload).
        // ------------------------------------------------------------------

        /// <summary>
        /// This client's CURRENT protagonist from the ped model, or ""
        /// when the model is not one of the three protagonists.
        /// Never throws.
        /// </summary>
        public static string ResolveCurrentProtagonist()
        {
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !character.Exists())
                {
                    return "";
                }
                // PedHash is a uint-backed enum and the Franklin/Trevor
                // hashes exceed int.MaxValue, so the cast to int MUST be
                // unchecked — a plain (int)PedHash.X is a compile error
                // (CS0221). Model.Hash is the same bit pattern as int.
                int hash = character.Model.Hash;
                if (hash == unchecked((int)PedHash.Franklin))
                {
                    return "Franklin";
                }
                if (hash == unchecked((int)PedHash.Michael))
                {
                    return "Michael";
                }
                if (hash == unchecked((int)PedHash.Trevor))
                {
                    return "Trevor";
                }
                return "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// The ped Model for a protagonist name, or null when the name
        /// is not one of the three protagonists. Never throws.
        /// </summary>
        public static Model ModelForProtagonist(string protagonist)
        {
            try
            {
                if (protagonist == "Franklin")
                {
                    return new Model(PedHash.Franklin);
                }
                if (protagonist == "Michael")
                {
                    return new Model(PedHash.Michael);
                }
                if (protagonist == "Trevor")
                {
                    return new Model(PedHash.Trevor);
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Server -> client events (background thread: parse, then queue)
        // ------------------------------------------------------------------

        private void OnCutsceneBroadcast(CustomEventReceivedArgs e)
        {
            try
            {
                string name;
                string protagonist;
                float ox;
                float oy;
                float oz;
                int durationMs;
                if (e == null || e.Args == null || e.Args.Length < 6
                    || !StorySyncEvents.TryGetString(e.Args, 0, out name)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out protagonist)
                    || !StorySyncEvents.TryGetFloat(e.Args, 2, out ox)
                    || !StorySyncEvents.TryGetFloat(e.Args, 3, out oy)
                    || !StorySyncEvents.TryGetFloat(e.Args, 4, out oz)
                    || !StorySyncEvents.TryGetInt(e.Args, 5, out durationMs))
                {
                    LogOnce("broadcast-args", "CutsceneSync: CutsceneBroadcast had bad args, ignoring.");
                    return;
                }
                string n = name;
                string p = protagonist;
                float x = ox;
                float y = oy;
                float z = oz;
                int d = durationMs;
                API.QueueAction(() =>
                {
                    try
                    {
                        HandleBroadcast(n, p, new Vector3(x, y, z), d);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("broadcast", "CutsceneSync: HandleBroadcast failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("broadcast", "CutsceneSync: OnCutsceneBroadcast failed: " + ex.Message);
            }
        }

        private void OnCutsceneGo(CustomEventReceivedArgs e)
        {
            try
            {
                string name;
                int startDelayMs;
                if (e == null || e.Args == null || e.Args.Length < 2
                    || !StorySyncEvents.TryGetString(e.Args, 0, out name)
                    || !StorySyncEvents.TryGetInt(e.Args, 1, out startDelayMs))
                {
                    LogOnce("go-args", "CutsceneSync: CutsceneGo had bad args, ignoring.");
                    return;
                }
                string n = name;
                int delay = startDelayMs;
                API.QueueAction(() =>
                {
                    try
                    {
                        HandleGo(n, delay);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("go", "CutsceneSync: HandleGo failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("go", "CutsceneSync: OnCutsceneGo failed: " + ex.Message);
            }
        }

        private void OnCutsceneSkipBroadcast(CustomEventReceivedArgs e)
        {
            try
            {
                string name;
                string skippedBy;
                if (e == null || e.Args == null || e.Args.Length < 2
                    || !StorySyncEvents.TryGetString(e.Args, 0, out name)
                    || !StorySyncEvents.TryGetString(e.Args, 1, out skippedBy))
                {
                    LogOnce("skip-args", "CutsceneSync: CutsceneSkipBroadcast had bad args, ignoring.");
                    return;
                }
                string n = name;
                string by = skippedBy;
                API.QueueAction(() =>
                {
                    try
                    {
                        HandleSkipBroadcast(n, by);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("skip", "CutsceneSync: HandleSkipBroadcast failed: " + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                LogOnce("skip", "CutsceneSync: OnCutsceneSkipBroadcast failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Handlers, applied on the script thread
        // ------------------------------------------------------------------

        private void HandleBroadcast(string cutsceneName, string protagonist, Vector3 origin, int durationMs)
        {
            // v4.3 — parallel mode: NEVER auto-play a broadcast and
            // NEVER touch the cutscene system (no AbandonCurrent, no
            // REQUEST_CUTSCENE). The parallel model is "each instance
            // plays its own cutscene" — the non-host's local instance
            // is playing (or about to play) this same scene, so
            // auto-play is always wrong here, and AbandonCurrent's
            // REMOVE_CUTSCENE can corrupt a local cutscene that is
            // just starting. ROOT CAUSE (Dec 3 test 3 run 2): the
            // broadcast arrived the SAME TICK the rig's tonya_mcs_1
            // started, so the old IsCutsceneActive suppression check
            // read false and the flow fell through to AbandonCurrent
            // (a no-op that time only because CutsceneSync happened
            // to be Idle — had it been Loading, REMOVE_CUTSCENE would
            // have run against the just-starting local scene). The
            // old "different name falls through to v2 auto-play" was
            // a ghost-mode holdover: in parallel mode the instances
            // play the same mission, so a differing name means the
            // instances have diverged, and interrupting the local
            // scene to play the host's is still wrong. Log + notify
            // only; the local instance's own cutscene is the show.
            if (ParallelMode)
            {
                Log("CutsceneSync: parallel mode — host is in a cutscene"
                    + (string.IsNullOrEmpty(cutsceneName) ? " (name unknown)" : " (" + cutsceneName + ")")
                    + "; not auto-playing (local instance plays its own).");
                Notify("~y~StorySync:~s~ Host is in a cutscene"
                    + (string.IsNullOrEmpty(cutsceneName) ? " (name unknown)." : " (" + cutsceneName + ")."));
                return;
            }

            // A new broadcast supersedes whatever was pending: a Go
            // that was still counting down, a load still in flight, or
            // a scene already playing (the host has moved on — the old
            // scene is over, so stop it rather than playing it late).
            AbandonCurrent("new broadcast");

            if (string.IsNullOrEmpty(cutsceneName))
            {
                // Notify-only path: the host is in a cutscene the server
                // cannot name (watcher in native-only mode, map fallback
                // ambiguous). Nothing to load or play.
                Log("CutsceneSync: host is in a cutscene (name unknown) — cannot play it here.");
                Notify("~y~StorySync:~s~ Host is in a cutscene (name unknown) — cannot play it here.");
                return;
            }

            _broadcastName = cutsceneName;
            _broadcastProtagonist = protagonist ?? "";
            _broadcastOrigin = origin;
            _broadcastDurationMs = durationMs;
            _goPending = false;

            try
            {
                Function.Call(Hash.REQUEST_CUTSCENE, cutsceneName, RequestFlags);
            }
            catch (Exception ex)
            {
                LogOnce("request", "CutsceneSync: REQUEST_CUTSCENE failed for " + cutsceneName + ": " + ex.Message);
                Notify("~y~StorySync:~s~ Could not load the host's cutscene.");
                _broadcastName = "";
                return;
            }
            _loadStartedGameTime = Game.GameTime;
            _state = PlaybackState.Loading;
            Log("CutsceneSync: requested cutscene " + cutsceneName
                + " (protagonist " + _broadcastProtagonist
                + ", origin " + origin + ", durationMs " + _broadcastDurationMs + ").");
        }

        private void HandleGo(string cutsceneName, int startDelayMs)
        {
            if (_state == PlaybackState.Idle)
            {
                // Go for a scene we never loaded (load timed out, or the
                // broadcast never arrived). Nothing to play.
                Log("CutsceneSync: CutsceneGo for " + cutsceneName + " but nothing is pending — ignoring.");
                return;
            }
            if (!string.Equals(cutsceneName, _broadcastName, StringComparison.Ordinal))
            {
                Log("CutsceneSync: CutsceneGo name mismatch (got " + cutsceneName
                    + ", pending " + _broadcastName + ") — ignoring.");
                return;
            }
            // The countdown runs in Tick so the delay is honored even
            // when Go arrives while the cutscene is still loading.
            _goPending = true;
            _goReceivedGameTime = Game.GameTime;
            _goDelayMs = startDelayMs < 0 ? 0 : startDelayMs;
            if (_state == PlaybackState.Loaded)
            {
                _state = PlaybackState.WaitingGo;
            }
            Log("CutsceneSync: Go for " + cutsceneName + ", starting in " + _goDelayMs + "ms.");
        }

        private void HandleSkipBroadcast(string cutsceneName, string skippedBy)
        {
            if (_state == PlaybackState.Idle && !_restorePending)
            {
                return; // nothing playing or pending — nothing to stop
            }
            // Stop only for the scene we are playing/loading, or for an
            // unnamed skip (native-only host: the name is unknown, so a
            // name match is impossible — stop whatever synced scene is
            // active). A skip for a different named scene is ignored.
            bool relevant = string.IsNullOrEmpty(cutsceneName)
                || string.Equals(cutsceneName, _broadcastName, StringComparison.Ordinal)
                || string.Equals(cutsceneName, _playingName, StringComparison.Ordinal);
            if (!relevant)
            {
                Log("CutsceneSync: skip broadcast for " + cutsceneName
                    + " (playing " + _playingName + ") — ignoring.");
                return;
            }
            string by = string.IsNullOrEmpty(skippedBy) ? "The host" : skippedBy;
            Log("CutsceneSync: " + by + " skipped the cutscene — stopping together.");
            AbandonCurrent("host skip");
            Notify("~y~StorySync:~s~ " + by + " skipped the cutscene.");
        }

        // ------------------------------------------------------------------
        // Tick drivers (script thread)
        // ------------------------------------------------------------------

        private void DriveLoadWait()
        {
            bool loaded = false;
            try
            {
                // No-arg form per the native DB (see the header note).
                loaded = Function.Call<bool>(Hash.HAS_CUTSCENE_LOADED);
            }
            catch (Exception ex)
            {
                LogOnce("hasloaded", "CutsceneSync: HAS_CUTSCENE_LOADED failed: " + ex.Message);
            }

            if (loaded)
            {
                _state = PlaybackState.Loaded;
                SendReady();
                return;
            }

            if (ElapsedMs(Game.GameTime, _loadStartedGameTime) >= LoadTimeoutMs)
            {
                Log("CutsceneSync: cutscene " + _broadcastName + " did not load in "
                    + LoadTimeoutMs + "ms — giving up.");
                Notify("~y~StorySync:~s~ Could not load the host's cutscene — staying in freeroam.");
                try
                {
                    Function.Call(Hash.REMOVE_CUTSCENE);
                }
                catch (Exception)
                {
                    // Best effort.
                }
                _state = PlaybackState.Idle;
                _goPending = false;
                _broadcastName = "";
            }
        }

        private void DriveGoCountdown()
        {
            if (ElapsedMs(Game.GameTime, _goReceivedGameTime) < _goDelayMs)
            {
                return;
            }
            // Countdown done. BeginStart may defer (a protagonist
            // restore is still pending) — _goPending stays true until
            // it actually starts.
            BeginStart();
        }

        private void DriveModelLoad()
        {
            if (_switchModel == null)
            {
                _state = PlaybackState.Idle;
                return;
            }

            bool loaded = false;
            try
            {
                loaded = _switchModel.IsLoaded;
            }
            catch (Exception ex)
            {
                LogOnce("modelload", "CutsceneSync: model IsLoaded check failed: " + ex.Message);
            }

            if (loaded)
            {
                Model model = _switchModel;
                _switchModel = null;
                bool ok = false;
                try
                {
                    ok = Game.Player.ChangeModel(model);
                }
                catch (Exception ex)
                {
                    LogOnce("changemodel", "CutsceneSync: ChangeModel failed: " + ex.Message);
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
                    AbortStart("could not switch character");
                    return;
                }
                _switched = true;
                Log("CutsceneSync: switched protagonist to " + _broadcastProtagonist + ".");
                StartPlayback();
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
                AbortStart("character model did not load in time");
            }
        }

        private void DetectLocalEnd()
        {
            bool active = true;
            try
            {
                active = Game.IsCutsceneActive;
            }
            catch (Exception ex)
            {
                LogOnce("isactive", "CutsceneSync: Game.IsCutsceneActive failed: " + ex.Message);
                return; // do not end on a failed read
            }
            if (active)
            {
                return;
            }

            // Finished, or skipped locally. A non-host skipping locally
            // just ends their own playback — they desync and rejoin
            // freeroam; the server is NOT told (only the host's skip
            // relays, and the watcher sends it).
            bool skipped = false;
            try
            {
                skipped = Function.Call<bool>(Hash.WAS_CUTSCENE_SKIPPED);
            }
            catch (Exception)
            {
                // Best effort; the flag may already have reset.
            }
            Log("CutsceneSync: local playback of " + _playingName + " ended"
                + (skipped ? " (skipped locally)" : "") + ".");
            try
            {
                Function.Call(Hash.REMOVE_CUTSCENE);
            }
            catch (Exception)
            {
                // Best effort.
            }
            RestoreSnapshot();
            _playingName = "";
            _state = PlaybackState.Idle;
        }

        // ------------------------------------------------------------------
        // Playback
        // ------------------------------------------------------------------

        private void BeginStart()
        {
            if (_restorePending)
            {
                // A previous scene's protagonist restore is still in
                // flight. Wait for it — starting now would snapshot the
                // wrong (still-switched) model. _goPending stays true
                // and DriveGoCountdown retries next tick.
                return;
            }
            _goPending = false;

            if (IsZeroOrigin(_broadcastOrigin))
            {
                // The host's position read failed: playing at (0,0,0)
                // would be the middle of the ocean. Skip, don't guess.
                AbortStart("cutscene origin unknown");
                return;
            }

            string required = _broadcastProtagonist ?? "";
            string mine = ResolveCurrentProtagonist();
            if (!string.IsNullOrEmpty(required)
                && !string.Equals(required, mine, StringComparison.Ordinal))
            {
                Model model = ModelForProtagonist(required);
                if (model == null)
                {
                    AbortStart("unknown protagonist '" + required + "'");
                    return;
                }
                SnapshotCurrentProtagonist();
                if (!_snapshot.Valid)
                {
                    AbortStart("could not snapshot current character");
                    return;
                }
                try
                {
                    model.Request(500);
                }
                catch (Exception ex)
                {
                    LogOnce("modelrequest", "CutsceneSync: model Request failed: " + ex.Message);
                }
                _switchModel = model;
                _switchStartedGameTime = Game.GameTime;
                _state = PlaybackState.Switching;
                Log("CutsceneSync: switching protagonist " + mine + " -> " + required
                    + " before playing " + _broadcastName + ".");
                return;
            }

            StartPlayback();
        }

        private void StartPlayback()
        {
            try
            {
                // VERIFIED playback native (see the header note):
                // START_CUTSCENE_AT_COORDS(x, y, z, flags), flags 0.
                // The V2-Prototype's Hash.START_CUTSCENE does not exist
                // in the bundled SHVDN3 assembly.
                Function.Call(Hash.START_CUTSCENE_AT_COORDS,
                    _broadcastOrigin.X, _broadcastOrigin.Y, _broadcastOrigin.Z, StartFlags);
            }
            catch (Exception ex)
            {
                LogOnce("start", "CutsceneSync: START_CUTSCENE_AT_COORDS failed: " + ex.Message);
                Notify("~y~StorySync:~s~ Could not start the cutscene here.");
                RestoreSnapshot();
                _state = PlaybackState.Idle;
                return;
            }
            _playingName = _broadcastName;
            _state = PlaybackState.Playing;
            Log("CutsceneSync: playing " + _broadcastName + " at " + _broadcastOrigin + ".");
        }

        private void AbortStart(string reason)
        {
            Log("CutsceneSync: not playing " + _broadcastName + ": " + reason + ".");
            Notify("~y~StorySync:~s~ Could not play the host's cutscene (" + reason + ") — staying in freeroam.");
            try
            {
                Function.Call(Hash.REMOVE_CUTSCENE);
            }
            catch (Exception)
            {
                // Best effort.
            }
            // The snapshot was taken but the model never changed (or the
            // start failed before switching): nothing to restore.
            _snapshot = new ProtagonistSnapshot();
            _switched = false;
            _state = PlaybackState.Idle;
            _goPending = false;
            _broadcastName = "";
        }

        /// <summary>
        /// Stops any synced playback / pending load / pending Go and
        /// restores the protagonist snapshot. Used when a new broadcast
        /// supersedes, on host skip, and on Stop(). Never throws.
        /// </summary>
        private void AbandonCurrent(string reason)
        {
            if (_state == PlaybackState.Idle && !_restorePending)
            {
                return;
            }
            Log("CutsceneSync: abandoning current cutscene (" + reason + ").");
            if (_state == PlaybackState.Playing)
            {
                try
                {
                    Function.Call(Hash.STOP_CUTSCENE_IMMEDIATELY);
                }
                catch (Exception)
                {
                    // Best effort.
                }
            }
            try
            {
                Function.Call(Hash.REMOVE_CUTSCENE);
            }
            catch (Exception)
            {
                // Best effort.
            }
            if (_switchModel != null)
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
            }
            RestoreSnapshot();
            _playingName = "";
            _state = PlaybackState.Idle;
            _goPending = false;
            _broadcastName = "";
        }

        // ------------------------------------------------------------------
        // Protagonist snapshot / restore
        // ------------------------------------------------------------------

        private void SnapshotCurrentProtagonist()
        {
            _snapshot = new ProtagonistSnapshot();
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !character.Exists())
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
                LogOnce("snapshot", "CutsceneSync: snapshot failed: " + ex.Message);
                _snapshot = new ProtagonistSnapshot();
            }
        }

        /// <summary>
        /// Restores the snapshotted protagonist (model, position,
        /// heading, health, armor). If the snapshot model is not loaded
        /// yet, the restore is deferred to Tick (DriveRestore) instead
        /// of blocking. Never throws.
        /// </summary>
        private void RestoreSnapshot()
        {
            if (!_snapshot.Valid)
            {
                return;
            }
            if (!_switched)
            {
                // Snapshot taken but the model never changed: nothing
                // to undo.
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
                LogOnce("restore", "CutsceneSync: restore model Request failed: " + ex.Message);
            }
            if (model == null)
            {
                _restorePending = false;
                Log("CutsceneSync: could not restore protagonist model — player keeps the switched character.");
                Notify("~r~StorySync:~s~ Could not restore your character after the cutscene. Switch characters in story mode to fix it.");
                return;
            }
            _restoreModel = model;
            _restoreStartedGameTime = Game.GameTime;
            _restorePending = true;
            // Try immediately (the model was loaded seconds ago, so this
            // usually completes on the same tick); DriveRestore retries.
            DriveRestore();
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
                LogOnce("restore", "CutsceneSync: restore model IsLoaded check failed: " + ex.Message);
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
                    Log("CutsceneSync: protagonist model did not load for restore — player keeps the switched character.");
                    Notify("~r~StorySync:~s~ Could not restore your character after the cutscene. Switch characters in story mode to fix it.");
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
                LogOnce("restore", "CutsceneSync: restore ChangeModel failed: " + ex.Message);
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
                Log("CutsceneSync: restore ChangeModel failed — player keeps the switched character.");
                Notify("~r~StorySync:~s~ Could not restore your character after the cutscene. Switch characters in story mode to fix it.");
                return;
            }

            // Apply the snapshotted state to the restored ped. Each
            // set is individually guarded — a partial restore beats none.
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character != null && character.Exists())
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
                LogOnce("restore", "CutsceneSync: applying snapshot failed: " + ex.Message);
            }
            Log("CutsceneSync: protagonist restored.");
        }

        // ------------------------------------------------------------------
        // Watcher edge: mission-session counting + map fallback
        // ------------------------------------------------------------------

        private void OnWatcherCutsceneStarted(string name)
        {
            try
            {
                bool missionActive = false;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception)
                {
                    // Best effort.
                }
                if (!missionActive)
                {
                    // v4.1: an intro cutscene starts BEFORE the mission
                    // flag goes true — the old code returned here, so
                    // intro cutscenes never reported and never broadcast
                    // (Dec 3 playtest: the tonya1 intro started at
                    // 19:28:03, the flag flipped ~41 s later). Report it
                    // anyway: the server only broadcasts the session
                    // host's reports, so a non-host's report is ignored
                    // there. Treat it as the first cutscene of a possible
                    // mission session (index 1 below); Tick resets the
                    // tentative session if no mission follows. The name
                    // stays unknown unless the map resolves it uniquely
                    // (it almost never does — see ResolveFromMap); an
                    // unknown name is sent as "" (notify-only).
                    _wasMissionActive = true;
                    _missionCutsceneIndex = 0; // incremented below to 1
                }
                if (!_wasMissionActive)
                {
                    _missionCutsceneIndex = 0; // new mission session
                }
                _wasMissionActive = true;
                _missionCutsceneIndex++;

                if (name != null)
                {
                    return; // watcher already sent CutsceneDetected
                }
                if (_watcher.MemoryReaderActive)
                {
                    // The name may resolve a few ticks from now and the
                    // watcher will send it then. Do not send a fallback
                    // first — it would double-report the same scene.
                    return;
                }

                // Native-only mode: the watcher cannot name the scene.
                // Try the static map; send name="" when it is ambiguous.
                string protagonist = ResolveCurrentProtagonist();
                string resolved = ResolveFromMap(protagonist, _missionCutsceneIndex);
                if (resolved != null)
                {
                    Log("CutsceneSync: map fallback resolved cutscene #" + _missionCutsceneIndex
                        + " for " + protagonist + " as " + resolved + ".");
                }
                else
                {
                    Log("CutsceneSync: map fallback found no unique cutscene #" + _missionCutsceneIndex
                        + " for " + protagonist + " — sending empty name (notify-only).");
                }
                SendDetected(resolved ?? "", protagonist);
                _watcher.MarkReported();
            }
            catch (Exception ex)
            {
                LogOnce("fallback", "CutsceneSync: OnWatcherCutsceneStarted failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Static-map name resolution. Returns the cutscene name ONLY
        /// when exactly one candidate exists for this protagonist at
        /// this order within a mission; otherwise null (ambiguous or
        /// none — the caller sends name=""). Never invents a name.
        /// The fallback becomes fully reliable once cutscene origins
        /// are filled in from watcher logs (a data task, not code).
        /// </summary>
        private static string ResolveFromMap(string protagonist, int order)
        {
            if (string.IsNullOrEmpty(protagonist) || order < 1)
            {
                return null;
            }
            try
            {
                string found = null;
                int count = 0;
                foreach (MissionCutscene mission in CutsceneMap.ByScript.Values)
                {
                    if (mission == null || mission.Cutscenes == null)
                    {
                        continue;
                    }
                    if (string.IsNullOrEmpty(mission.Protagonist))
                    {
                        continue;
                    }
                    // Protagonist strings are like "Franklin",
                    // "Franklin (Michael introduced)", "Michael (+ Franklin)".
                    if (mission.Protagonist.IndexOf(protagonist, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    foreach (CutsceneInfo info in mission.Cutscenes)
                    {
                        if (info != null && info.Order == order)
                        {
                            count++;
                            found = info.Name;
                        }
                    }
                }
                return count == 1 ? found : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void SendDetected(string cutsceneName, string protagonist)
        {
            try
            {
                string username = "";
                try
                {
                    username = _usernameProvider != null ? _usernameProvider() : "";
                }
                catch (Exception)
                {
                    username = "";
                }
                Vector3 origin = _watcher.StartedPosition;
                int durationMs = _watcher.LastTotalDurationMs;
                API.SendCustomEvent(StorySyncEvents.CutsceneDetected,
                    username ?? "", cutsceneName ?? "", protagonist ?? "", durationMs,
                    origin.X, origin.Y, origin.Z);
            }
            catch (Exception ex)
            {
                LogOnce("senddetected", "CutsceneSync: sending CutsceneDetected failed: " + ex.Message);
            }
        }

        private void SendReady()
        {
            try
            {
                string username = "";
                try
                {
                    username = _usernameProvider != null ? _usernameProvider() : "";
                }
                catch (Exception)
                {
                    username = "";
                }
                API.SendCustomEvent(StorySyncEvents.CutsceneReady, username ?? "", _broadcastName);
                Log("CutsceneSync: ready for " + _broadcastName + ".");
            }
            catch (Exception ex)
            {
                LogOnce("sendready", "CutsceneSync: sending CutsceneReady failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static bool IsZeroOrigin(Vector3 origin)
        {
            return origin.X == 0f && origin.Y == 0f && origin.Z == 0f;
        }

        /// <summary>
        /// Game.GameTime wraps after ~24 days of continuous play. A
        /// wrapped elapsed time is reported as int.MaxValue (wait over)
        /// rather than a huge negative — same convention as
        /// MissionSyncClient's 500 ms edge guard.
        /// </summary>
        private static int ElapsedMs(int now, int since)
        {
            int elapsed = now - since;
            if (elapsed < 0)
            {
                return int.MaxValue;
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
                LogOnce("notify", "CutsceneSync: notification failed: " + ex.Message);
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
