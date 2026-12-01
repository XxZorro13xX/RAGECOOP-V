// StorySync — shared event protocol (client + server).
//
// This file is compiled into BOTH assemblies (linked from each .csproj).
// It must not reference RageCoop.Client or RageCoop.Server — only
// RageCoop.Core (CustomEvents.Hash) and the .NET base library.
//
// Why hashes, not raw ints: CustomEvents.Hash("StorySync....") is an MD5
// truncated to Int32, computed independently in each process. Both sides
// hashing the same string get the same int, so client and server agree
// without sharing an assembly. Do NOT change a name string after release —
// it changes the hash and breaks compatibility with older clients.
//
// Supported arg types on the wire (see CustomEventReceivedArgs docs):
// byte, short, ushort, int, uint, long, ulong, float, bool, string,
// Vector3, Quaternion (client) + Vector2 (server). This protocol uses
// only string, int, float and Vector3.

using RageCoop.Core.Scripting;

namespace StorySync
{
    /// <summary>
    /// Wire protocol for the StorySync mission lock, v2.
    ///
    /// Session host (v2): one host per session, everyone else is a
    /// player. The FIRST player to connect becomes the session host;
    /// on host disconnect the host passes to the longest-connected
    /// remaining player (see MissionSyncServer). The mission lock is
    /// host-only: only the session host can start a mission, and the
    /// mission host IS the session host. Non-host clients never report
    /// a local mission flag (see MissionSyncClient).
    ///
    /// Mission flow:
    ///   1. The session host's Game.IsMissionActive flips false -&gt; true.
    ///      Its client sends MissionStartRequest (username, position).
    ///   2. Server: the session host becomes the mission host. It
    ///      replies MissionGranted to the host and broadcasts
    ///      MissionStarted to everyone else. A request from anyone
    ///      else gets MissionDenied (requester only) with the session
    ///      host's name/id — even when no mission is running, because
    ///      only the session host may start one.
    ///   3. When the host's flag flips true -&gt; false, its client sends
    ///      MissionEnded. Server broadcasts MissionEnded and unlocks.
    ///   4. A player who connects mid-mission gets MissionState on
    ///      OnPlayerReady so they know a lock is held. Every client
    ///      also gets HostAssigned on connect/ready so they know who
    ///      the session host is and which parking slot they hold.
    ///
    /// Cutscene flow (v2, handlers live in Server/CutsceneRelay.cs and
    /// Client/CutsceneSync.cs — this file only defines the wire names):
    ///   1. The mission host's client detects a cutscene and sends
    ///      CutsceneDetected (name, protagonist, duration, origin).
    ///   2. The server broadcasts CutsceneBroadcast to the other
    ///      players, who load/teleport into position and reply
    ///      CutsceneReady when set.
    ///   3. Once everyone is ready (or the wait times out — server
    ///      side), the server sends CutsceneGo and every client plays
    ///      the cutscene locally at the same moment.
    ///   4. Anyone skipping sends CutsceneSkipped; the server relays
    ///      it as CutsceneSkipBroadcast so the rest skip too.
    ///
    /// What this protocol does NOT carry: mission name, objectives,
    /// interior state, or save progress. Pass vs. fail is not knowable
    /// from the mission flag alone, so MissionEnded only ever means
    /// "the host's mission flag went false", with a reason string of
    /// "ended", "aborted" or "host-left". Never claim a pass.
    /// </summary>
    public static class StorySyncEvents
    {
        // ---- Client -> Server ----
        public const string MissionStartRequestName = "StorySync.MissionStartRequest";
        public const string MissionEndedName = "StorySync.MissionEnded";
        public const string CutsceneDetectedName = "StorySync.CutsceneDetected";
        public const string CutsceneReadyName = "StorySync.CutsceneReady";
        public const string CutsceneSkippedName = "StorySync.CutsceneSkipped";

        // ---- Server -> Client ----
        public const string MissionGrantedName = "StorySync.MissionGranted";
        public const string MissionDeniedName = "StorySync.MissionDenied";
        public const string MissionStartedName = "StorySync.MissionStarted";
        public const string MissionEndedBroadcastName = "StorySync.MissionEndedBroadcast";
        public const string MissionHostTransferredName = "StorySync.MissionHostTransferred";
        public const string MissionStateName = "StorySync.MissionState";
        public const string HostAssignedName = "StorySync.HostAssigned";
        public const string HostChangedName = "StorySync.HostChanged";
        public const string CutsceneBroadcastName = "StorySync.CutsceneBroadcast";
        public const string CutsceneGoName = "StorySync.CutsceneGo";
        public const string CutsceneSkipBroadcastName = "StorySync.CutsceneSkipBroadcast";

        public static readonly int MissionStartRequest = CustomEvents.Hash(MissionStartRequestName);
        public static readonly int MissionEnded = CustomEvents.Hash(MissionEndedName);
        public static readonly int CutsceneDetected = CustomEvents.Hash(CutsceneDetectedName);
        public static readonly int CutsceneReady = CustomEvents.Hash(CutsceneReadyName);
        public static readonly int CutsceneSkipped = CustomEvents.Hash(CutsceneSkippedName);
        public static readonly int MissionGranted = CustomEvents.Hash(MissionGrantedName);
        public static readonly int MissionDenied = CustomEvents.Hash(MissionDeniedName);
        public static readonly int MissionStarted = CustomEvents.Hash(MissionStartedName);
        public static readonly int MissionEndedBroadcast = CustomEvents.Hash(MissionEndedBroadcastName);
        public static readonly int MissionHostTransferred = CustomEvents.Hash(MissionHostTransferredName);
        public static readonly int MissionState = CustomEvents.Hash(MissionStateName);
        public static readonly int HostAssigned = CustomEvents.Hash(HostAssignedName);
        public static readonly int HostChanged = CustomEvents.Hash(HostChangedName);
        public static readonly int CutsceneBroadcast = CustomEvents.Hash(CutsceneBroadcastName);
        public static readonly int CutsceneGo = CustomEvents.Hash(CutsceneGoName);
        public static readonly int CutsceneSkipBroadcast = CustomEvents.Hash(CutsceneSkipBroadcastName);

        // ---- Payload layouts (arg order matters) ----
        // MissionStartRequest:  (string username, Vector3 position)
        // MissionEnded (client -> server): (string username)
        // CutsceneDetected:     (string username, string cutsceneName, string protagonist,
        //                        int totalDurationMs, float originX, float originY, float originZ)
        //   username is who detected it (the mission host). protagonist is
        //   "Franklin" / "Michael" / "Trevor" ("" if unknown). totalDurationMs
        //   is the full cutscene length, 0 if unknown. origin is where the
        //   cutscene plays, so other players can get into position.
        // CutsceneReady:        (string username, string cutsceneName)
        //   Sent by a non-host player once they are in position and ready
        //   for the server to call CutsceneGo for this cutscene.
        // CutsceneSkipped:      (string username, string cutsceneName)
        //   Sent by any player who skipped the cutscene locally.
        // MissionGranted:       (string hostUsername, int hostPlayerId)
        // MissionDenied:        (string hostUsername, int hostPlayerId)
        //   hostUsername/hostPlayerId are the SESSION host's — the only
        //   player allowed to start a mission — whether or not a mission
        //   is currently running.
        // MissionStarted:       (string hostUsername, int hostPlayerId)
        // MissionEndedBroadcast:(string hostUsername, int hostPlayerId, string reason)
        // MissionHostTransferred:(string oldHostUsername, string newHostUsername, int newHostPlayerId)
        // MissionState:         (string state, string missionHostUsername, int missionHostPlayerId,
        //                        string sessionHostUsername, int sessionHostPlayerId, int parkingSlotIndex)
        //   state is "Idle" or "Active". missionHostUsername is "" and
        //   missionHostPlayerId is 0 when Idle. sessionHostUsername /
        //   sessionHostPlayerId are the session host's ("" / 0 when there
        //   is no host yet). parkingSlotIndex is THIS client's slot: its
        //   index in the server's connect order (host = 0). Slots are
        //   never reused or renumbered within a session; a reconnecting
        //   player gets a new slot. Older (v1) payloads had only the
        //   first three args — readers must treat args 3-5 as optional.
        // HostAssigned:         (string hostUsername, int hostPlayerId, int parkingSlotIndex)
        //   Sent to a client on connect/ready: who the session host is,
        //   and THIS client's parking slot (its index in the server's
        //   connect order, host = 0).
        // HostChanged:          (string oldHostUsername, string newHostUsername,
        //                        int newHostPlayerId, int parkingSlotIndex)
        //   Broadcast (one send per client, each with that client's own
        //   parking slot) when the session host changes. newHostUsername
        //   is "" and newHostPlayerId is 0 when nobody remains, i.e.
        //   there is no host.
        // CutsceneBroadcast:    (string cutsceneName, string protagonist,
        //                        float originX, float originY, float originZ, int durationMs)
        //   Server -> the non-host players: a cutscene is about to play.
        //   Get into position at the origin, then reply CutsceneReady.
        //   durationMs is the full cutscene length, 0 if unknown.
        // CutsceneGo:           (string cutsceneName, int startDelayMs)
        //   Server -> everyone: play this cutscene now, after
        //   startDelayMs milliseconds (lets the message land on all
        //   clients first so playback lines up).
        // CutsceneSkipBroadcast:(string cutsceneName, string skippedByUsername)
        //   Server -> everyone: this player skipped the cutscene, so
        //   everyone else should skip it too.

        // ---- MissionEnded reason strings ----
        public const string ReasonEnded = "ended";       // host's mission flag went false
        public const string ReasonAborted = "aborted";   // /mission abort (host or console)
        public const string ReasonHostLeft = "host-left"; // host disconnected mid-mission

        // ---- State strings (MissionState payload) ----
        public const string StateIdle = "Idle";
        public const string StateActive = "Active";

        // ---- Defensive arg readers ----
        // Custom-event args arrive boxed in their wire types, but be liberal:
        // an int may arrive as long/short, a float as double. Never throw here.

        public static bool TryGetString(object[] args, int index, out string value)
        {
            value = "";
            if (args == null || index < 0 || index >= args.Length || args[index] == null)
            {
                return false;
            }
            if (args[index] is string)
            {
                value = (string)args[index];
                return true;
            }
            value = args[index].ToString();
            return true;
        }

        public static bool TryGetInt(object[] args, int index, out int value)
        {
            value = 0;
            if (args == null || index < 0 || index >= args.Length || args[index] == null)
            {
                return false;
            }
            object o = args[index];
            if (o is int)
            {
                value = (int)o;
                return true;
            }
            if (o is long)
            {
                value = (int)(long)o;
                return true;
            }
            if (o is short)
            {
                value = (short)o;
                return true;
            }
            if (o is ushort)
            {
                value = (ushort)o;
                return true;
            }
            if (o is byte)
            {
                value = (byte)o;
                return true;
            }
            return false;
        }

        public static bool TryGetFloat(object[] args, int index, out float value)
        {
            value = 0f;
            if (args == null || index < 0 || index >= args.Length || args[index] == null)
            {
                return false;
            }
            object o = args[index];
            if (o is float)
            {
                value = (float)o;
                return true;
            }
            if (o is double)
            {
                value = (float)(double)o;
                return true;
            }
            if (o is int)
            {
                value = (int)o;
                return true;
            }
            if (o is long)
            {
                value = (long)o;
                return true;
            }
            return false;
        }

        // ---- v3: shared missions (design §7) ----
        // Added 2026-12-01 for StorySync v3. NOTHING above this block was
        // changed: the v2 event names, hashes, and payload layouts are
        // untouched, and every v3 field is APPENDED to its payload so old
        // clients/servers keep working — readers must treat the new args
        // as optional (check e.Args.Length first, as the v2 handlers do
        // for MissionState's v2 extras). A v2 server sends the old arg
        // counts; a v3 client that receives them treats the mission as
        // "unknown identity" (missionId -1, empty strings, passed unknown)
        // and ghost-joins without a label or protagonist switch.
        //
        // Extended payload layouts (new fields appended, in order):
        // MissionStartRequest (client -> server, host only):
        //   (string username, Vector3 position,
        //    int missionId, string missionScript, string displayName,
        //    string protagonist)
        //   The host client reports the identity it detected via
        //   SharedMissionClient.IdentifyRunningMission() (GET_NUMBER_OF_
        //   THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH over the known script
        //   names). The server relays it in MissionStarted; it does NOT
        //   verify it. missionId -1 / empty script = unknown.
        // MissionStarted (server -> other clients):
        //   (string hostUsername, int hostPlayerId,
        //    int missionId, string missionScript, string displayName,
        //    string protagonist)
        // MissionEndedBroadcast (server -> everyone):
        //   (string hostUsername, int hostPlayerId, string reason,
        //    int missionId, int passedState)
        //   passedState is PassedUnknown / PassedFailed / PassedPassed
        //   below — pass/fail is INFERRED, not native-verified (design §5:
        //   no native reports "mission passed"). Until an inference is
        //   proven on Windows, the server sends PassedUnknown and the
        //   cosmetic push must not run (CompletionPush refuses anything
        //   but PassedPassed).
        // MissionState (server -> late joiner, OnPlayerReady):
        //   (string state, string missionHostUsername, int missionHostPlayerId,
        //    string sessionHostUsername, int sessionHostPlayerId, int parkingSlotIndex,
        //    int missionId, string missionScript, string displayName,
        //    string protagonist)
        //   The v3 fields are args 6-9; a v2 payload has only args 0-5.
        //
        // NOTE (follow-up, not done in this prototype): MissionSyncServer.cs
        // does not yet populate or relay the v3 fields — it still sends the
        // v2 arg counts. Wiring the server to carry mission identity +
        // outcome is a defined follow-up (see PROTOTYPE.md); the client
        // code above already reads the extended layouts defensively.
        // No new event types for ghost join/leave: ghost state is driven
        // client-side by the extended MissionStarted / MissionEnded /
        // MissionState. A future ObjectiveUpdate event is reserved but not
        // specified — there is no live objective source (design §4).

        // v3: unknown mission id (design §7). Mission ids are the
        // autosplitter ids (MissionScripts table); -1 means the mission
        // could not be identified.
        public const int MissionIdUnknown = -1;

        // v3: pass/fail states for MissionEndedBroadcast arg 4
        // (design §5.3, §7). Best-effort / nullable: unknown is the
        // default until a pass/fail inference is proven on Windows.
        public const int PassedUnknown = -1;
        public const int PassedFailed = 0;
        public const int PassedPassed = 1;
    }
}
