// StorySync v4 — ParallelMissionClient (client side, parallel mode).
//
// PARALLEL INSTANCES (FULL-INTEGRATION-RESEARCH.md §2, Cole's Dec 3
// decision): when the host starts a mission that has a parallel profile
// (Shared/MissionProfiles.cs), a non-host does NOT ghost-join — it runs
// a second, independent, fully-live instance of the same mission script
// locally (START_NEW_SCRIPT), with its player-driven mission vehicles
// offset ~5 m lateral (re-applied every tick) and its peds +
// recording-driven vehicles shadowed by the v3 gate (which the v4 gate
// patch exempts offset-model vehicles from). Ghost mode (v3,
// SharedMissionClient) stays as the fallback for missions with no
// parallel profile — this class never duplicates ghost logic; it
// returns false from TryHandleMissionStarted and MissionSyncClient
// falls through to the ghost join.
//
// DECISION (recorded, Dec 3): in parallel mode the two instances play
// their own cutscenes concurrently — CutsceneSync.ParallelMode (see
// CutsceneSync.cs) suppresses the broadcast auto-play when the local
// instance is already playing the same cutscene. The shared-skip relay
// stays active (a skip by one player still relays to the other).
// OPEN QUESTION (go/no-go test F11): whether two clients can play
// armenian_1_int concurrently without the game or RAGECOOP breaking,
// and what happens when the two cutscenes skew by a few seconds (the
// guard only skips auto-play when the local instance is ALREADY in a
// cutscene; if the broadcast arrives first, v2 auto-play runs and the
// mission script may then play the same scene a second time).
//
// What this class does, in order (research §3/§4/§5):
//   1. Mode selection (TryHandleMissionStarted / TryHandleMissionState):
//      profile exists AND ParallelEnabled -> PARALLEL; else false (ghost).
//   2. Join (non-host): protagonist switch (CutsceneSync discipline —
//      snapshot/restore + Game.Player.ChangeModel, copied pattern),
//      teleport next to the host (SharedMissionClient pattern: retry up
//      to 10 s, never in a vehicle, never mid-cutscene), then start the
//      local instance (DOES_SCRIPT_EXIST -> REQUEST_SCRIPT -> poll
//      HAS_SCRIPT_LOADED -> guard threads == 0 -> START_NEW_SCRIPT(name,
//      1828) -> SET_SCRIPT_AS_NO_LONGER_NEEDED). The host plays normally
//      (HandleHostMissionStart — no switch, no teleport, no instance).
//   3. Car choice (armenian1): the host polls Global_98895 for a change
//      and relays it (CarChoice); the non-host writes it before its own
//      choice point. The VALUE semantics of Global_98895 are UNVERIFIED
//      (profile Notes) — the raw int is relayed verbatim, and a
//      divergence (non-host already chose differently) is logged, not
//      forced. If the host picks the same car as last time, the global
//      never changes and no CarChoice is sent — known limitation, the
//      non-host then keeps its own (possibly stale) value.
//   4. Offset enforcement (non-host, every tick): profile OffsetModels
//      near a script anchor (or near a target already set) are moved to
//      anchor + 5 m lateral (right of the vehicle's heading), same
//      heading/Z, zero velocity. Skipped while a cutscene is active,
//      while the player is inside the vehicle (never yank a driven car),
//      while any ped is in the driver seat (recording-driven — Lamar's
//      car during the chase: do not fight its recording), and when the
//      car is neither the player's car nor near the player (Lamar's car
//      mid-chase). The attached target car in tonya missions is NOT in
//      OffsetModels and is never offset (engine-side attach).
//   5. Blip stage observer (~500 ms): enumerate blips via
//      GET_FIRST_BLIP_INFO_ID / GET_NEXT_BLIP_INFO_ID (sprite filter,
//      Cfx.re pattern), build "sprite:type:x,y,z:model" signatures,
//      send StageUpdate on change. The blip->stage map is EMPTY (a
//      Windows data task) — stageIndex and checkpointIndex are -1
//      (unknown) until the map is recorded, so the server director's
//      auto-resync trigger (MissionDirector.cs CheckResyncLocked) is
//      dormant until then; the client's HandleStageUpdate only logs
//      the comparison and never sends CheckpointResync.
//   6. Pass/fail polling: after the local flag clears, read the
//      mission's own globals — story: Global_93213 slot bits (bit 4
//      passed / bit 5 failed, slot = first slot with bit 2 set while
//      the mission ran); S&F: Global_114050[index].f_6 (fail marker —
//      if set, failed) + Global_80586 bit 1. The packed-stat bool
//      CANNOT be polled: STAT_GET_PACKED_BOOL does not exist in the
//      SHVDN3 .188 Hash enum (verified by reflection 2026-12-03), so
//      the S&F inference is best-effort by construction. Send
//      MissionEnded(username, missionId, passedState) once, with the
//      best inference (PassedUnknown after a 5 s retry window).
//      Global_102486 9/10 while the mission runs -> MissionFailed
//      (failCode -1 = unknown: the 22 armenian1 fail codes are script
//      locals, unobservable from a mod).
//   7. Fail propagation / checkpoint resync: terminate the local
//      instance, set Global_102486 = 10 and .f_2 = checkpointIndex,
//      restart (the game's own retry path). checkpointIndex -1 ->
//      terminate + notify the player to retry manually.
//   8. The client's own flag edge is the local instance's, never a
//      fresh start: IsParallelJoined is the guard MissionSyncClient
//      reads in PollMissionFlag (same shape as the v3 IsGhostJoined
//      guard), and the bare v2 MissionEnded is suppressed while
//      parallel-joined — this class sends the extended MissionEnded.
//
// OPEN GAPS (not handled in v4, recorded for the Windows test):
//   - Local-fail retry rejoin: if the NON-HOST's instance fails while
//     the host's continues, the non-host sends MissionFailed and its
//     flag clears; on flag clear it sends MissionEnded and leaves
//     parallel mode, with no rejoin path until the next mission. The
//     local fail screen's own retry (checkpoint restart in its own
//     game) is not wired back into parallel mode.
//   - Lamar's car during the chase: it is an offset-model vehicle that
//     becomes recording-driven. The enforcer stops touching it (driver
//     seat occupied) and the v4 gate passes offset models through to
//     sync, so the chase shows TWO Lamar cars ~5 m apart following the
//     same recording. Test F13 decides whether that needs a
//     choice-aware shadow rule.
//   - The 1-frame overlap question (FULL-INTEGRATION §5.2 item 5):
//     whether a ~1-frame stack at Simeon's before the offset lands
//     still explodes (RAGECOOP #35). Test F5.
//
// Threading (same discipline as MissionSyncClient / SharedMissionClient):
//   - All Handle* methods must be called on the SCRIPT thread
//     (MissionSyncClient calls them from QueueAction). Tick() runs on
//     the script thread. Nothing in this file throws out of a handler
//     or Tick().
//   - MissionSyncClient registers the v4 custom-event handlers (they
//     run on a background thread) and QueueActions into these methods.
//   - This class starts NO background threads/tasks.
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
    public sealed class ParallelMissionClient
    {
        // ------------------------------------------------------------------
        // Tuning constants
        // ------------------------------------------------------------------

        // How long to keep retrying the join teleport (Game.GameTime ms).
        // v4.1: 120 s — the tonya1 intro cutscene takes ~76 s wall
        // (Dec 3 playtest), so a 10 s wait gave up while the cutscene
        // was still legitimately playing, abandoned the teleport, and
        // (before the v4.1 fade fix) left the screen black.
        private const int TeleportRetryTimeoutMs = 120000;

        // How long after the intro cutscene ends to wait before the
        // join teleport lands (Game.GameTime ms). v4.2: the Dec 3
        // test 2 crash landed the teleport on the exact tick the
        // cutscene ended, while the mission script was doing
        // post-cutscene setup. A teleport that never waited out a
        // cutscene is unaffected (lands at once).
        private const int PostCutsceneSettleMs = 1500;

        // v4.3 — cutscene adopt radius (metres): when a cutscene is
        // active and the player is within this distance of the
        // profile's trigger, the local instance is running (the
        // player is in the profile's intro cutscene). tonya1: the
        // intro cutscene stages the player at ~(81,-1479), ~95 m from
        // Tonya's trigger (-14,-1473); armenian1 stages at Simeon's,
        // ~0 m from its trigger. 150 m covers both with margin and
        // is far inside the distance to any other mission's trigger.
        private const float CutsceneAdoptRadiusM = 150f;

        // v4.3 — progress-flag relay: the non-host warps its player
        // into its local tow truck only when the player is within
        // this distance of the truck (else the player drives there
        // and the warp happens on arrival — the apply retries every
        // tick while the host flag is set and the local condition is
        // not met). Tonya is warped regardless of distance (she is
        // an NPC; the script would make her walk, which is slow).
        private const float ProgressWarpRadiusM = 100f;

        // v4.3 — progress-flag relay: a car is attached to the local
        // tow truck only when a mission-flagged vehicle (not the
        // truck) is within this distance of the truck.
        private const float ProgressAttachRadiusM = 15f;

        // How long after leaving parallel mode the non-host local-start
        // guard stays off (Game.GameTime ms). The just-terminated local
        // instance needs a tick to die; without the cooldown the guard
        // would see its dying thread, "terminate" it again, and wrongly
        // notify the player. Same length as GuardTimeoutMs below.
        private const int RogueGuardCooldownMs = 5000;

        // How long to wait for a requested script to load (HAS_SCRIPT_LOADED).
        private const int ScriptLoadTimeoutMs = 10000;

        // How long to wait for the thread-count guard to reach 0 after a
        // TERMINATE (the old thread needs a tick to die) before giving up.
        private const int GuardTimeoutMs = 5000;

        // How long to wait for a protagonist model to load before giving up.
        private const int ModelLoadTimeoutMs = 3000;

        // Blip observer cadence (Game.GameTime ms).
        private const int BlipObserveIntervalMs = 500;

        // Sprite ids swept by the blip observer. Mission-objective blips
        // live somewhere in this range; the exact sprites per mission are
        // a Windows data point (the sweep is narrowed once the blip->stage
        // map is recorded). 256 GetFirst calls per sweep is cheap enough
        // for a prototype; do not widen it without measuring.
        private const int BlipSpriteMax = 255;

        // Lateral offset for player-driven mission vehicles (metres).
        // FULL-INTEGRATION-RESEARCH.md §5.2 item 4: one car-length
        // lateral (~4-6 m), same heading/Z, zero velocity. 5 m is the
        // starting value — tune per mission in testing. NOTE: 5 m sits
        // exactly on the v3 matcher radius (VehicleMatchRadiusM = 5 m);
        // the v4 gate exempts offset models from matching entirely, so
        // the offset no longer interacts with the matcher — but if the
        // v4 gate is ever off, a 5 m offset is borderline for shadowing.
        private const float OffsetLateralM = 5f;

        // A vehicle is "at" an anchor / target when within this distance.
        private const float AnchorRadiusM = 3f;

        // A car that is neither the player's car nor within this distance
        // of the player is not offset (it is Lamar's / the other car).
        private const float PlayerProximityM = 15f;

        // Stack size for START_NEW_SCRIPT. The ONLY observed value is
        // 1828 (research A §2/§5); do NOT invent a number.
        private const int LocalInstanceStackSize = 1828;

        // How long after the local mission flag clears to keep polling
        // the pass/fail globals before sending PassedUnknown.
        private const int OutcomeRetryMs = 5000;

        // How long after WE write Global_102486 (checkpoint restart) to
        // ignore its 9/10 values in the fail poll (our own write, not a
        // fail). Also the grace after a fail send before re-arming.
        private const int FlowWriteGraceMs = 5000;

        // Teleport offset from the host (metres, world axes). Same as the
        // ghost teleport (SharedMissionClient): fixed 2 m, close enough to
        // see the host, far enough not to stand inside them.
        private static readonly Vector3 TeleportOffset = new Vector3(2f, 0f, 0f);

        // armenian1 script anchors (D-armenian1.md §2/§7.3, VERIFIED):
        // repo-car beach homes, dealership slots, chase mid-point
        // teleport, Franklin's-car dealership + house spawns. The
        // enforcer only offsets near these — it never yanks a car the
        // player drove somewhere else.
        private static readonly float[] Armenian1Anchors = new float[]
        {
            -1878.579f, -579.5922f, 10.777f,
            -1881.198f, -577.008f, 10.769f,
            34.0424f, -638.7692f, 30.6252f,
            44.0424f, -638.7692f, 30.6252f,
            -1153.198f, -875.2174f, 10.6185f,
            -16.1017f, -1079.592f, 25.6721f,
            -24.9598f, -1437.647f, 29.6552f
        };

        // Hand-authored stage labels for armenian1, keyed by checkpoint
        // index (profile Checkpoints order: CHOOSE_CAR, CHASE_MID_POINT,
        // LOSE_COPS, GO_TO_HOUSE). Other missions have no checkpoint
        // labels yet — the checkpoint name itself is shown.
        private static readonly string[] Armenian1StageLabels = new string[]
        {
            "Choose a repo car",
            "Chase — mid-point",
            "Lose the cops",
            "Go to Franklin's house"
        };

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
        private readonly CutsceneSync _cutsceneSync;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        // v4 integration: RDR2-pattern teammates (SaveGuard backup,
        // mission-party UX, relationship fix). SaveGuard + MissionParty
        // are constructed here and owned by this client; RelationshipFix
        // is static. All three are no-ops until a non-host parallel
        // join — the host's save is canonical and the host needs no
        // party fade or follow prompt.
        private readonly SaveGuard _saveGuard;
        private readonly MissionParty _party;

        // Relationship roles for the active profile's shadow peds
        // (model hashes): allies read friendly, cops stay hostile.
        // Built in EnterParallelMode from profile.ShadowPedModels.
        private readonly HashSet<int> _allyModelHashes = new HashSet<int>();
        private readonly HashSet<int> _enemyModelHashes = new HashSet<int>();
        private bool _fadeInDone;
        private int _lastRelationshipFixGameTime;

        private bool _stopped;

        // Parallel state.
        private bool _parallelJoined;
        private bool _amHost;
        private MissionProfile _profile;
        private int _missionId = StorySyncEvents.MissionIdUnknown;
        private string _missionScript = "";
        private string _displayName = "";
        private string _hostName = "";
        private int _hostId;

        // v4.1 — session-host knowledge (pushed by MissionSyncClient
        // every tick) + the non-host local-start guard + the
        // connect-time save backup. The guard and the backup both need
        // to know whether this client is the session host, and both run
        // from Tick while NOT parallel-joined — before any mission can
        // start.
        private int _sessionHostId; // 0 = not known yet (HostAssigned not arrived)
        private bool _amSessionHost;
        private bool _backupAttempted; // connect-time SaveGuard attempt, once per session
        private string _rogueScript = ""; // profile script a rogue local start is running
        private int _rogueGuardCooldownSetGameTime; // 0 = no cooldown; set on leaving parallel mode

        // Offset enforcement (non-host only).
        private readonly HashSet<int> _offsetModelHashes = new HashSet<int>();
        private readonly List<Vector3> _offsetAnchors = new List<Vector3>();
        private readonly Dictionary<int, Vector3> _offsetTargets = new Dictionary<int, Vector3>();

        // Local instance.
        private LocalInstanceState _localState = LocalInstanceState.Idle;
        private string _localScript = "";
        private int _localThreadId;
        private int _localRequestStartedGameTime;
        private bool _startPending; // join/restart requested, teleport first
        private bool _restarting;   // start follows a TERMINATE (guard may lag)

        // Join teleport retry.
        private bool _teleportPending;
        private bool _teleportDone;
        private int _teleportStartedGameTime;
        // v4.2 — post-cutscene settle: true once this teleport has
        // waited out a cutscene; _cutsceneEndedGameTime is the game
        // time the cutscene ended (0 = not waiting). Both are reset
        // in BeginTeleport.
        private bool _teleportWaitedForCutscene;
        private int _cutsceneEndedGameTime;

        // v4.3 — progress-flag relay (tonya1). The host POLLS its
        // local conditions and SENDS on change (_progressSent*);
        // the non-host RECORDS the last received host flags
        // (_progressHost*) and APPLIES them every tick while the
        // local condition is not yet met (so a player who drives to
        // the impound later still catches up). The apply is
        // condition-replication, not a flag write: the stage is a
        // script local (tonya1 iLocal_3335) and is not writable.
        private bool _progressSentInTowTruck;
        private bool _progressSentTonyaInTruck;
        private bool _progressSentCarAttached;
        private bool _progressHostInTowTruck;
        private bool _progressHostTonyaInTruck;
        private bool _progressHostCarAttached;
        private int _tonyaPedModelHash; // ig_tonya model hash for this profile (0 = none)

        // Protagonist switch (CutsceneSync discipline).
        private ProtagonistSnapshot _snapshot;
        private bool _switched;
        private Model _switchModel;
        private int _switchStartedGameTime;
        private bool _switchPending;

        // Restore owed after a switch (polled in Tick).
        private bool _restorePending;
        private ProtagonistSnapshot _restoreSnapshot;
        private Model _restoreModel;
        private int _restoreStartedGameTime;

        // Blip observer.
        private int _lastBlipObserveGameTime;
        private string _lastBlipSignature;
        private int _localCheckpointIndex = StorySyncEvents.CheckpointUnknown;
        private int _hostCheckpointIndex = StorySyncEvents.CheckpointUnknown;
        private string _stageLabel = "";
        // Blip signature -> stage text, filled from Windows playthrough
        // logs. EMPTY until the blip->stage map is recorded per mission
        // (FULL-INTEGRATION-RESEARCH.md §4.2) — until then StageUpdate
        // carries the raw signature and the stage is unknown.
        private readonly Dictionary<string, string> _blipStageLabels =
            new Dictionary<string, string>();

        // Car choice (armenian1).
        private int _choiceGlobalAtJoin = int.MinValue;
        private bool _choiceGlobalKnown;
        private bool _carChoiceSent;      // host: relayed our choice
        private bool _carChoiceApplied;   // non-host: wrote the host's choice
        private bool _localChoiceMade;    // non-host: our own global changed first
        private int _localChoiceValue;

        // Pass/fail polling.
        private bool _wasMissionActiveLocal;
        private int _activeSlot = -1; // Global_93213 slot with bit 2 set, while active
        private bool _outcomePending;
        private int _outcomeDeadlineGameTime;
        private bool _outcomeSent;
        private bool _failSent;
        private int _flowSetGameTime; // last time WE wrote Global_102486

        /// <summary>
        /// Parallel mode on/off. Default true: a mission with a parallel
        /// profile runs as two instances. Turn off to fall back to ghost
        /// mode for every mission (v3 behaviour).
        /// </summary>
        public bool ParallelEnabled { get; set; }

        /// <summary>
        /// True while this client is parallel-joined to the host's
        /// mission (host or non-host). MissionSyncClient.PollMissionFlag
        /// MUST read this: while true, a mission-flag edge is the local
        /// parallel instance's, not a fresh start — never send
        /// MissionStartRequest for it, and never send the bare v2
        /// MissionEnded for it (this class sends the extended one).
        /// </summary>
        public bool IsParallelJoined
        {
            get { return _parallelJoined; }
        }

        /// <summary>
        /// Offset-model hashes for the active profile (for the v4 gate
        /// push). Empty when not parallel-joined.
        /// </summary>
        public int[] OffsetModelHashes
        {
            get
            {
                try
                {
                    int[] hashes = new int[_offsetModelHashes.Count];
                    _offsetModelHashes.CopyTo(hashes);
                    return hashes;
                }
                catch (Exception)
                {
                    return new int[0];
                }
            }
        }

        // ------------------------------------------------------------------
        // v4.1 — session-host knowledge, connect-time save backup, and
        // the non-host local-start guard. All driven from Tick while
        // NOT parallel-joined (MissionSyncClient pushes the host state
        // every tick; the guard + backup read it here).
        // ------------------------------------------------------------------

        /// <summary>
        /// Session-host state for this server connection, pushed by
        /// MissionSyncClient every tick (HostAssigned arrives on connect
        /// and on ready). The guard and the backup both need it: the
        /// guard only fires for a non-host, the backup only runs for a
        /// non-host. Becoming the session host clears any pending rogue
        /// (a local mission I started is now the host mission — it must
        /// NOT be terminated). Never throws.
        /// </summary>
        public void NoteSessionHost(int sessionHostId, bool amSessionHost)
        {
            try
            {
                bool wasHost = _amSessionHost;
                _sessionHostId = sessionHostId;
                _amSessionHost = amSessionHost;
                if (amSessionHost && !wasHost && !string.IsNullOrEmpty(_rogueScript))
                {
                    _rogueScript = "";
                    Log("ParallelMission: became session host — rogue local-start guard cleared.");
                }
            }
            catch (Exception ex)
            {
                LogOnce("notehost", "ParallelMission: NoteSessionHost failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Per-session state reset, called by MissionSyncClient when the
        /// client is no longer on a server. The next connect re-attempts
        /// the save backup and re-learns the session host. Never throws.
        /// </summary>
        public void OnDisconnected()
        {
            try
            {
                _sessionHostId = 0;
                _amSessionHost = false;
                _backupAttempted = false;
                _rogueScript = "";
                _rogueGuardCooldownSetGameTime = 0;
            }
            catch (Exception ex)
            {
                LogOnce("ondisc", "ParallelMission: OnDisconnected failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Connect-time SaveGuard backup (v4.1 — moved off the join).
        /// Runs once per server session, on a non-host, as soon as the
        /// session host is known and no mission is active — before the
        /// player can reach any mission trigger. BackupOnJoin itself
        /// still refuses mid-mission (that refusal is the safety rule);
        /// when it refuses here the attempt is NOT consumed, so it
        /// retries after the mission ends and protects the NEXT
        /// mission. The host never backs up (their save is canonical).
        /// Never throws.
        /// </summary>
        public void TryBackupSaveOnConnect()
        {
            try
            {
                if (_backupAttempted)
                {
                    return;
                }
                if (_sessionHostId == 0)
                {
                    return; // host not known yet — retry next tick
                }
                if (_amSessionHost)
                {
                    _backupAttempted = true;
                    return;
                }
                bool missionActive = false;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("backup-flag", "ParallelMission: connect-time backup flag read failed: " + ex.Message);
                    return; // unknown — retry next tick
                }
                if (missionActive)
                {
                    return; // retry after the mission ends
                }
                _backupAttempted = true;
                try
                {
                    if (_saveGuard != null)
                    {
                        _saveGuard.BackupOnJoin();
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("saveguard", "ParallelMission: connect-time SaveGuard.BackupOnJoin failed: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                LogOnce("backup", "ParallelMission: TryBackupSaveOnConnect failed: " + ex.Message);
            }
        }

        /// <summary>
        /// v4.1 — non-host local-start guard (Cole's Dec 3 request).
        /// A mission must ONLY start via the host's relay (parallel join
        /// -&gt; START_NEW_SCRIPT), never via the local walk-up trigger:
        /// on a non-host client, poll every tick for a profiled mission
        /// script running locally (the 6 profiles). A running script
        /// with no parallel session and no local instance under our
        /// control is a ROGUE start — terminate it. If a cutscene is
        /// active when detected, DEFER the terminate until the cutscene
        /// ends, then terminate before gameplay. Never fires when: not
        /// on a server (solo play is untouched — Tick is only called
        /// while on a server, and the session host must be known),
        /// this client IS the session host, a parallel session is
        /// active, or our own local instance is starting/running
        /// (_localState != Idle). The double-start guard in
        /// DriveLocalInstance ("already running locally — joining that
        /// instance") is untouched and still covers the relay case.
        /// Never throws.
        /// </summary>
        private void PollRogueLocalStart()
        {
            try
            {
                // Guard conditions (all must hold).
                if (_sessionHostId == 0 || _amSessionHost)
                {
                    return; // host unknown yet, or I am the host
                }
                if (_parallelJoined)
                {
                    return; // a parallel session owns the mission
                }
                if (_localState != LocalInstanceState.Idle)
                {
                    return; // our own local instance starting/running
                }
                if (_rogueGuardCooldownSetGameTime != 0
                    && ElapsedMs(Game.GameTime, _rogueGuardCooldownSetGameTime) < RogueGuardCooldownMs)
                {
                    return; // just left a mission; let the old thread die
                }

                MissionProfile running = IdentifyRunningParallelMission();
                if (running == null)
                {
                    // Nothing rogue running — clear any pending defer
                    // (the script ended on its own).
                    _rogueScript = "";
                    return;
                }

                string script = running.ScriptName;
                if (!string.Equals(_rogueScript, script, StringComparison.Ordinal))
                {
                    // Fresh detection: remember it and tell the player
                    // why nothing is happening (once per script).
                    _rogueScript = script;
                    Log("ParallelMission: rogue local start detected — '" + script
                        + "' (" + running.DisplayName + ") running without a parallel session.");
                    Notify("~y~StorySync:~s~ Mission starts with the host — hold on.");
                }

                bool cutsceneActive = false;
                try
                {
                    cutsceneActive = Game.IsCutsceneActive;
                }
                catch (Exception)
                {
                    // Best effort; a failed read terminates now.
                }
                if (cutsceneActive)
                {
                    // DEFER: terminating mid-cutscene would wedge the
                    // cutscene. Wait for it to end, then terminate
                    // before gameplay (next tick re-checks).
                    LogOnce("rogue-defer", "ParallelMission: rogue '" + script
                        + "' detected during a cutscene — terminate deferred until the cutscene ends.");
                    return;
                }

                if (TerminateScript(script))
                {
                    Log("ParallelMission: terminated rogue local start of '" + script
                        + "' (" + running.DisplayName + ").");
                    // The thread needs a tick to die — keep the guard
                    // off briefly so it does not see the dying thread,
                    // "terminate" it again, and notify a second time.
                    try
                    {
                        _rogueGuardCooldownSetGameTime = Game.GameTime;
                    }
                    catch (Exception)
                    {
                        // Best effort; a failed read just skips the
                        // cooldown (a duplicate notify is harmless).
                    }
                }
                _rogueScript = "";
            }
            catch (Exception ex)
            {
                LogOnce("rogue", "ParallelMission: PollRogueLocalStart failed: " + ex.Message);
            }
        }

        /// <summary>
        /// TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME for one script name.
        /// Returns false when the native throws (the caller logs).
        /// Shared by AbortLocalInstance and the rogue guard. Never throws.
        /// </summary>
        private bool TerminateScript(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName))
            {
                return false;
            }
            try
            {
                Function.Call(Hash.TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME, scriptName);
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("terminate", "ParallelMission: TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME failed for "
                    + scriptName + ": " + ex.Message);
                return false;
            }
        }

        public ParallelMissionClient(Action<string> log, Func<string> usernameProvider,
            CutsceneSync cutsceneSync)
        {
            _log = log ?? delegate (string s) { };
            _usernameProvider = usernameProvider;
            _cutsceneSync = cutsceneSync;
            ParallelEnabled = true;
            // Teammates: constructed here, driven from Tick/Enter/Leave
            // below. Their constructors only store the log delegate.
            _saveGuard = new SaveGuard(_log);
            _party = new MissionParty(_log);
        }

        public void Stop()
        {
            _stopped = true;
            try
            {
                if (_parallelJoined)
                {
                    LeaveParallelMode("stopping");
                }
            }
            catch (Exception ex)
            {
                LogOnce("stop", "ParallelMission: Stop failed: " + ex.Message);
            }
            try
            {
                AbortLocalInstance();
            }
            catch (Exception ex)
            {
                LogOnce("stop", "ParallelMission: abort on Stop failed: " + ex.Message);
            }
            try
            {
                // Belt-and-braces: LeaveParallelMode already leaves the
                // party, but Stop must never leave a faded screen behind.
                if (_party != null)
                {
                    _party.Stop();
                }
            }
            catch (Exception ex)
            {
                LogOnce("stop", "ParallelMission: party Stop failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Runs on the script thread (MissionSyncClient.OnTick). Drives
        /// the join state machine, the offset enforcer, the blip
        /// observer, and the pass/fail polling. Never throws.
        /// </summary>
        public void Tick()
        {
            if (_stopped)
            {
                return;
            }
            try
            {
                // v4.1 — runs BEFORE the parallel-joined early return
                // below: both only make sense while NOT joined. The
                // non-host local-start guard kills a mission the player
                // triggered themselves (the host's relay is the only
                // legitimate start), and the connect-time save backup
                // must land before any mission trigger can fire.
                PollRogueLocalStart();
                TryBackupSaveOnConnect();
                if (_restorePending)
                {
                    DriveRestore();
                }
                if (!_parallelJoined)
                {
                    return;
                }
                if (_switchPending)
                {
                    DriveModelLoad();
                }
                if (_teleportPending)
                {
                    DriveTeleportRetry();
                }
                if (_startPending && !_switchPending && _teleportDone)
                {
                    // v4.2 — adopt before requesting: the profile's
                    // script may have started locally after the join
                    // began (the player triggered it, or the
                    // thread-count read lagged). Never call
                    // REQUEST_SCRIPT on a running mission script —
                    // that is the prime suspect for the Dec 3 test 2
                    // crash.
                    if (IsProfileScriptRunningLocally(_localScript))
                    {
                        AdoptLocalInstance(_localScript);
                    }
                    else
                    {
                        _startPending = false;
                        RequestLocalInstance(_localScript);
                    }
                }
                if (_localState != LocalInstanceState.Idle)
                {
                    DriveLocalInstance();
                }
                if (!_amHost)
                {
                    EnforceOffsets();
                }
                ObserveBlips();
                PollCarChoice();
                PollMissionOutcome();
                PollProgressFlags(); // v4.3 — host sends on change; non-host applies

                if (!_amHost)
                {
                    // Mission party (non-host only): fade back in once the
                    // join teleport has landed, then the follow prompt.
                    // _teleportDone is also set when the teleport is
                    // skipped (e.g. player in a vehicle) — fading in
                    // there is still correct; the black screen must
                    // never linger.
                    // v4.1: a fade-in issued while a cutscene is active
                    // may be swallowed by the cutscene — do NOT count
                    // it done until no cutscene is active, so the next
                    // tick after the cutscene ends retries it. The
                    // abandon path already issued one FadeIn at once;
                    // this block is the second chance.
                    if (_teleportDone && !_fadeInDone)
                    {
                        bool cutsceneActive = false;
                        try
                        {
                            cutsceneActive = Game.IsCutsceneActive;
                        }
                        catch (Exception)
                        {
                            // Best effort; a failed read counts as done.
                        }
                        if (!cutsceneActive)
                        {
                            _fadeInDone = true;
                            try
                            {
                                if (_party != null)
                                {
                                    _party.FadeIn();
                                }
                            }
                            catch (Exception ex)
                            {
                                LogOnce("party-fadein", "ParallelMission: party FadeIn failed: " + ex.Message);
                            }
                        }
                    }
                    try
                    {
                        if (_party != null)
                        {
                            _party.Tick();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("party-tick", "ParallelMission: party Tick failed: " + ex.Message);
                    }
                    // Relationship fix (#88): apply to mission-flagged
                    // peds, throttled — ApplyToMissionPeds dedupes per
                    // handle internally, but enumerating every ped every
                    // tick is wasteful.
                    int nowGameTime = Game.GameTime;
                    int sinceFix = nowGameTime - _lastRelationshipFixGameTime;
                    if (sinceFix < 0)
                    {
                        sinceFix = 2000; // GameTime wrapped; treat as due
                    }
                    if (sinceFix >= 2000)
                    {
                        _lastRelationshipFixGameTime = nowGameTime;
                        try
                        {
                            RelationshipFix.ApplyToMissionPeds(RoleForMissionPed);
                        }
                        catch (Exception ex)
                        {
                            LogOnce("relfix", "ParallelMission: RelationshipFix failed: " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("tick", "ParallelMission: Tick failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Host-side identity: which parallel-profile mission is running
        // locally (MissionSyncClient.SendMissionStart fallback — the
        // story table in MissionScripts.cs has no S&F missions, so a
        // tonya host would otherwise report missionId -1 and the
        // non-host could never resolve the profile).
        // ------------------------------------------------------------------

        /// <summary>
        /// Identify the parallel-profile mission currently running in
        /// THIS game by scanning the profile script names with
        /// GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH.
        /// Returns the running profile, or null when no profiled script
        /// is running. Never throws.
        /// </summary>
        public static MissionProfile IdentifyRunningParallelMission()
        {
            try
            {
                foreach (MissionProfile profile in MissionProfiles.All)
                {
                    if (profile == null || string.IsNullOrEmpty(profile.ScriptName))
                    {
                        continue;
                    }
                    if (IsScriptRunning(profile.ScriptName))
                    {
                        return profile;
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
                // Same native/hash as SharedMissionClient.IsScriptRunning
                // (research A §1): GET_NUMBER_OF_THREADS_RUNNING_THE_
                // SCRIPT_WITH_THIS_HASH 0x2C83A9DA6BFFC4F9, joaat hash via
                // Game.GenerateHash.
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

        /// <summary>
        /// The wire mission id for a profile: the autosplitter id for a
        /// story mission, the S&amp;F table index for a tonya mission.
        /// </summary>
        public static int ProfileMissionId(MissionProfile profile)
        {
            if (profile == null)
            {
                return StorySyncEvents.MissionIdUnknown;
            }
            if (profile.Class == "S&F")
            {
                return profile.FreaksId;
            }
            return profile.AutosplitterId;
        }

        private static bool IsStoryProfile(MissionProfile profile)
        {
            return profile != null && profile.Class != "S&F";
        }

        // ------------------------------------------------------------------
        // Mode selection (called on the script thread via QueueAction)
        // ------------------------------------------------------------------

        /// <summary>
        /// Extended MissionStarted for a non-host. Returns true when
        /// this client took the mission in PARALLEL mode (MissionSyncClient
        /// must then skip the ghost join for it); false when parallel
        /// does not apply (no profile, disabled, or I am the host) and
        /// the caller should fall through to ghost mode. Never throws.
        /// </summary>
        public bool TryHandleMissionStarted(string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist,
            int parallelCapable)
        {
            try
            {
                if (_parallelJoined)
                {
                    return true; // already joined (duplicate broadcast)
                }
                if (!ParallelEnabled)
                {
                    return false;
                }
                if (IsLocalPlayer(hostPlayerId))
                {
                    return false; // I am the host: HandleHostMissionStart owns me
                }
                MissionProfile profile = ResolveProfile(missionId, missionScript);
                if (profile == null)
                {
                    Log("ParallelMission: no parallel profile for missionId "
                        + missionId + " script '" + missionScript + "' — falling back to ghost mode.");
                    return false;
                }
                if (parallelCapable == 0)
                {
                    // The server says this mission is not parallel-capable.
                    // The local table disagrees — trust the local table
                    // (both sides should carry the same profiles) but say
                    // so loudly; a real mismatch means the profiles drifted.
                    Log("ParallelMission: WARNING — server sent parallelCapable=0 for '"
                        + profile.ScriptName + "' but a local profile exists; taking parallel mode anyway.");
                }
                EnterParallelMode(profile, hostUsername, hostPlayerId, missionId,
                    missionScript, displayName, protagonist, false);
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("started", "ParallelMission: TryHandleMissionStarted failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Extended MissionState for a late joiner (Active + non-host).
        /// Same decision as TryHandleMissionStarted: true when parallel
        /// mode was taken. A late joiner starts its local instance from
        /// stage 0 while the host is mid-mission — the instances diverge
        /// until a CheckpointResync pulls the joiner forward (the blip
        /// map that would drive it automatically is not recorded yet).
        /// Never throws.
        /// </summary>
        public bool TryHandleMissionState(string state, string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist,
            int parallelCapable)
        {
            try
            {
                if (state != StorySyncEvents.StateActive)
                {
                    if (_parallelJoined)
                    {
                        LeaveParallelMode("mission state is Idle");
                    }
                    return false;
                }
                return TryHandleMissionStarted(hostUsername, hostPlayerId, missionId,
                    missionScript, displayName, protagonist, parallelCapable);
            }
            catch (Exception ex)
            {
                LogOnce("state", "ParallelMission: TryHandleMissionState failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The HOST enters parallel mode for its own mission (called by
        /// MissionSyncClient.SendMissionStart after the start request is
        /// sent, script thread). No protagonist switch, no teleport, no
        /// local instance — the host's own trigger started the script.
        /// The host still observes blips, polls car choice + pass/fail,
        /// and relays them. Never throws.
        /// </summary>
        public void HandleHostMissionStart(int missionId, string missionScript,
            string displayName, string protagonist)
        {
            try
            {
                if (_parallelJoined)
                {
                    return;
                }
                if (!ParallelEnabled)
                {
                    return;
                }
                MissionProfile profile = ResolveProfile(missionId, missionScript);
                if (profile == null)
                {
                    return; // not a parallel mission — ghost/host-only as before
                }
                string username = Username();
                EnterParallelMode(profile, username, API.LocalPlayerID, missionId,
                    missionScript, displayName, protagonist, true);
            }
            catch (Exception ex)
            {
                LogOnce("hoststart", "ParallelMission: HandleHostMissionStart failed: " + ex.Message);
            }
        }

        /// <summary>
        /// MissionEndedBroadcast from the server. Leaves parallel mode
        /// (local instance terminated, protagonist restored, gate
        /// cleared). A broadcast for a different mission is ignored.
        /// Never throws.
        /// </summary>
        public void HandleMissionEnded(string hostUsername, int hostPlayerId,
            string reason, int missionId, int passedState)
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                // The server has already recorded an outcome for this
                // mission — do not send our own MissionEnded afterwards.
                _outcomeSent = true;
                _outcomePending = false;
                LeaveParallelMode("mission ended (" + reason + ")");
            }
            catch (Exception ex)
            {
                LogOnce("ended", "ParallelMission: HandleMissionEnded failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Mission host transferred mid-mission. If I am the new host, my
        /// local instance is now the source of truth: stop offsetting
        /// (the next script teleport snaps my cars back to the script
        /// coords) and keep playing as host. If someone else is the new
        /// host, re-target the host tracking. Never throws.
        /// </summary>
        public void HandleMissionHostTransferred(string oldHostUsername,
            string newHostUsername, int newHostPlayerId)
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                if (IsLocalPlayer(newHostPlayerId))
                {
                    _amHost = true;
                    _hostName = Username();
                    _hostId = newHostPlayerId;
                    _offsetTargets.Clear();
                    Log("ParallelMission: became mission host (" + oldHostUsername
                        + " left) — offset enforcement off, my instance is now the source of truth.");
                    Notify("~g~StorySync:~s~ " + oldHostUsername
                        + " left. You are now the mission host (parallel mode).");
                    return;
                }
                _hostName = newHostUsername ?? "";
                _hostId = newHostPlayerId;
                _amHost = false;
                Log("ParallelMission: mission host is now " + newHostUsername + ".");
            }
            catch (Exception ex)
            {
                LogOnce("transfer", "ParallelMission: HandleMissionHostTransferred failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Leave parallel mode for any reason. Terminates the local
        /// instance (non-host), restores the protagonist, clears the v4
        /// gate state and the ParallelMode cutscene flag. Never throws.
        /// Does NOT send MissionEnded — the caller owns that (or the
        /// server already broadcast it).
        /// </summary>
        public void LeaveParallelMode(string reason)
        {
            if (!_parallelJoined)
            {
                return;
            }
            _parallelJoined = false;
            _teleportPending = false;
            _startPending = false;
            _switchPending = false;
            _fadeInDone = false;
            // v4.1: the just-terminated local instance needs a tick to
            // die — keep the rogue guard off briefly so it does not see
            // the dying thread, "terminate" it again, and wrongly tell
            // the player the mission starts with the host.
            try
            {
                _rogueGuardCooldownSetGameTime = Game.GameTime;
            }
            catch (Exception)
            {
                _rogueGuardCooldownSetGameTime = 0;
            }
            _rogueScript = "";
            _allyModelHashes.Clear();
            _enemyModelHashes.Clear();
            try
            {
                if (_party != null)
                {
                    _party.LeaveParty(reason);
                }
            }
            catch (Exception ex)
            {
                LogOnce("party-leave", "ParallelMission: party LeaveParty failed: " + ex.Message);
            }
            try
            {
                RelationshipFix.Reset();
            }
            catch (Exception ex)
            {
                LogOnce("relfix-reset", "ParallelMission: RelationshipFix.Reset failed: " + ex.Message);
            }
            if (_switchModel != null)
            {
                try { _switchModel.MarkAsNoLongerNeeded(); } catch (Exception) { }
                _switchModel = null;
            }
            _offsetTargets.Clear();
            _offsetModelHashes.Clear();
            _offsetAnchors.Clear();
            try
            {
                MissionGateV3.UpdateParallelState(false, null);
            }
            catch (Exception ex)
            {
                LogOnce("gate-leave", "ParallelMission: clearing parallel gate state failed: " + ex.Message);
            }
            try
            {
                if (_cutsceneSync != null)
                {
                    _cutsceneSync.ParallelMode = false;
                }
            }
            catch (Exception ex)
            {
                LogOnce("cutscene-leave", "ParallelMission: clearing ParallelMode failed: " + ex.Message);
            }
            try
            {
                AbortLocalInstance();
            }
            catch (Exception ex)
            {
                LogOnce("leave-abort", "ParallelMission: abort on leave failed: " + ex.Message);
            }
            RestoreSnapshot();
            _profile = null;
            _missionId = StorySyncEvents.MissionIdUnknown;
            _missionScript = "";
            _displayName = "";
            _hostName = "";
            _hostId = 0;
            _amHost = false;
            _lastBlipSignature = null;
            _localCheckpointIndex = StorySyncEvents.CheckpointUnknown;
            _hostCheckpointIndex = StorySyncEvents.CheckpointUnknown;
            _stageLabel = "";
            _outcomePending = false;
            _outcomeSent = false;
            _failSent = false;
            _wasMissionActiveLocal = false;
            _activeSlot = -1;
            Log("ParallelMission: left parallel mode (" + reason + ").");
        }

        // ------------------------------------------------------------------
        // Relationship roles (#88) — provider for
        // RelationshipFix.ApplyToMissionPeds. Maps a ped's model hash to
        // "ally" / "enemy" from the active profile's shadow-ped lists;
        // anything else returns null and is skipped, never defaulted.
        // ------------------------------------------------------------------

        private string RoleForMissionPed(Ped ped)
        {
            try
            {
                if (ped == null)
                {
                    return null;
                }
                int hash = ped.Model.Hash;
                if (_allyModelHashes.Contains(hash))
                {
                    return "ally";
                }
                if (_enemyModelHashes.Contains(hash))
                {
                    return "enemy";
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Mode selection helpers
        // ------------------------------------------------------------------

        private static MissionProfile ResolveProfile(int missionId, string missionScript)
        {
            try
            {
                MissionProfile profile = null;
                if (!string.IsNullOrEmpty(missionScript))
                {
                    profile = MissionProfiles.ByScript(missionScript);
                }
                if (profile != null)
                {
                    return profile;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown)
                {
                    foreach (MissionProfile p in MissionProfiles.All)
                    {
                        if (p != null && (p.AutosplitterId == missionId || p.FreaksId == missionId))
                        {
                            return p;
                        }
                    }
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void EnterParallelMode(MissionProfile profile, string hostUsername, int hostPlayerId,
            int missionId, string missionScript, string displayName, string protagonist, bool amHost)
        {
            _profile = profile;
            _missionId = missionId != StorySyncEvents.MissionIdUnknown
                ? missionId : ProfileMissionId(profile);
            _missionScript = !string.IsNullOrEmpty(missionScript)
                ? missionScript : profile.ScriptName;
            _displayName = !string.IsNullOrEmpty(displayName)
                ? displayName : profile.DisplayName;
            _hostName = hostUsername ?? "";
            _hostId = hostPlayerId;
            _amHost = amHost;
            _parallelJoined = true;
            _outcomeSent = false;
            _outcomePending = false;
            _failSent = false;
            _wasMissionActiveLocal = false;
            _activeSlot = -1;
            _carChoiceSent = false;
            _carChoiceApplied = false;
            _localChoiceMade = false;
            _choiceGlobalKnown = false;
            _choiceGlobalAtJoin = int.MinValue;
            _localCheckpointIndex = StorySyncEvents.CheckpointUnknown;
            _hostCheckpointIndex = StorySyncEvents.CheckpointUnknown;
            _stageLabel = "";
            _lastBlipSignature = null;
            // v4.3 — progress-flag relay: fresh session, fresh flags.
            _progressSentInTowTruck = false;
            _progressSentTonyaInTruck = false;
            _progressSentCarAttached = false;
            _progressHostInTowTruck = false;
            _progressHostTonyaInTruck = false;
            _progressHostCarAttached = false;
            _tonyaPedModelHash = 0;

            // Offset models (hashed now; the enforcer + the v4 gate read them).
            _offsetModelHashes.Clear();
            if (profile.OffsetModels != null)
            {
                foreach (string model in profile.OffsetModels)
                {
                    if (string.IsNullOrEmpty(model))
                    {
                        continue;
                    }
                    try
                    {
                        _offsetModelHashes.Add(Game.GenerateHash(model));
                    }
                    catch (Exception ex)
                    {
                        LogOnce("modelhash", "ParallelMission: could not hash offset model '" + model + "': " + ex.Message);
                    }
                }
            }

            // Offset anchors: armenian1's fixed coords (research), or the
            // profile's tow-truck spawn for the tonya series.
            _offsetAnchors.Clear();
            if (string.Equals(profile.ScriptName, "armenian1", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i + 2 < Armenian1Anchors.Length; i += 3)
                {
                    _offsetAnchors.Add(new Vector3(Armenian1Anchors[i], Armenian1Anchors[i + 1], Armenian1Anchors[i + 2]));
                }
            }
            else if (profile.TowTruckX != 0f || profile.TowTruckY != 0f)
            {
                _offsetAnchors.Add(new Vector3(profile.TowTruckX, profile.TowTruckY, profile.TowTruckZ));
            }

            // Relationship roles for the profile's shadow peds (#88):
            // allies read friendly (Lamar / Simeon / Jimmy / Tonya);
            // police stay hostile — they are chasing the player, so
            // Hate is their natural state. Anything not in the profile
            // returns null from RoleForMissionPed and is skipped, never
            // defaulted.
            _allyModelHashes.Clear();
            _enemyModelHashes.Clear();
            if (profile.ShadowPedModels != null)
            {
                foreach (string model in profile.ShadowPedModels)
                {
                    if (string.IsNullOrEmpty(model))
                    {
                        continue;
                    }
                    try
                    {
                        int hash = Game.GenerateHash(model);
                        if (model.IndexOf("cop", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            _enemyModelHashes.Add(hash);
                        }
                        else
                        {
                            _allyModelHashes.Add(hash);
                        }
                        // v4.3 — progress-flag relay needs Tonya's
                        // model hash to find her ped (tonya1-5).
                        if (string.Equals(model, "ig_tonya", StringComparison.OrdinalIgnoreCase))
                        {
                            _tonyaPedModelHash = hash;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogOnce("rolehash", "ParallelMission: could not hash shadow ped model '" + model + "': " + ex.Message);
                    }
                }
            }

            try
            {
                MissionGateV3.UpdateParallelState(true, OffsetModelHashes);
            }
            catch (Exception ex)
            {
                LogOnce("gate-enter", "ParallelMission: setting parallel gate state failed: " + ex.Message);
            }
            try
            {
                if (_cutsceneSync != null)
                {
                    _cutsceneSync.ParallelMode = true;
                }
            }
            catch (Exception ex)
            {
                LogOnce("cutscene-enter", "ParallelMission: setting ParallelMode failed: " + ex.Message);
            }

            Log("ParallelMission: parallel-joined '" + _displayName + "' (host " + _hostName
                + ", missionId " + _missionId + ", amHost " + _amHost + ").");
            Notify("~g~StorySync:~s~ " + _hostName + " started " + _displayName
                + ". Parallel mode — you run your own instance of the mission.");

            if (_amHost)
            {
                return; // host plays normally; observation starts in Tick
            }

            // SaveGuard backup moved to connect time (v4.1,
            // TryBackupSaveOnConnect — called from Tick while on a
            // server): by join time the local mission may already be
            // active (the walk-up trigger fires before the host's relay
            // arrives) and BackupOnJoin refuses mid-mission, so the
            // join-time call protected nothing. The host's save is
            // canonical and never backed up.
            // v4.2 — adopt before anything else: if this profile's
            // script is already running locally (the player triggered
            // it before the relay arrived — Dec 3 test 2), adopt that
            // instance and skip the whole join chain: no protagonist
            // switch, no teleport, no fade-out. The player is already
            // the mission's protagonist, at the mission, in the
            // mission. The rogue guard's _rogueScript is the reliable
            // signal here — it is deliberately NOT cleared above, and
            // AdoptLocalInstance consumes it.
            if (IsProfileScriptRunningLocally(_missionScript))
            {
                AdoptLocalInstance(_missionScript);
                _teleportDone = true;
                _teleportPending = false;
                _switchPending = false;
                _fadeInDone = true; // no fade-out was issued, nothing to fade in
                _lastRelationshipFixGameTime = 0;
                Log("ParallelMission: already in '" + _displayName
                    + "' — join teleport skipped (player is already in the mission).");
                // Still show the party banner (no fade-out) so the
                // player sees the parallel session.
                try
                {
                    if (_party != null)
                    {
                        _party.JoinPartyNoFade(_hostName, _hostId, _displayName);
                    }
                }
                catch (Exception ex)
                {
                    LogOnce("party-join-adopt", "ParallelMission: party JoinPartyNoFade failed: " + ex.Message);
                }
                return;
            }
            // Mission party: banner + fade out; FadeIn lands with the
            // teleport (Tick) — or at once if the teleport is abandoned.
            _fadeInDone = false;
            _lastRelationshipFixGameTime = 0;
            // v4.3 — never fade out OVER a cutscene: the cutscene
            // controls the fade, and a StorySync fade-out on top of it
            // is not reversed until the teleport lands (Dec 3 run 2:
            // the join faded out over the stuck cutscene and the
            // fade-in never ran). When a cutscene is active, show the
            // banner without the fade (the teleport still waits on the
            // cutscene, and the watchdog clears a stuck one in ~10 s).
            bool cutsceneActiveAtJoin = false;
            try
            {
                cutsceneActiveAtJoin = Game.IsCutsceneActive;
            }
            catch (Exception)
            {
                // Best effort; a failed read means "no cutscene".
            }
            try
            {
                if (_party != null)
                {
                    if (cutsceneActiveAtJoin)
                    {
                        Log("ParallelMission: a cutscene is active at join — party banner without the fade-out.");
                        _party.JoinPartyNoFade(_hostName, _hostId, _displayName);
                        _fadeInDone = true; // no fade-out was issued, nothing to fade in
                    }
                    else
                    {
                        _party.JoinParty(_hostName, _hostId, _displayName);
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("party-join", "ParallelMission: party JoinParty failed: " + ex.Message);
            }

            // Non-host: protagonist switch, then teleport, then start the
            // local instance (chained through Tick: switch -> teleport ->
            // _startPending). The script teleports the player itself at
            // stage 0, so a failed teleport never blocks the start.
            _localScript = _missionScript;
            _startPending = true;
            _teleportDone = false;
            _teleportPending = false;
            string targetProtagonist = !string.IsNullOrEmpty(protagonist)
                ? protagonist : profile.Protagonist;
            if (!BeginProtagonistSwitch(targetProtagonist))
            {
                BeginTeleport();
            }
        }

        // ------------------------------------------------------------------
        // v4 events from the server (called on the script thread via
        // MissionSyncClient's QueueAction). Never throw.
        // ------------------------------------------------------------------

        /// <summary>
        /// StageUpdate relayed from the other player: (username,
        /// missionId, stageIndex, checkpointIndex, blipSignature).
        /// Updates the local stage label from the other player's
        /// signature; as HOST, compares checkpoints and LOGS when the
        /// other player is more than one checkpoint behind — the
        /// server-side MissionDirector owns the resync decision and
        /// sends CheckpointResync itself (MissionDirector.cs,
        /// CheckResyncLocked: >1 checkpoint behind, fresh report,
        /// one resync per client per 30 s). Clients must NOT send
        /// CheckpointResync: the server registers no handler for the
        /// client->server leg, so a host-sent resync would be dropped.
        /// The comparison here is DORMANT until the blip->checkpoint
        /// map exists (both sides send -1 today) — implemented, no data.
        /// Never throws.
        /// </summary>
        public void HandleStageUpdate(string username, int missionId, int stageIndex,
            int checkpointIndex, string blipSignature)
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                if (string.Equals(username, Username(), StringComparison.Ordinal))
                {
                    return; // our own update echoed back
                }
                if (!_amHost)
                {
                    // Non-host: the host's stage is the reference.
                    _hostCheckpointIndex = checkpointIndex;
                    UpdateStageLabel(blipSignature, checkpointIndex);
                    return;
                }
                // Host: the other player's checkpoint vs mine. Log only —
                // the MissionDirector (server) decides and sends the
                // resync; see the doc comment above.
                if (checkpointIndex >= 0 && _localCheckpointIndex >= 0
                    && _localCheckpointIndex - checkpointIndex > 1)
                {
                    Log("ParallelMission: " + username + " is at checkpoint "
                        + checkpointIndex + ", I am at " + _localCheckpointIndex
                        + " — director will resync them (client does not send CheckpointResync).");
                }
                else if (checkpointIndex >= 0 && _localCheckpointIndex >= 0)
                {
                    Log("ParallelMission: stage check — " + username + " checkpoint "
                        + checkpointIndex + ", mine " + _localCheckpointIndex + " (in step).");
                }
            }
            catch (Exception ex)
            {
                LogOnce("stageupdate", "ParallelMission: HandleStageUpdate failed: " + ex.Message);
            }
        }

        /// <summary>
        /// MissionFailed relayed from the other player: (username,
        /// missionId, failCode, checkpointIndex). Propagates the fail to
        /// this instance: terminate + set Global_102486 = 10 / .f_2 =
        /// checkpoint + restart (the game's own retry path). If the
        /// checkpoint is unknown (-1), terminate and tell the player to
        /// retry manually. Never throws.
        /// </summary>
        public void HandleMissionFailed(string username, int missionId, int failCode,
            int checkpointIndex)
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                if (string.Equals(username, Username(), StringComparison.Ordinal))
                {
                    return; // our own fail report echoed back
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                Log("ParallelMission: " + username + " failed the mission (failCode "
                    + failCode + ", checkpoint " + checkpointIndex + ") — propagating the fail.");
                if (checkpointIndex < 0)
                {
                    AbortLocalInstance();
                    Notify("~r~StorySync:~s~ " + username + " failed the mission. "
                        + "Your instance was stopped — retry the mission manually to rejoin.");
                    LeaveParallelMode("host failed, no checkpoint to resume from");
                    return;
                }
                RestartAtCheckpoint(checkpointIndex);
            }
            catch (Exception ex)
            {
                LogOnce("missionfailed", "ParallelMission: HandleMissionFailed failed: " + ex.Message);
            }
        }

        /// <summary>
        /// CheckpointResync for me: (targetUsername, missionId,
        /// checkpointIndex). Same terminate + set Global_102486/.f_2 +
        /// restart sequence as fail propagation. checkpointIndex -1 ->
        /// terminate + notify to retry manually. Never throws.
        /// </summary>
        public void HandleCheckpointResync(string targetUsername, int missionId,
            int checkpointIndex)
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                if (!string.Equals(targetUsername, Username(), StringComparison.Ordinal))
                {
                    return; // for the other player
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                Log("ParallelMission: checkpoint resync to checkpoint " + checkpointIndex + ".");
                if (checkpointIndex < 0)
                {
                    AbortLocalInstance();
                    Notify("~y~StorySync:~s~ The director asked to resync but the checkpoint is unknown — "
                        + "retry the mission manually to rejoin.");
                    LeaveParallelMode("checkpoint resync with unknown checkpoint");
                    return;
                }
                RestartAtCheckpoint(checkpointIndex);
            }
            catch (Exception ex)
            {
                LogOnce("resync", "ParallelMission: HandleCheckpointResync failed: " + ex.Message);
            }
        }

        /// <summary>
        /// CarChoice relayed from the host: (username, missionId,
        /// carChoice). Non-host only. Applies the host's choice to
        /// Global_98895 BEFORE the local stage-1 choice point; if this
        /// client already chose differently, logs a divergence warning
        /// and continues (instances diverge — recorded, not forced).
        /// Never throws.
        /// </summary>
        public void HandleCarChoice(string username, int missionId, int carChoice)
        {
            try
            {
                if (!_parallelJoined || _amHost)
                {
                    return;
                }
                if (_profile == null || _profile.CarChoiceGlobal <= 0)
                {
                    return;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                if (_carChoiceApplied)
                {
                    return; // already applied the host's choice
                }
                if (_localChoiceMade)
                {
                    // We already chose locally: compare, do not overwrite.
                    if (_localChoiceValue != carChoice)
                    {
                        Log("ParallelMission: DIVERGENCE — host chose car " + carChoice
                            + " but this client already chose " + _localChoiceValue
                            + ". Instances will run different choreography (different recordings per car).");
                        Notify("~y~StorySync:~s~ Car choice diverged from the host (host "
                            + carChoice + ", you " + _localChoiceValue + "). The chase may play out differently.");
                    }
                    return;
                }
                try
                {
                    GlobalVariable.Get(_profile.CarChoiceGlobal).Write<int>(carChoice);
                    _carChoiceApplied = true;
                    Log("ParallelMission: applied host's car choice " + carChoice
                        + " to Global_" + _profile.CarChoiceGlobal + " before the choice point.");
                }
                catch (Exception ex)
                {
                    LogOnce("carchoice-write", "ParallelMission: writing the car choice global failed: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                LogOnce("carchoice", "ParallelMission: HandleCarChoice failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // v4.3 — progress-flag relay (tonya1). The host's "wait for
        // Tonya" prompt is a STAGE, and the stage is a script local
        // (tonya1 iLocal_3335 in func_560) — not writable from SHVDN.
        // So the relay replicates CONDITIONS, not the flag: the host
        // reports "I am in the tow truck" / "Tonya is in the truck" /
        // "a car is attached"; the non-host makes the same thing true
        // in its own game (warps its player / Tonya into its local
        // tow truck, attaches the nearest mission car). The local
        // script then sees the same conditions and advances its own
        // stage. The apply retries every tick while the host flag is
        // set and the local condition is not met, so a player who
        // drives to the impound later still catches up. Never throws.
        // ------------------------------------------------------------------

        /// <summary>
        /// ProgressFlag relayed from the host: record it (the apply
        /// runs in PollProgressFlags, every tick). Host's own flags
        /// and flags for another mission are ignored. Never throws.
        /// </summary>
        public void HandleProgressFlag(string username, int missionId, int flagId, int value)
        {
            try
            {
                if (!_parallelJoined || _amHost)
                {
                    return;
                }
                if (missionId != StorySyncEvents.MissionIdUnknown
                    && _missionId != StorySyncEvents.MissionIdUnknown
                    && missionId != _missionId)
                {
                    return;
                }
                if (value != 0 && value != 1)
                {
                    return;
                }
                bool v = value == 1;
                switch (flagId)
                {
                    case StorySyncEvents.ProgressFlagInTowTruck:
                        if (_progressHostInTowTruck != v)
                        {
                            _progressHostInTowTruck = v;
                            Log("ParallelMission: host progress — player in tow truck = " + v + ".");
                        }
                        break;
                    case StorySyncEvents.ProgressFlagTonyaInTruck:
                        if (_progressHostTonyaInTruck != v)
                        {
                            _progressHostTonyaInTruck = v;
                            Log("ParallelMission: host progress — Tonya in tow truck = " + v + ".");
                        }
                        break;
                    case StorySyncEvents.ProgressFlagCarAttached:
                        if (_progressHostCarAttached != v)
                        {
                            _progressHostCarAttached = v;
                            Log("ParallelMission: host progress — car attached to tow truck = " + v + ".");
                        }
                        break;
                    default:
                        LogOnce("progressflag-unknown", "ParallelMission: unknown progress flag id " + flagId + ", ignoring.");
                        break;
                }
            }
            catch (Exception ex)
            {
                LogOnce("progressflag", "ParallelMission: HandleProgressFlag failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Per-tick progress-flag driver (called from Tick while
        /// parallel-joined). Host: poll the local conditions and
        /// send on change. Non-host: apply the received host flags
        /// (replicate the conditions). Tonya profiles only — the
        /// flags need a tow truck (TowTruckX/Y). Never throws.
        /// </summary>
        private void PollProgressFlags()
        {
            try
            {
                if (!_parallelJoined || _profile == null)
                {
                    return;
                }
                if (_profile.TowTruckX == 0f && _profile.TowTruckY == 0f)
                {
                    return; // no tow truck in this profile (armenian1)
                }
                if (_amHost)
                {
                    // Find the truck once; the three conditions all
                    // read off it (a scan per condition would be
                    // three full vehicle sweeps per tick).
                    Vehicle truck = FindLocalTowTruck();
                    bool inTruck = truck != null && IsPlayerInTowTruck(truck);
                    if (inTruck != _progressSentInTowTruck)
                    {
                        _progressSentInTowTruck = inTruck;
                        SendProgressFlag(StorySyncEvents.ProgressFlagInTowTruck, inTruck ? 1 : 0);
                    }
                    bool tonyaIn = truck != null && IsTonyaInTruck(truck);
                    if (tonyaIn != _progressSentTonyaInTruck)
                    {
                        _progressSentTonyaInTruck = tonyaIn;
                        SendProgressFlag(StorySyncEvents.ProgressFlagTonyaInTruck, tonyaIn ? 1 : 0);
                    }
                    bool attached = truck != null && IsCarAttachedToTowTruck(truck);
                    if (attached != _progressSentCarAttached)
                    {
                        _progressSentCarAttached = attached;
                        SendProgressFlag(StorySyncEvents.ProgressFlagCarAttached, attached ? 1 : 0);
                    }
                }
                else
                {
                    ApplyProgressFlags();
                }
            }
            catch (Exception ex)
            {
                LogOnce("progress-poll", "ParallelMission: PollProgressFlags failed: " + ex.Message);
            }
        }

        private void SendProgressFlag(int flagId, int value)
        {
            try
            {
                API.SendCustomEvent(StorySyncEvents.ProgressFlag, Username(), _missionId, flagId, value);
                Log("ParallelMission: sent progress flag " + flagId + " = " + value + ".");
            }
            catch (Exception ex)
            {
                LogOnce("progress-send", "ParallelMission: sending progress flag failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Non-host: replicate the host's progress conditions in the
        /// local game. Retries every tick while a host flag is set and
        /// the local condition is not met. Never throws.
        /// </summary>
        private void ApplyProgressFlags()
        {
            try
            {
                if (!_progressHostInTowTruck && !_progressHostTonyaInTruck && !_progressHostCarAttached)
                {
                    return;
                }
                Vehicle truck = FindLocalTowTruck();
                if (truck == null)
                {
                    return; // no local tow truck yet — retry next tick
                }
                if (_progressHostInTowTruck && !IsPlayerInTowTruck(truck))
                {
                    WarpPlayerIntoTowTruck(truck);
                }
                if (_progressHostTonyaInTruck && !IsTonyaInTruck(truck))
                {
                    WarpTonyaIntoTowTruck(truck);
                }
                if (_progressHostCarAttached && !IsCarAttachedToTowTruck(truck))
                {
                    AttachNearestCarToTowTruck(truck);
                }
            }
            catch (Exception ex)
            {
                LogOnce("progress-apply", "ParallelMission: ApplyProgressFlags failed: " + ex.Message);
            }
        }

        private void WarpPlayerIntoTowTruck(Vehicle truck)
        {
            try
            {
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !EntityStillExists(character) || truck == null || !EntityStillExists(truck))
                {
                    return;
                }
                float dist = Vector3.Distance(character.Position, truck.Position);
                if (dist > ProgressWarpRadiusM)
                {
                    // Too far to warp (would be a mystery teleport):
                    // tell the player to drive to the impound; the
                    // apply retries when they arrive.
                    LogOnce("progress-far", "ParallelMission: host is in the tow truck but you are "
                        + (int)dist + "m away — drive to the impound and you will catch up.");
                    Notify("~y~StorySync:~s~ The host is in the tow truck — drive to the impound to catch up.");
                    return;
                }
                character.SetIntoVehicle(truck, VehicleSeat.Driver);
                Log("ParallelMission: host is in the tow truck — warped you into your local tow truck ("
                    + (int)dist + "m away).");
                Notify("~g~StorySync:~s~ Caught up — you are in the tow truck, like the host.");
            }
            catch (Exception ex)
            {
                LogOnce("progress-warp-player", "ParallelMission: warping the player into the tow truck failed: " + ex.Message);
            }
        }

        private void WarpTonyaIntoTowTruck(Vehicle truck)
        {
            try
            {
                Ped tonya = FindTonyaPed();
                if (tonya == null || truck == null || !EntityStillExists(truck))
                {
                    return;
                }
                tonya.SetIntoVehicle(truck, VehicleSeat.Passenger);
                Log("ParallelMission: host's Tonya is in the tow truck — warped your local Tonya in.");
            }
            catch (Exception ex)
            {
                LogOnce("progress-warp-tonya", "ParallelMission: warping Tonya into the tow truck failed: " + ex.Message);
            }
        }

        private void AttachNearestCarToTowTruck(Vehicle truck)
        {
            try
            {
                if (truck == null || !EntityStillExists(truck))
                {
                    return;
                }
                Vehicle nearest = null;
                float nearestDist = ProgressAttachRadiusM;
                Vehicle[] vehicles = null;
                try
                {
                    vehicles = World.GetAllVehicles();
                }
                catch (Exception ex)
                {
                    LogOnce("progress-allvehicles", "ParallelMission: World.GetAllVehicles failed: " + ex.Message);
                    return;
                }
                if (vehicles == null)
                {
                    return;
                }
                foreach (Vehicle v in vehicles)
                {
                    try
                    {
                        if (v == null || !v.Exists() || v.Handle == truck.Handle)
                        {
                            continue;
                        }
                        // Tow target: a mission-flagged vehicle that is
                        // NOT a tow truck (offset model) — you tow cars,
                        // not tow trucks. The mission's target car is a
                        // mission entity with a normal car model; random
                        // traffic and the other tow truck are excluded.
                        if (_offsetModelHashes.Contains(v.Model.Hash))
                        {
                            continue;
                        }
                        bool missionEntity = false;
                        try
                        {
                            missionEntity = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                        }
                        catch (Exception)
                        {
                            // Best effort.
                        }
                        if (!missionEntity)
                        {
                            continue;
                        }
                        float d = Vector3.Distance(v.Position, truck.Position);
                        if (d < nearestDist)
                        {
                            nearestDist = d;
                            nearest = v;
                        }
                    }
                    catch (Exception)
                    {
                        // Best effort per vehicle.
                    }
                }
                if (nearest == null)
                {
                    // No mission car near the truck yet — the player
                    // attaches it manually, or the retry catches it
                    // when they drive it in.
                    return;
                }
                try
                {
                    Function.Call(Hash.ATTACH_VEHICLE_TO_TOW_TRUCK, truck.Handle, nearest.Handle);
                    Log("ParallelMission: host has a car attached — attached your nearest mission car ("
                        + nearest.Model + ", " + (int)nearestDist + "m) to your local tow truck.");
                }
                catch (Exception ex)
                {
                    LogOnce("progress-attach", "ParallelMission: ATTACH_VEHICLE_TO_TOW_TRUCK failed: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                LogOnce("progress-attach2", "ParallelMission: AttachNearestCarToTowTruck failed: " + ex.Message);
            }
        }

        /// <summary>
        /// The local tow truck: a mission-flagged vehicle whose model
        /// is a profile offset model (towtruck). Null when the script
        /// has not created it yet. Never throws.
        /// </summary>
        private Vehicle FindLocalTowTruck()
        {
            try
            {
                Vehicle[] vehicles = World.GetAllVehicles();
                if (vehicles == null)
                {
                    return null;
                }
                Vehicle best = null;
                float bestDist = float.MaxValue;
                Ped character = Game.Player != null ? Game.Player.Character : null;
                Vector3 refPos = (character != null && EntityStillExists(character))
                    ? character.Position : Vector3.Zero;
                foreach (Vehicle v in vehicles)
                {
                    try
                    {
                        if (v == null || !v.Exists())
                        {
                            continue;
                        }
                        if (!_offsetModelHashes.Contains(v.Model.Hash))
                        {
                            continue;
                        }
                        bool missionEntity = false;
                        try
                        {
                            missionEntity = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, v.Handle);
                        }
                        catch (Exception)
                        {
                            // Best effort.
                        }
                        if (!missionEntity)
                        {
                            continue;
                        }
                        float d = Vector3.Distance(v.Position, refPos);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = v;
                        }
                    }
                    catch (Exception)
                    {
                        // Best effort per vehicle.
                    }
                }
                return best;
            }
            catch (Exception ex)
            {
                LogOnce("progress-findtruck", "ParallelMission: FindLocalTowTruck failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Tonya's ped: a mission-flagged ped with the ig_tonya
        /// model. Null when she does not exist (yet). Never throws.
        /// </summary>
        private Ped FindTonyaPed()
        {
            try
            {
                if (_tonyaPedModelHash == 0)
                {
                    return null;
                }
                Ped[] peds = World.GetAllPeds();
                if (peds == null)
                {
                    return null;
                }
                foreach (Ped p in peds)
                {
                    try
                    {
                        if (p == null || !p.Exists())
                        {
                            continue;
                        }
                        if (p.Model.Hash != _tonyaPedModelHash)
                        {
                            continue;
                        }
                        bool missionEntity = false;
                        try
                        {
                            missionEntity = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, p.Handle);
                        }
                        catch (Exception)
                        {
                            // Best effort.
                        }
                        if (missionEntity)
                        {
                            return p;
                        }
                    }
                    catch (Exception)
                    {
                        // Best effort per ped.
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                LogOnce("progress-findtonya", "ParallelMission: FindTonyaPed failed: " + ex.Message);
                return null;
            }
        }

        private bool IsPlayerInTowTruck(Vehicle truck)
        {
            try
            {
                if (truck == null || !EntityStillExists(truck))
                {
                    return false;
                }
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !EntityStillExists(character))
                {
                    return false;
                }
                Vehicle current = null;
                try
                {
                    current = character.CurrentVehicle;
                }
                catch (Exception)
                {
                    // Best effort.
                }
                return current != null && current.Handle == truck.Handle;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool IsTonyaInTruck(Vehicle truck)
        {
            try
            {
                if (truck == null || !EntityStillExists(truck))
                {
                    return false;
                }
                Ped tonya = FindTonyaPed();
                if (tonya == null)
                {
                    return false;
                }
                Vehicle current = null;
                try
                {
                    current = tonya.CurrentVehicle;
                }
                catch (Exception)
                {
                    // Best effort.
                }
                return current != null && current.Handle == truck.Handle;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool IsCarAttachedToTowTruck(Vehicle truck)
        {
            try
            {
                if (truck == null || !EntityStillExists(truck))
                {
                    return false;
                }
                int attached = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO_TOW_TRUCK, truck.Handle);
                return attached != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Checkpoint restart (the game's own retry path, research §4.4):
        /// terminate the local instance, set Global_102486 = 10 and .f_2
        /// = checkpointIndex, then start the script again — the script
        /// resumes at the checkpoint via func_951. Never throws.
        /// </summary>
        private void RestartAtCheckpoint(int checkpointIndex)
        {
            try
            {
                AbortLocalInstance();
                try
                {
                    // VERIFIED in the decompiled scripts (research §4):
                    // Global_102486 9/10 = failed/awaiting restart,
                    // .f_2 = checkpoint index. Whether writing it from
                    // SHVDN steers the restart is NEEDS-WINDOWS-TEST.
                    GlobalVariable.Get(102486).Write<int>(10);
                    GlobalVariable.Get(102486).GetStructField(2).Write<int>(checkpointIndex);
                    _flowSetGameTime = Game.GameTime;
                }
                catch (Exception ex)
                {
                    LogOnce("restart-globals", "ParallelMission: writing Global_102486 for restart failed: " + ex.Message);
                }
                // Fresh attempt: re-arm the fail/outcome tracking. No
                // teleport — the player is already at the mission area
                // and the script's checkpoint path teleports them.
                // (AbortLocalInstance cleared _localScript, so re-set it
                // before arming the start — otherwise Tick would request
                // an empty script name.)
                _localScript = _missionScript;
                _failSent = false;
                _outcomeSent = false;
                _outcomePending = false;
                _wasMissionActiveLocal = false;
                _activeSlot = -1;
                _restarting = true;
                _teleportDone = true;
                _startPending = true;
                Log("ParallelMission: restarting '" + _missionScript + "' at checkpoint "
                    + checkpointIndex + " (Global_102486 = 10, .f_2 = " + checkpointIndex + ").");
                Notify("~y~StorySync:~s~ Resyncing to checkpoint " + CheckpointName(checkpointIndex) + ".");
            }
            catch (Exception ex)
            {
                LogOnce("restart", "ParallelMission: RestartAtCheckpoint failed: " + ex.Message);
            }
        }

        private string CheckpointName(int checkpointIndex)
        {
            try
            {
                if (_profile != null && _profile.Checkpoints != null
                    && checkpointIndex >= 0 && checkpointIndex < _profile.Checkpoints.Length)
                {
                    return _profile.Checkpoints[checkpointIndex];
                }
            }
            catch (Exception)
            {
                // Fall through to the numeric name.
            }
            return "checkpoint " + checkpointIndex;
        }

        private string StageLabelForCheckpoint(int checkpointIndex)
        {
            try
            {
                if (_profile != null
                    && string.Equals(_profile.ScriptName, "armenian1", StringComparison.OrdinalIgnoreCase)
                    && checkpointIndex >= 0 && checkpointIndex < Armenian1StageLabels.Length)
                {
                    return Armenian1StageLabels[checkpointIndex];
                }
                return CheckpointName(checkpointIndex);
            }
            catch (Exception)
            {
                return CheckpointName(checkpointIndex);
            }
        }

        // ------------------------------------------------------------------
        // Sending (client -> server)
        // ------------------------------------------------------------------

        private void SendStageUpdate(string blipSignature)
        {
            try
            {
                API.SendCustomEvent(StorySyncEvents.StageUpdate, Username(), _missionId,
                    StorySyncEvents.StageUnknown, _localCheckpointIndex, blipSignature ?? "");
            }
            catch (Exception ex)
            {
                LogOnce("sendstage", "ParallelMission: sending StageUpdate failed: " + ex.Message);
            }
        }

        private void SendMissionEnded(int passedState)
        {
            try
            {
                API.SendCustomEvent(StorySyncEvents.MissionEnded, Username(), _missionId, passedState);
                _outcomeSent = true;
                _outcomePending = false;
                Log("ParallelMission: sent MissionEnded (missionId " + _missionId
                    + ", passedState " + passedState + ").");
            }
            catch (Exception ex)
            {
                LogOnce("sendended", "ParallelMission: sending MissionEnded failed: " + ex.Message);
                // Do not mark it sent: the retry window re-arms below.
                _outcomePending = true;
                _outcomeDeadlineGameTime = Game.GameTime + OutcomeRetryMs;
            }
        }

        private void SendMissionFailed(int failCode, int checkpointIndex)
        {
            try
            {
                API.SendCustomEvent(StorySyncEvents.MissionFailed, Username(), _missionId,
                    failCode, checkpointIndex);
                _failSent = true;
                Log("ParallelMission: sent MissionFailed (failCode " + failCode
                    + ", checkpoint " + checkpointIndex + ").");
            }
            catch (Exception ex)
            {
                LogOnce("sendfailed", "ParallelMission: sending MissionFailed failed: " + ex.Message);
            }
        }

        private void SendCarChoice(int carChoice)
        {
            try
            {
                API.SendCustomEvent(StorySyncEvents.CarChoice, Username(), _missionId, carChoice);
                _carChoiceSent = true;
                Log("ParallelMission: sent CarChoice " + carChoice + ".");
            }
            catch (Exception ex)
            {
                LogOnce("sendchoice", "ParallelMission: sending CarChoice failed: " + ex.Message);
            }
        }

        // (No SendCheckpointResync: the server-side MissionDirector
        // originates CheckpointResync; clients only receive it. The
        // server registers no handler for a client-sent CheckpointResync,
        // so a host-sent one would be dropped — see HandleStageUpdate.)

        // ------------------------------------------------------------------
        // Protagonist switch — CutsceneSync snapshot/restore discipline
        // (copied from SharedMissionClient; do not refactor that file).
        // ------------------------------------------------------------------

        /// <summary>
        /// Returns true when a switch was STARTED (teleport waits for it);
        /// false when no switch is needed or it could not start.
        /// </summary>
        private bool BeginProtagonistSwitch(string missionProtagonist)
        {
            if (string.IsNullOrEmpty(missionProtagonist))
            {
                return false;
            }
            string mine = CutsceneSync.ResolveCurrentProtagonist();
            if (string.IsNullOrEmpty(mine))
            {
                return false;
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
                Log("ParallelMission: could not snapshot current character — no protagonist switch.");
                return false;
            }
            try
            {
                model.Request(500);
            }
            catch (Exception ex)
            {
                LogOnce("modelrequest", "ParallelMission: model Request failed: " + ex.Message);
            }
            _switchModel = model;
            _switchStartedGameTime = Game.GameTime;
            _switchPending = true;
            Log("ParallelMission: switching protagonist " + mine + " -> " + target + " for the mission.");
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
                LogOnce("modelload", "ParallelMission: model IsLoaded check failed: " + ex.Message);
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
                    LogOnce("changemodel", "ParallelMission: ChangeModel failed: " + ex.Message);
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
                    Log("ParallelMission: protagonist switch failed — staying as-is, teleporting anyway.");
                    _snapshot = new ProtagonistSnapshot();
                    BeginTeleport();
                    return;
                }
                _switched = true;
                Log("ParallelMission: protagonist switched for parallel mode.");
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
                Log("ParallelMission: protagonist model did not load in time — staying as-is, teleporting anyway.");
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
                LogOnce("snapshot", "ParallelMission: snapshot failed: " + ex.Message);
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
                LogOnce("restore", "ParallelMission: restore model Request failed: " + ex.Message);
            }
            if (model == null)
            {
                _restorePending = false;
                Log("ParallelMission: could not restore protagonist model — player keeps the switched character.");
                Notify("~r~StorySync:~s~ Could not restore your character after the mission. Switch characters in story mode to fix it.");
                return;
            }
            _restoreModel = model;
            _restoreStartedGameTime = Game.GameTime;
            _restorePending = true;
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
                LogOnce("restore", "ParallelMission: restore model IsLoaded check failed: " + ex.Message);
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
                    Log("ParallelMission: protagonist model did not load for restore — player keeps the switched character.");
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
                LogOnce("restore", "ParallelMission: restore ChangeModel failed: " + ex.Message);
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
                Log("ParallelMission: restore ChangeModel failed — player keeps the switched character.");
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
                LogOnce("restore", "ParallelMission: applying snapshot failed: " + ex.Message);
            }
            Log("ParallelMission: protagonist restored.");
        }

        // ------------------------------------------------------------------
        // Join teleport (SharedMissionClient pattern, copied)
        // ------------------------------------------------------------------

        private void BeginTeleport()
        {
            _teleportPending = true;
            _teleportDone = false;
            _teleportStartedGameTime = Game.GameTime;
            // v4.2 — fresh teleport, fresh settle state.
            _teleportWaitedForCutscene = false;
            _cutsceneEndedGameTime = 0;
            DriveTeleportRetry();
        }

        private void DriveTeleportRetry()
        {
            if (!_teleportPending)
            {
                return;
            }
            // A failed/abandoned teleport never blocks the start: the
            // mission script teleports the player itself at stage 0.
            // Mark done on every exit path so _startPending can proceed.
            // v4.3 — adopt BEFORE the cutscene wait (seamless start):
            // if the profile's script is already running locally (it
            // started after the join began, or the EnterParallelMode
            // check missed it — including via the cutscene signal,
            // which fires while the intro cutscene is playing), adopt
            // it and skip the teleport — the player is already at the
            // mission; yanking them mid-mission is what the Dec 3
            // test 2 crash followed. In v4.2 this check sat AFTER the
            // cutscene wait, so it was unreachable while a cutscene
            // was active (Dec 3 run 2: the join waited on the stuck
            // cutscene for the full 120 s and never adopted).
            if (IsProfileScriptRunningLocally(_localScript))
            {
                _teleportPending = false;
                _teleportDone = true;
                AdoptLocalInstance(_localScript);
                Log("ParallelMission: already in '" + _displayName
                    + "' — join teleport skipped (player is already in the mission).");
                return;
            }

            bool cutsceneActive = false;
            try
            {
                cutsceneActive = Game.IsCutsceneActive;
            }
            catch (Exception)
            {
                // Best effort.
            }
            if (cutsceneActive)
            {
                // v4.3 — a cutscene that is not ADVANCING is stuck,
                // not playing: do not wait on it. The watchdog
                // (CutsceneWatcher) stops it in ~10 s; if it has
                // already crossed the threshold, proceed with the
                // join now instead of waiting the full 120 s timeout
                // (Dec 3 run 2: the join waited 119 s on a cutscene
                // whose time never moved). A stuck cutscene never
                // really played, so there is no post-cutscene setup
                // to settle for — clear the waited flag.
                bool stuck = false;
                try
                {
                    stuck = _cutsceneSync != null && _cutsceneSync.IsCutsceneStuck();
                }
                catch (Exception)
                {
                    // Best effort.
                }
                if (stuck)
                {
                    Log("ParallelMission: cutscene is stuck (time not advancing) — not waiting on it, proceeding with the join.");
                    _teleportWaitedForCutscene = false;
                    _cutsceneEndedGameTime = 0;
                    // Fall through to the teleport below.
                }
                else
                {
                    // v4.2 — this teleport is waiting out a cutscene; the
                    // settle clock (below) starts when it ends. Reset the
                    // end time here so a second cutscene gets a fresh
                    // settle instead of reusing the first one's.
                    _teleportWaitedForCutscene = true;
                    _cutsceneEndedGameTime = 0;
                    if (ElapsedMs(Game.GameTime, _teleportStartedGameTime) >= TeleportRetryTimeoutMs)
                    {
                        _teleportPending = false;
                        _teleportDone = true;
                        Log("ParallelMission: cutscene never ended — join teleport abandoned (the mission script places the player).");
                        // v4.1: the join faded the screen out — fade back in
                        // NOW, in this same tick, instead of relying on
                        // Tick's fade-in block (the Dec 3 playtest left the
                        // screen black here). Tick still retries after the
                        // cutscene ends if this fade is swallowed by it.
                        try
                        {
                            if (_party != null)
                            {
                                _party.FadeIn();
                            }
                        }
                        catch (Exception ex)
                        {
                            LogOnce("party-fadein-abandon", "ParallelMission: party FadeIn on teleport abandon failed: " + ex.Message);
                        }
                    }
                    return;
                }
            }

            // v4.2 — settle: if this teleport waited out a cutscene,
            // do not land on the exact tick the cutscene ends — the
            // mission script is doing post-cutscene setup then (Dec 3
            // test 2 crashed on that tick). Wait a short settle after
            // the cutscene ends before moving the player. A teleport
            // that never waited on a cutscene lands at once.
            if (_teleportWaitedForCutscene)
            {
                if (_cutsceneEndedGameTime == 0)
                {
                    _cutsceneEndedGameTime = Game.GameTime;
                    return;
                }
                if (ElapsedMs(Game.GameTime, _cutsceneEndedGameTime) < PostCutsceneSettleMs)
                {
                    return;
                }
                _teleportWaitedForCutscene = false;
            }

            Ped character = null;
            try
            {
                character = Game.Player != null ? Game.Player.Character : null;
            }
            catch (Exception ex)
            {
                LogOnce("character", "ParallelMission: could not read player character: " + ex.Message);
                _teleportPending = false;
                _teleportDone = true;
                return;
            }
            if (character == null || !EntityStillExists(character))
            {
                _teleportPending = false;
                _teleportDone = true;
                return;
            }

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
                _teleportDone = true;
                Log("ParallelMission: you are in a vehicle — join teleport skipped, drive to the host.");
                return;
            }

            Vector3 hostPos;
            if (!TryGetHostPosition(out hostPos))
            {
                // Fallback: the mission's trigger coords from the profile
                // (armenian1: Simeon's dealership; tonya1/2/5: Tonya's
                // spot outside the liquor store). tonya3/4 have no map
                // trigger (0,0,0) — no fallback there.
                if (_profile != null && (_profile.TriggerX != 0f || _profile.TriggerY != 0f))
                {
                    hostPos = new Vector3(_profile.TriggerX, _profile.TriggerY, _profile.TriggerZ);
                    Log("ParallelMission: host position unknown — teleporting to the mission trigger instead.");
                }
                else if (ElapsedMs(Game.GameTime, _teleportStartedGameTime) >= TeleportRetryTimeoutMs)
                {
                    _teleportPending = false;
                    _teleportDone = true;
                    Log("ParallelMission: host position never arrived — join teleport abandoned (drive to the host).");
                    Notify("~y~StorySync:~s~ Could not find the host to teleport to. Drive to them.");
                    return;
                }
                else
                {
                    return; // retry next tick
                }
            }

            try
            {
                character.Position = hostPos + TeleportOffset;
            }
            catch (Exception ex)
            {
                LogOnce("teleport", "ParallelMission: teleport failed: " + ex.Message);
                _teleportPending = false;
                _teleportDone = true;
                return;
            }
            _teleportPending = false;
            _teleportDone = true;
            Log("ParallelMission: teleported next to the host (" + hostPos + ").");
        }

        private bool TryGetHostPosition(out Vector3 position)
        {
            position = Vector3.Zero;
            try
            {
                // Same public API as SharedMissionClient.TryGetHostPosition
                // (API.Players[hostId].Position).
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
                LogOnce("hostpos", "ParallelMission: could not read host position: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Local instance — START_NEW_SCRIPT (same flow as
        // SharedMissionClient.RequestLocalInstance, but parallel mode IS
        // the enabled path: no LocalInstanceEnabled gate, and the guard
        // is polled (a restart's old thread needs a tick to die) instead
        // of cancelling at once).
        // ------------------------------------------------------------------

        /// <summary>
        /// v4.2 — is this profile's script already running locally?
        /// Three signals, in order. The thread-count native alone is
        /// NOT trusted: during the tonya1 intro cutscene it read 0
        /// for 16 s while the script was running (Dec 3 test 2 — the
        /// rogue guard took 20:13:27 -&gt; 20:13:43 to detect tonya1).
        ///   (a) the v4.1 rogue guard's _rogueScript names this
        ///       script — an in-memory record, immune to the cutscene
        ///       unreliability;
        ///   (b) the thread-count native
        ///       (GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH);
        ///   (c) the mission flag: Game.IsMissionActive while joining
        ///       this profile — the flag is active and the profile
        ///       matches. (c) cannot distinguish a NON-profile mission:
        ///       it is only used in the join path, where the host's
        ///       relay names this profile. If the rogue guard knows a
        ///       DIFFERENT profile is running, (c) does not fire (that
        ///       other mission explains the flag).
        /// Never true while _restarting: a checkpoint restart
        /// terminates the old thread first, and DriveLocalInstance's
        /// guard owns that case (it polls the thread count until the
        /// old thread dies). Never throws.
        /// </summary>
        private bool IsProfileScriptRunningLocally(string scriptName)
        {
            if (string.IsNullOrEmpty(scriptName))
            {
                return false;
            }
            if (_restarting)
            {
                return false;
            }
            if (string.Equals(_rogueScript, scriptName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (IsScriptRunning(scriptName))
            {
                return true;
            }
            if (!string.IsNullOrEmpty(_rogueScript))
            {
                // A different profile is running — it explains the flag.
                return false;
            }
            // v4.3 — cutscene signal (the seamless-start fix, Dec 3
            // test 3 run 2): a cutscene active while the player is
            // near this profile's trigger means the local instance is
            // already running — the player walked up to the trigger
            // and the mission's intro cutscene started, but the
            // thread-count native has not caught up yet (it lags
            // 16-18 s during cutscenes, and in run 2 the join arrived
            // at 15 s, before it could fire). Without this signal the
            // join takes the normal path (fade-out + switch +
            // teleport) over a cutscene that is already playing, and
            // the teleport then waits on that cutscene for the full
            // 120 s timeout. tonya1: the intro cutscene stages the
            // player at ~(81,-1479), ~95 m from Tonya's trigger.
            // tonya3/4 have no map trigger (0,0,0) and no cutscene,
            // so the signal does not apply to them.
            if (IsProfileCutsceneActiveLocally(scriptName))
            {
                return true;
            }
            try
            {
                return Game.IsMissionActive;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// v4.3 — true when a cutscene is active and the player is
        /// within CutsceneAdoptRadiusM of the profile's trigger: the
        /// local instance of this profile is running (in its intro
        /// cutscene). The cutscene's staging position is the player's
        /// position during the cutscene (the script teleports the
        /// player there), so the current player position is the
        /// signal. Never throws.
        /// </summary>
        private bool IsProfileCutsceneActiveLocally(string scriptName)
        {
            try
            {
                if (!Game.IsCutsceneActive)
                {
                    return false;
                }
                MissionProfile profile = MissionProfiles.ByScript(scriptName);
                if (profile == null || (profile.TriggerX == 0f && profile.TriggerY == 0f))
                {
                    return false; // no map trigger (tonya3/4) — no signal
                }
                Ped character = Game.Player != null ? Game.Player.Character : null;
                if (character == null || !EntityStillExists(character))
                {
                    return false;
                }
                Vector3 trigger = new Vector3(profile.TriggerX, profile.TriggerY, profile.TriggerZ);
                float dist = Vector3.Distance(character.Position, trigger);
                return dist <= CutsceneAdoptRadiusM;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// v4.2 — adopt a local instance that is already running
        /// instead of starting a second one. Sets _localState Running
        /// with no thread id (no liveness check, same as
        /// DriveLocalInstance's existing adopt), consumes the rogue
        /// record (the rogue start IS now our instance), and clears
        /// _startPending so no REQUEST_SCRIPT follows. Never throws.
        /// </summary>
        private bool AdoptLocalInstance(string scriptName)
        {
            try
            {
                _localScript = scriptName;
                _localThreadId = 0;
                _localState = LocalInstanceState.Running;
                _restarting = false;
                // Consume the rogue record only when it names this
                // script — a different rogue running concurrently
                // keeps its record (the guard is off while joined,
                // so it is only a record, never a terminate).
                if (string.Equals(_rogueScript, scriptName, StringComparison.OrdinalIgnoreCase))
                {
                    _rogueScript = "";
                }
                _startPending = false;
                Log("ParallelMission: '" + scriptName + "' is already running locally — joining that instance instead of starting a second.");
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("adopt", "ParallelMission: AdoptLocalInstance failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Starts a LOCAL instance of the mission script. Request-first
        /// flow: DOES_SCRIPT_EXIST -> REQUEST_SCRIPT -> poll
        /// HAS_SCRIPT_LOADED -> guard (threads running == 0) ->
        /// START_NEW_SCRIPT(name, 1828) -> SET_SCRIPT_AS_NO_LONGER_NEEDED.
        /// Returns false when the script is unknown or the request could
        /// not start. Never throws.
        /// </summary>
        public bool RequestLocalInstance(string missionScript)
        {
            if (_stopped)
            {
                return false;
            }
            if (_localState != LocalInstanceState.Idle)
            {
                Log("ParallelMission: a local instance is already starting/running — not starting " + missionScript + ".");
                return false;
            }
            // v4.2 — adopt before requesting (belt-and-braces; Tick
            // checks first, but this is the last gate before
            // REQUEST_SCRIPT): if the script is already running
            // locally, adopt it instead of calling REQUEST_SCRIPT on
            // a running mission script.
            if (IsProfileScriptRunningLocally(missionScript))
            {
                return AdoptLocalInstance(missionScript);
            }
            MissionProfile profile = MissionProfiles.ByScript(missionScript);
            if (profile == null)
            {
                Log("ParallelMission: '" + missionScript + "' has no parallel profile — not starting it.");
                return false;
            }
            try
            {
                int scriptHash = Game.GenerateHash(profile.ScriptName);
                bool exists = Function.Call<bool>(Hash.DOES_SCRIPT_EXIST, scriptHash);
                if (!exists)
                {
                    Log("ParallelMission: script '" + profile.ScriptName + "' does not exist in the game files — not starting it.");
                    return false;
                }
                Function.Call(Hash.REQUEST_SCRIPT, profile.ScriptName);
            }
            catch (Exception ex)
            {
                LogOnce("request", "ParallelMission: REQUEST_SCRIPT failed for " + profile.ScriptName + ": " + ex.Message);
                return false;
            }
            _localScript = profile.ScriptName;
            _localRequestStartedGameTime = Game.GameTime;
            _localState = LocalInstanceState.WaitingLoad;
            Log("ParallelMission: requesting local instance of '" + profile.ScriptName + "' (" + profile.DisplayName + ").");
            return true;
        }

        /// <summary>
        /// Aborts a locally-started mission instance:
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
            if (TerminateScript(script))
            {
                Log("ParallelMission: terminated local instance of '" + script + "'.");
            }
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
                        loaded = Function.Call<bool>(Hash.HAS_SCRIPT_LOADED, _localScript);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("hasloaded", "ParallelMission: HAS_SCRIPT_LOADED failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    if (!loaded)
                    {
                        if (ElapsedMs(Game.GameTime, _localRequestStartedGameTime) >= ScriptLoadTimeoutMs)
                        {
                            Log("ParallelMission: script '" + _localScript + "' did not load in "
                                + ScriptLoadTimeoutMs + "ms — abandoning local instance.");
                            CancelLocalRequest();
                        }
                        return; // keep polling
                    }

                    // Loaded: guard against double-start. Unlike the v3
                    // experiment this polls the guard: after a TERMINATE
                    // the old thread needs a tick to die, and cancelling
                    // at once would break every checkpoint restart.
                    int running = 0;
                    try
                    {
                        int scriptHash = Game.GenerateHash(_localScript);
                        running = Function.Call<int>(
                            Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, scriptHash);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("guard", "ParallelMission: thread-count guard failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    if (running > 0)
                    {
                        if (!_restarting
                            && ElapsedMs(Game.GameTime, _localRequestStartedGameTime) >= GuardTimeoutMs)
                        {
                            // Fresh join, but the script is already running
                            // locally (the player triggered it themselves):
                            // do NOT double-start — treat it as joined.
                            Log("ParallelMission: '" + _localScript + "' is already running locally ("
                                + running + " thread(s)) — joining that instance instead of starting a second.");
                            _localThreadId = 0; // unknown thread; no liveness check
                            _localState = LocalInstanceState.Running;
                            return;
                        }
                        if (_restarting
                            && ElapsedMs(Game.GameTime, _localRequestStartedGameTime) >= ScriptLoadTimeoutMs)
                        {
                            Log("ParallelMission: old thread of '" + _localScript
                                + "' did not die after TERMINATE — abandoning the restart (retry manually).");
                            Notify("~r~StorySync:~s~ Could not restart the mission after the resync. Retry it manually.");
                            CancelLocalRequest();
                            return;
                        }
                        return; // keep polling the guard
                    }
                    _restarting = false;

                    int threadId = 0;
                    try
                    {
                        threadId = Function.Call<int>(Hash.START_NEW_SCRIPT,
                            _localScript, LocalInstanceStackSize);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("start", "ParallelMission: START_NEW_SCRIPT failed: " + ex.Message);
                        CancelLocalRequest();
                        return;
                    }
                    try
                    {
                        Function.Call(Hash.SET_SCRIPT_AS_NO_LONGER_NEEDED, _localScript);
                    }
                    catch (Exception)
                    {
                        // Best effort.
                    }
                    if (threadId == 0)
                    {
                        Log("ParallelMission: START_NEW_SCRIPT('" + _localScript + "') returned 0 — the mission did not start.");
                        _localState = LocalInstanceState.Idle;
                        _localScript = "";
                        return;
                    }
                    _localThreadId = threadId;
                    _localState = LocalInstanceState.Running;
                    Log("ParallelMission: local instance of '" + _localScript + "' started (thread " + threadId + ").");
                    return;
                }

                if (_localState == LocalInstanceState.Running)
                {
                    if (_localThreadId == 0)
                    {
                        return; // joined a pre-existing thread; no id to poll
                    }
                    bool active = false;
                    try
                    {
                        active = Function.Call<bool>(Hash.IS_THREAD_ACTIVE, _localThreadId);
                    }
                    catch (Exception ex)
                    {
                        LogOnce("isactive", "ParallelMission: IS_THREAD_ACTIVE failed: " + ex.Message);
                        return; // do not end on a failed read
                    }
                    if (!active)
                    {
                        Log("ParallelMission: local instance thread " + _localThreadId + " ended.");
                        _localState = LocalInstanceState.Idle;
                        _localThreadId = 0;
                        _localScript = "";
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("localinstance", "ParallelMission: DriveLocalInstance failed: " + ex.Message);
            }
        }

        private void CancelLocalRequest()
        {
            string script = _localScript;
            _localState = LocalInstanceState.Idle;
            _localThreadId = 0;
            _localScript = "";
            _restarting = false;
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
        // Offset enforcement (non-host, every tick)
        // ------------------------------------------------------------------

        /// <summary>
        /// Per-tick offset enforcement (research §5.2): the profile's
        /// offset-model vehicles, near a script anchor (or near a target
        /// already set), are moved to anchor + 5 m lateral (right of the
        /// vehicle's heading), same heading/Z, zero velocity — RE-APPLIED
        /// EVERY TICK, because the script teleports them at stage
        /// boundaries. Paused while a cutscene is active. Skipped when
        /// the player is inside the vehicle (never yank a driven car),
        /// when any ped is in the driver seat (recording-driven — Lamar's
        /// car during the chase: do not fight its recording), and when
        /// the car is neither the player's car nor near the player
        /// (Lamar's car mid-chase). The attached target car in tonya
        /// missions is NOT in OffsetModels and is never offset
        /// (engine-side attach — it moves with the truck). Never throws.
        /// </summary>
        private void EnforceOffsets()
        {
            try
            {
                if (_profile == null || _offsetModelHashes.Count == 0)
                {
                    return;
                }
                bool cutsceneActive = false;
                try
                {
                    cutsceneActive = Game.IsCutsceneActive;
                }
                catch (Exception)
                {
                    // Best effort; a failed read does not block enforcement.
                }
                if (cutsceneActive)
                {
                    return;
                }
                bool missionActive = false;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("ismissonactive", "ParallelMission: Game.IsMissionActive failed: " + ex.Message);
                    return;
                }
                if (!missionActive)
                {
                    return;
                }
                Ped character = null;
                try
                {
                    character = Game.Player != null ? Game.Player.Character : null;
                }
                catch (Exception ex)
                {
                    LogOnce("character", "ParallelMission: could not read player character: " + ex.Message);
                    return;
                }
                if (character == null || !EntityStillExists(character))
                {
                    return;
                }
                Vector3 playerPos;
                try
                {
                    playerPos = character.Position;
                }
                catch (Exception ex)
                {
                    LogOnce("position", "ParallelMission: could not read player position: " + ex.Message);
                    return;
                }
                Vehicle playerVehicle = null;
                Vehicle lastVehicle = null;
                try { playerVehicle = character.CurrentVehicle; } catch (Exception) { }
                try { lastVehicle = character.LastVehicle; } catch (Exception) { }

                Vehicle[] vehicles = null;
                try
                {
                    vehicles = World.GetAllVehicles();
                }
                catch (Exception ex)
                {
                    LogOnce("allvehicles", "ParallelMission: World.GetAllVehicles failed: " + ex.Message);
                    return;
                }
                if (vehicles == null)
                {
                    return;
                }
                foreach (Vehicle vehicle in vehicles)
                {
                    try
                    {
                        if (vehicle == null || !vehicle.Exists())
                        {
                            continue;
                        }
                        if (!_offsetModelHashes.Contains(vehicle.Model.Hash))
                        {
                            continue;
                        }
                        bool missionEntity = false;
                        try
                        {
                            missionEntity = Function.Call<bool>(Hash.IS_ENTITY_A_MISSION_ENTITY, vehicle.Handle);
                        }
                        catch (Exception)
                        {
                            // Best effort: a failed check means "not ours".
                        }
                        if (!missionEntity)
                        {
                            continue;
                        }
                        if (playerVehicle != null && vehicle.Handle == playerVehicle.Handle)
                        {
                            continue; // player inside: never yank a driven car
                        }
                        Ped driver = null;
                        try
                        {
                            driver = vehicle.GetPedOnSeat(VehicleSeat.Driver);
                        }
                        catch (Exception)
                        {
                            // Best effort; a failed read does not block the offset.
                        }
                        if (driver != null && driver.Exists())
                        {
                            continue; // recording-driven with a driver — don't fight it
                        }
                        bool isPlayerCar = lastVehicle != null && vehicle.Handle == lastVehicle.Handle;
                        Vector3 vehiclePos = vehicle.Position;
                        if (!isPlayerCar && vehiclePos.DistanceTo(playerPos) > PlayerProximityM)
                        {
                            continue; // not ours and not near us (Lamar's car mid-chase)
                        }
                        Vector3 target;
                        if (!TryOffsetTarget(vehicle, vehiclePos, out target))
                        {
                            continue; // not near an anchor or a set target — leave it alone
                        }
                        try
                        {
                            vehicle.Position = target;
                        }
                        catch (Exception ex)
                        {
                            LogOnce("setpos", "ParallelMission: setting offset position failed: " + ex.Message);
                            continue;
                        }
                        // Heading is deliberately NOT touched (same heading
                        // as the script set); Z comes from the anchor.
                        try
                        {
                            vehicle.Velocity = Vector3.Zero;
                        }
                        catch (Exception)
                        {
                            // Best effort; the car is already placed.
                        }
                        _offsetTargets[vehicle.Handle] = target;
                    }
                    catch (Exception ex)
                    {
                        LogOnce("enforce-one", "ParallelMission: offset enforcement failed for one vehicle: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("enforce", "ParallelMission: EnforceOffsets failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Offset target for one vehicle: re-apply a target already set
        /// (the script teleports it back, or it drifted — within 3 m of
        /// the set target), or compute a fresh target from a script
        /// anchor within 3 m (anchor + lateral, right of the vehicle's
        /// heading). False when the vehicle is nowhere near an anchor or
        /// a set target — a car the player drove elsewhere is left
        /// alone. Never throws.
        /// </summary>
        private bool TryOffsetTarget(Vehicle vehicle, Vector3 vehiclePos, out Vector3 target)
        {
            target = Vector3.Zero;
            try
            {
                Vector3 existing;
                if (_offsetTargets.TryGetValue(vehicle.Handle, out existing))
                {
                    if (vehiclePos.DistanceTo(existing) <= AnchorRadiusM)
                    {
                        target = existing;
                        return true;
                    }
                }
                float heading = 0f;
                try
                {
                    heading = vehicle.Heading;
                }
                catch (Exception)
                {
                    return false;
                }
                // Right-hand side of the heading (same convention as
                // SpawnParking: forward = (-sin h, cos h), right =
                // (cos h, sin h)). At h = 0 (facing north / +Y) right is
                // +X (east).
                float rad = heading * (float)Math.PI / 180f;
                Vector3 right = new Vector3((float)Math.Cos(rad), (float)Math.Sin(rad), 0f);
                foreach (Vector3 anchor in _offsetAnchors)
                {
                    if (vehiclePos.DistanceTo(anchor) <= AnchorRadiusM)
                    {
                        target = new Vector3(
                            anchor.X + right.X * OffsetLateralM,
                            anchor.Y + right.Y * OffsetLateralM,
                            anchor.Z);
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                target = Vector3.Zero;
                return false;
            }
        }

        // ------------------------------------------------------------------
        // Blip stage observer (~500 ms)
        // ------------------------------------------------------------------

        /// <summary>
        /// Enumerate blips via GET_FIRST_BLIP_INFO_ID /
        /// GET_NEXT_BLIP_INFO_ID (sprite filter, Cfx.re pattern) and
        /// build a compact signature (sprite:type:coords:attached-entity-
        /// model, sorted, coords rounded to metres). On change, send
        /// StageUpdate + update the local stage label. The blip->stage
        /// map is EMPTY (Windows data task) — stageIndex and
        /// checkpointIndex stay -1 (unknown) until it is recorded, so
        /// the signature is logged for the test to map. Never throws.
        /// </summary>
        private void ObserveBlips()
        {
            try
            {
                if (!_parallelJoined)
                {
                    return;
                }
                int now = Game.GameTime;
                if (_lastBlipObserveGameTime != 0
                    && ElapsedMs(now, _lastBlipObserveGameTime) < BlipObserveIntervalMs)
                {
                    return;
                }
                _lastBlipObserveGameTime = now;
                string signature = BuildBlipSignature();
                if (signature == null)
                {
                    return;
                }
                if (string.Equals(signature, _lastBlipSignature, StringComparison.Ordinal))
                {
                    return; // unchanged — StageUpdate is on-change only
                }
                _lastBlipSignature = signature;
                UpdateStageLabel(signature, StorySyncEvents.CheckpointUnknown);
                SendStageUpdate(signature);
            }
            catch (Exception ex)
            {
                LogOnce("blips", "ParallelMission: ObserveBlips failed: " + ex.Message);
            }
        }

        private string BuildBlipSignature()
        {
            try
            {
                List<string> parts = new List<string>();
                for (int sprite = 0; sprite <= BlipSpriteMax; sprite++)
                {
                    int blip = 0;
                    try
                    {
                        blip = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, sprite);
                    }
                    catch (Exception)
                    {
                        continue; // this sprite id errors — try the next
                    }
                    while (blip != 0)
                    {
                        bool exists = false;
                        try
                        {
                            exists = Function.Call<bool>(Hash.DOES_BLIP_EXIST, blip);
                        }
                        catch (Exception)
                        {
                            // Best effort.
                        }
                        if (!exists)
                        {
                            break;
                        }
                        int type = 0;
                        Vector3 coords = Vector3.Zero;
                        int entityIndex = 0;
                        try { type = Function.Call<int>(Hash.GET_BLIP_INFO_ID_TYPE, blip); } catch (Exception) { }
                        try { coords = Function.Call<Vector3>(Hash.GET_BLIP_COORDS, blip); } catch (Exception) { }
                        try { entityIndex = Function.Call<int>(Hash.GET_BLIP_INFO_ID_ENTITY_INDEX, blip); } catch (Exception) { }
                        string model = "";
                        if (entityIndex != 0)
                        {
                            try
                            {
                                model = Function.Call<int>(Hash.GET_ENTITY_MODEL, entityIndex).ToString();
                            }
                            catch (Exception)
                            {
                                model = "?";
                            }
                        }
                        parts.Add(sprite + ":" + type + ":"
                            + ((int)coords.X) + "," + ((int)coords.Y) + "," + ((int)coords.Z)
                            + ":" + model);
                        try
                        {
                            blip = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, sprite);
                        }
                        catch (Exception)
                        {
                            break;
                        }
                    }
                }
                parts.Sort(StringComparer.Ordinal);
                return string.Join(";", parts.ToArray());
            }
            catch (Exception ex)
            {
                LogOnce("blipsig", "ParallelMission: BuildBlipSignature failed: " + ex.Message);
                return null;
            }
        }

        private void UpdateStageLabel(string blipSignature, int checkpointIndex)
        {
            try
            {
                string label = null;
                if (!string.IsNullOrEmpty(blipSignature))
                {
                    string mapped;
                    if (_blipStageLabels.TryGetValue(blipSignature, out mapped))
                    {
                        label = mapped;
                    }
                }
                if (label == null && checkpointIndex >= 0)
                {
                    label = StageLabelForCheckpoint(checkpointIndex);
                    _localCheckpointIndex = checkpointIndex;
                }
                if (label == null)
                {
                    // No map entry: log the raw signature for the Windows
                    // test to map (this is the data the blip->stage map
                    // is built from — one line per new signature).
                    Log("ParallelMission: blip signature (unmapped — log for the Windows test): " + blipSignature);
                    return;
                }
                if (!string.Equals(label, _stageLabel, StringComparison.Ordinal))
                {
                    _stageLabel = label;
                    Log("ParallelMission: stage — " + label + ".");
                    Notify("~g~StorySync:~s~ Stage: " + label);
                }
            }
            catch (Exception ex)
            {
                LogOnce("stagelabel", "ParallelMission: UpdateStageLabel failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Car choice polling (armenian1)
        // ------------------------------------------------------------------

        /// <summary>
        /// Host: poll Global_98895 for a change and relay it (CarChoice).
        /// Non-host: poll the local global for a change the player made
        /// before the host's choice arrived (divergence tracking). The
        /// VALUE semantics are UNVERIFIED — the raw int is relayed
        /// verbatim. Never throws.
        /// </summary>
        private void PollCarChoice()
        {
            try
            {
                if (_profile == null || _profile.CarChoiceGlobal <= 0)
                {
                    return;
                }
                int value = 0;
                try
                {
                    value = GlobalVariable.Get(_profile.CarChoiceGlobal).Read<int>();
                }
                catch (Exception ex)
                {
                    LogOnce("choice-read", "ParallelMission: reading the car choice global failed: " + ex.Message);
                    return;
                }
                if (!_choiceGlobalKnown)
                {
                    _choiceGlobalKnown = true;
                    _choiceGlobalAtJoin = value;
                    Log("ParallelMission: car choice global at join: " + value + " (Global_" + _profile.CarChoiceGlobal + ").");
                    return;
                }
                if (value == _choiceGlobalAtJoin)
                {
                    return; // unchanged
                }
                if (_amHost)
                {
                    if (!_carChoiceSent)
                    {
                        SendCarChoice(value);
                    }
                    return;
                }
                // Non-host: the player chose locally before the host's
                // relay arrived — record it for the divergence check.
                if (!_localChoiceMade && !_carChoiceApplied)
                {
                    _localChoiceMade = true;
                    _localChoiceValue = value;
                    Log("ParallelMission: local car choice made before the host's relay (value "
                        + value + ") — divergence will be reported if the host chose differently.");
                }
            }
            catch (Exception ex)
            {
                LogOnce("choice", "ParallelMission: PollCarChoice failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Pass/fail polling
        // ------------------------------------------------------------------

        /// <summary>
        /// Polls the mission flag every tick: while active, tracks the
        /// Global_93213 slot (story) and the fail-flow global (both
        /// classes). On the flag's false edge, infers the outcome from
        /// the mission's own globals and sends MissionEnded once (best
        /// inference; PassedUnknown after a 5 s retry window). Never
        /// throws.
        /// </summary>
        private void PollMissionOutcome()
        {
            try
            {
                bool active = false;
                try
                {
                    active = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("ismissonactive", "ParallelMission: Game.IsMissionActive failed: " + ex.Message);
                    return;
                }

                if (active)
                {
                    if (!_wasMissionActiveLocal)
                    {
                        _wasMissionActiveLocal = true;
                        _outcomeSent = false;
                        _outcomePending = false;
                        _failSent = false;
                        _activeSlot = -1;
                    }
                    TrackActiveSlot();
                    PollFailFlow();
                    return;
                }

                // Flag false.
                if (_wasMissionActiveLocal)
                {
                    _wasMissionActiveLocal = false;
                    if (!_outcomeSent && !_outcomePending)
                    {
                        _outcomePending = true;
                        _outcomeDeadlineGameTime = Game.GameTime + OutcomeRetryMs;
                    }
                }
                if (_outcomePending && !_outcomeSent)
                {
                    int outcome = InferOutcome();
                    if (outcome != StorySyncEvents.PassedUnknown)
                    {
                        SendMissionEnded(outcome);
                        return;
                    }
                    if (ElapsedMs(Game.GameTime, _outcomeDeadlineGameTime) >= 0)
                    {
                        // Retry window over (or GameTime wrapped): send
                        // the best inference, which is "unknown".
                        Log("ParallelMission: pass/fail globals inconclusive after the retry window — sending PassedUnknown (best-effort).");
                        SendMissionEnded(StorySyncEvents.PassedUnknown);
                    }
                }
            }
            catch (Exception ex)
            {
                LogOnce("outcome", "ParallelMission: PollMissionOutcome failed: " + ex.Message);
            }
        }

        /// <summary>
        /// While the mission runs, record the Global_93213 slot with
        /// bit 2 set (story missions only). The pass/fail bits are read
        /// from that slot after the flag clears. Never throws.
        /// </summary>
        private void TrackActiveSlot()
        {
            try
            {
                if (_profile == null || !IsStoryProfile(_profile))
                {
                    return;
                }
                for (int slot = 0; slot < 7; slot++)
                {
                    int f1 = ReadSlotField(slot, 1);
                    if (f1 < 0)
                    {
                        continue; // read failed; try the next slot
                    }
                    if ((f1 & 4) != 0) // bit 2 = mission active
                    {
                        _activeSlot = slot;
                        return;
                    }
                }
            }
            catch (Exception)
            {
                // Best effort; InferOutcome scans all slots as a fallback.
            }
        }

        /// <summary>
        /// Fail-flow poll (both classes): Global_102486 9/10 while the
        /// mission runs means a fail was observed — send MissionFailed
        /// once per mission period. Ignores values for 5 s after WE
        /// wrote the global (checkpoint restart) and after a send.
        /// Never throws.
        /// </summary>
        private void PollFailFlow()
        {
            try
            {
                if (_failSent)
                {
                    return;
                }
                int flow = -1;
                try
                {
                    flow = GlobalVariable.Get(102486).Read<int>();
                }
                catch (Exception ex)
                {
                    LogOnce("flow-read", "ParallelMission: reading Global_102486 failed: " + ex.Message);
                    return;
                }
                if (flow != 9 && flow != 10)
                {
                    return;
                }
                if (_flowSetGameTime != 0
                    && ElapsedMs(Game.GameTime, _flowSetGameTime) < FlowWriteGraceMs)
                {
                    return; // our own checkpoint-restart write, not a fail
                }
                // failCode -1 = unknown: the armenian1 fail codes (22) are
                // script locals, unobservable from a mod.
                SendMissionFailed(-1, _localCheckpointIndex);
            }
            catch (Exception ex)
            {
                LogOnce("failflow", "ParallelMission: PollFailFlow failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Outcome inference from the mission's own globals (research
        /// §4.3, ranked signals):
        ///   Story: Global_93213[slot].f_1 bit 4 = passed, bit 5 = failed
        ///     (slot = the one with bit 2 set while the mission ran;
        ///     falls back to scanning all 7 slots).
        ///   S&amp;F: Global_114050[index].f_6 = 1 -> failed (fail marker);
        ///     else Global_80586 bit 1 set -> passed. The packed-stat
        ///     bool cannot be read (no STAT_GET_PACKED_BOOL in SHVDN3
        ///     .188), so the S&amp;F inference is best-effort: bit 1 is
        ///     sticky across missions, so a pass is only inferred when
        ///     the mission just ended AND f_6 is clear AND bit 1 is set.
        /// Returns PassedPassed / PassedFailed / PassedUnknown.
        /// Never throws.
        /// </summary>
        private int InferOutcome()
        {
            try
            {
                if (_profile == null)
                {
                    return StorySyncEvents.PassedUnknown;
                }
                if (IsStoryProfile(_profile))
                {
                    // Preferred slot first, then a full scan.
                    if (_activeSlot >= 0)
                    {
                        int f1 = ReadSlotField(_activeSlot, 1);
                        if (f1 >= 0)
                        {
                            if ((f1 & 16) != 0)
                            {
                                return StorySyncEvents.PassedPassed;
                            }
                            if ((f1 & 32) != 0)
                            {
                                return StorySyncEvents.PassedFailed;
                            }
                        }
                    }
                    for (int slot = 0; slot < 7; slot++)
                    {
                        int f1 = ReadSlotField(slot, 1);
                        if (f1 < 0)
                        {
                            continue;
                        }
                        if ((f1 & 16) != 0)
                        {
                            return StorySyncEvents.PassedPassed;
                        }
                    }
                    for (int slot = 0; slot < 7; slot++)
                    {
                        int f1 = ReadSlotField(slot, 1);
                        if (f1 < 0)
                        {
                            continue;
                        }
                        if ((f1 & 32) != 0)
                        {
                            return StorySyncEvents.PassedFailed;
                        }
                    }
                    return StorySyncEvents.PassedUnknown;
                }

                // S&F: f_6 is the fail marker — NEVER a pass signal.
                int f6 = ReadSfField(_profile.SfTableIndex, 6);
                if (f6 == 1)
                {
                    return StorySyncEvents.PassedFailed;
                }
                bool bit1 = false;
                try
                {
                    bit1 = GlobalVariable.Get(80586).IsBitSet(1);
                }
                catch (Exception ex)
                {
                    LogOnce("bit1-read", "ParallelMission: reading Global_80586 bit 1 failed: " + ex.Message);
                    return StorySyncEvents.PassedUnknown;
                }
                if (f6 == 0 && bit1)
                {
                    return StorySyncEvents.PassedPassed;
                }
                return StorySyncEvents.PassedUnknown;
            }
            catch (Exception ex)
            {
                LogOnce("infer", "ParallelMission: InferOutcome failed: " + ex.Message);
                return StorySyncEvents.PassedUnknown;
            }
        }

        // ------------------------------------------------------------------
        // Global reads (SHVDN GlobalVariable API — verified by reflection
        // against the bundled 3.7.0.188 assembly, 2026-12-03:
        // Get(int), Read<T>(), Write<T>(), SetBit/ClearBit/IsBitSet,
        // GetStructField(int), GetArrayItem(int, int)).
        //   - Global_93213: 7 slots x 5 fields (D-armenian1 §4).
        //   - Global_114050: 63 entries x 10 fields (true-server
        //     GlobalStore.cs — the stride is modelled there, not
        //     script-verified; NEEDS-WINDOWS-TEST).
        // A failed read returns -1 (never throws).
        // ------------------------------------------------------------------

        private static int ReadSlotField(int slot, int field)
        {
            try
            {
                return GlobalVariable.Get(93213).GetArrayItem(slot, 5)
                    .GetStructField(field).Read<int>();
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static int ReadSfField(int index, int field)
        {
            try
            {
                if (index < 0)
                {
                    return -1;
                }
                return GlobalVariable.Get(114050).GetArrayItem(index, 10)
                    .GetStructField(field).Read<int>();
            }
            catch (Exception)
            {
                return -1;
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private static string FirstProtagonist(string protagonistString)
        {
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

        private string Username()
        {
            try
            {
                return _usernameProvider != null ? _usernameProvider() : "";
            }
            catch (Exception)
            {
                return "";
            }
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
                LogOnce("localid", "ParallelMission: could not read LocalPlayerID: " + ex.Message);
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
                LogOnce("notify", "ParallelMission: notification failed: " + ex.Message);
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
