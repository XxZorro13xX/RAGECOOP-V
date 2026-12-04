// StorySync v4 — server-side mission director (parallel instances).
//
// Partial-class part of MissionSyncServer (the rest lives in
// Server/MissionSyncServer.cs, which registers these handlers from
// OnStart and calls the Clear*/Note* helpers from EndMissionLocked /
// OnPlayerDisconnected / OnStop). This file owns the v4 director:
//
//   StageUpdate (client -> server)
//     Stored per client (last stage/checkpoint + timestamp) and
//     relayed unchanged to the other clients, so every instance knows
//     where the others are. When the HOST reports a checkpoint, the
//     resync check runs (below).
//   MissionFailed (client -> server)
//     Relayed to the other clients so both instances fail/restart
//     together. The director does NOT force a fail itself — the
//     receiving client restarts from the checkpoint (its own game's
//     retry path, Global_102486) on seeing the relay.
//   CarChoice (client -> server)
//     Relayed to the other clients so the non-host can write the same
//     choice to its car-choice global before the choice point
//     (armenian1: Global_98895).
//   CheckpointResync (server -> one client)
//     Sent to a non-host client that is behind the host by MORE than
//     one checkpoint, and only when that client's last update is fresh
//     (within 60 s) — a stale client may have finished, crashed, or
//     left the mission, and must not be yanked. Rate-limited to one
//     resync per client per 30 s. The client terminates its script,
//     sets the game's own retry values (Global_102486 = 10 /
//     .f_2 = checkpoint), and START_NEW_SCRIPTs the mission — the
//     script resumes at the checkpoint. The director never sets a
//     client's stage directly: the stage variable is a script local.
//
// Threading: same discipline as the main file — every handler takes
// _lock, validates its args, and try/catches everything. No background
// threads are started. All state here is guarded by _lock; the
// helpers that the main file calls (ClearDirectorStateLocked,
// NoteDirectorDisconnectLocked, DirectorStatusLineLocked) assume the
// caller already holds _lock.
//
// C# 7.3 (same as the rest of the server files — no newer syntax is
// used, so this file also reads cleanly next to the net48 client).

using RageCoop.Core.Scripting;
using RageCoop.Server;
using RageCoop.Server.Scripting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StorySync.Server
{
    public partial class MissionSyncServer
    {
        // One entry per client that has reported a stage during the
        // active mission. Keyed by Client.Player.ID. The Client
        // reference is kept so CheckpointResync can be sent to that
        // exact client; entries are removed on disconnect (see
        // NoteDirectorDisconnectLocked) and cleared when the mission
        // ends, so a stale reference cannot outlive the session.
        private sealed class DirectorClientState
        {
            public Client Client;
            public string Username = "";
            public int MissionId = StorySyncEvents.MissionIdUnknown;
            public int StageIndex = -1;
            public int CheckpointIndex = -1;
            public DateTime LastUpdateUtc = DateTime.MinValue;
            public DateTime LastResyncUtc = DateTime.MinValue;
        }

        private readonly Dictionary<int, DirectorClientState> _directorClients =
            new Dictionary<int, DirectorClientState>();

        // Resync policy (FULL-INTEGRATION-RESEARCH.md §4.4): resync a
        // client only when it is behind by MORE than one checkpoint
        // (checkpoint < hostCheckpoint - 1), only on fresh reports
        // (last update within 60 s), and at most one resync per
        // client per 30 s.
        private const int DirectorStaleSeconds = 60;
        private const int DirectorResyncCooldownSeconds = 30;

        // ------------------------------------------------------------------
        // v4 handlers (registered in MissionSyncServer.OnStart)
        // ------------------------------------------------------------------

        private void OnStageUpdate(CustomEventReceivedArgs e)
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
                int missionId = StorySyncEvents.MissionIdUnknown;
                int stageIndex = -1;
                int checkpointIndex = -1;
                string blipSignature = "";
                StorySyncEvents.TryGetInt(e.Args, 1, out missionId);
                StorySyncEvents.TryGetInt(e.Args, 2, out stageIndex);
                StorySyncEvents.TryGetInt(e.Args, 3, out checkpointIndex);
                StorySyncEvents.TryGetString(e.Args, 4, out blipSignature);
                if (blipSignature == null)
                {
                    blipSignature = "";
                }

                lock (_lock)
                {
                    if (_state != MissionState.Active)
                    {
                        // Stale update (e.g. after an abort already
                        // cleared the lock): ignore, do not store.
                        return;
                    }

                    int id = PlayerIdOf(e.Client);
                    DirectorClientState state;
                    if (!_directorClients.TryGetValue(id, out state) || state == null)
                    {
                        state = new DirectorClientState();
                        _directorClients[id] = state;
                    }
                    state.Client = e.Client;
                    state.Username = username;
                    state.MissionId = missionId;
                    state.StageIndex = stageIndex;
                    state.CheckpointIndex = checkpointIndex;
                    state.LastUpdateUtc = DateTime.UtcNow;

                    // Relay the same payload to the other clients.
                    BroadcastExcept(e.Client, StorySyncEvents.StageUpdate,
                        username, missionId, stageIndex, checkpointIndex, blipSignature);

                    // Resync check: only the HOST's report can pull
                    // others forward, and only on a known checkpoint.
                    if (checkpointIndex >= 0 && SamePlayer(e.Client, _hostId))
                    {
                        CheckResyncLocked(missionId, checkpointIndex);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnStageUpdate failed: " + ex);
            }
        }

        private void OnMissionFailed(CustomEventReceivedArgs e)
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
                int missionId = StorySyncEvents.MissionIdUnknown;
                int failCode = -1;
                int checkpointIndex = -1;
                StorySyncEvents.TryGetInt(e.Args, 1, out missionId);
                StorySyncEvents.TryGetInt(e.Args, 2, out failCode);
                StorySyncEvents.TryGetInt(e.Args, 3, out checkpointIndex);

                lock (_lock)
                {
                    if (_state != MissionState.Active)
                    {
                        return;
                    }

                    // Relay to the other clients so both instances
                    // fail/restart together. The director does not
                    // end the mission itself: the lock stays held
                    // until the host's own MissionEnded (or abort).
                    BroadcastExcept(e.Client, StorySyncEvents.MissionFailed,
                        username, missionId, failCode, checkpointIndex);
                    Logger?.Info("StorySync: mission failed, reported by " + username
                        + " (mission " + missionId + ", fail code " + failCode
                        + ", checkpoint " + checkpointIndex + ").");
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnMissionFailed failed: " + ex);
            }
        }

        // v4.3 — progress-flag relay: the host reports a mission
        // progress CONDITION (e.g. "I am in the tow truck"); the
        // director relays it unchanged to the other clients, which
        // replicate the condition in their own game (the stage is a
        // script local and cannot be written). Relay is unconditional
        // within an active mission — no authority check beyond "the
        // sender is in this mission" (the client only sends its own
        // conditions, and a stale flag is harmless: the receiver
        // re-checks its local condition before applying).
        private void OnProgressFlag(CustomEventReceivedArgs e)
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
                int missionId = StorySyncEvents.MissionIdUnknown;
                int flagId = 0;
                int value = 0;
                StorySyncEvents.TryGetInt(e.Args, 1, out missionId);
                StorySyncEvents.TryGetInt(e.Args, 2, out flagId);
                StorySyncEvents.TryGetInt(e.Args, 3, out value);

                lock (_lock)
                {
                    if (_state != MissionState.Active)
                    {
                        return;
                    }

                    BroadcastExcept(e.Client, StorySyncEvents.ProgressFlag,
                        username, missionId, flagId, value);
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnProgressFlag failed: " + ex);
            }
        }

        private void OnCarChoice(CustomEventReceivedArgs e)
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
                int missionId = StorySyncEvents.MissionIdUnknown;
                int carChoice = 0;
                StorySyncEvents.TryGetInt(e.Args, 1, out missionId);
                StorySyncEvents.TryGetInt(e.Args, 2, out carChoice);

                lock (_lock)
                {
                    if (_state != MissionState.Active)
                    {
                        return;
                    }

                    // Relay unchanged: the non-host writes the same
                    // raw choice value to its car-choice global
                    // before the choice point.
                    BroadcastExcept(e.Client, StorySyncEvents.CarChoice,
                        username, missionId, carChoice);
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: OnCarChoice failed: " + ex);
            }
        }

        // ------------------------------------------------------------------
        // Resync + director-state helpers (callers hold _lock)
        // ------------------------------------------------------------------

        // Host is at checkpoint hostCheckpoint: any non-host client whose
        // last reported checkpoint is behind by more than one checkpoint
        // (checkpoint < hostCheckpoint - 1) and whose last update is
        // fresh (within 60 s) gets ONE CheckpointResync, rate-limited
        // to one per client per 30 s. Callers must hold _lock.
        private void CheckResyncLocked(int missionId, int hostCheckpoint)
        {
            try
            {
                DateTime now = DateTime.UtcNow;
                foreach (DirectorClientState state in _directorClients.Values.ToList())
                {
                    if (state == null || state.Client == null)
                    {
                        continue;
                    }
                    if (SamePlayer(state.Client, _hostId))
                    {
                        continue; // never resync the host to itself
                    }
                    if (state.CheckpointIndex < 0)
                    {
                        continue; // unknown checkpoint — cannot judge behind
                    }
                    if (state.CheckpointIndex >= hostCheckpoint - 1)
                    {
                        continue; // at most one checkpoint behind — catch up by playing
                    }
                    if ((now - state.LastUpdateUtc).TotalSeconds > DirectorStaleSeconds)
                    {
                        continue; // stale report — may have finished / left
                    }
                    if (state.LastResyncUtc != DateTime.MinValue
                        && (now - state.LastResyncUtc).TotalSeconds < DirectorResyncCooldownSeconds)
                    {
                        continue; // rate limit: one resync per client per 30 s
                    }

                    state.LastResyncUtc = now;
                    SendTo(state.Client, StorySyncEvents.CheckpointResync,
                        state.Username, missionId, hostCheckpoint);
                    Logger?.Info("StorySync: director resync sent to " + state.Username
                        + " (mission " + missionId + ", checkpoint " + hostCheckpoint
                        + "; client was at checkpoint " + state.CheckpointIndex + ").");
                }
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: director resync check failed: " + ex);
            }
        }

        // Drop all director state (mission ended / server stopping).
        // Callers must hold _lock.
        private void ClearDirectorStateLocked()
        {
            _directorClients.Clear();
        }

        // Drop one client's director entry on disconnect, so a stale
        // Client reference is never kept past the session.
        // Callers must hold _lock.
        private void NoteDirectorDisconnectLocked(int playerId)
        {
            if (playerId != 0)
            {
                _directorClients.Remove(playerId);
            }
        }

        // One short line for /mission status when a mission is active:
        // parallel capability, then each reporting client's last known
        // stage/checkpoint. Callers must hold _lock.
        private string DirectorStatusLineLocked()
        {
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.Append(" Parallel: ");
                sb.Append(_parallelCapable ? "yes" : "no");
                sb.Append(". Director:");
                if (_directorClients.Count == 0)
                {
                    sb.Append(" no stage reports yet.");
                }
                else
                {
                    foreach (DirectorClientState state in _directorClients.Values)
                    {
                        if (state == null)
                        {
                            continue;
                        }
                        sb.Append(" ");
                        sb.Append(state.Username);
                        sb.Append(" stage ");
                        sb.Append(state.StageIndex);
                        sb.Append("/cp ");
                        sb.Append(state.CheckpointIndex);
                        sb.Append(";");
                    }
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                Logger?.Error("StorySync: director status failed: " + ex);
                return "";
            }
        }
    }
}
