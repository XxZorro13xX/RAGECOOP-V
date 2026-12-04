// StorySync — SaveGuard (RDR2-coop pattern, reimplemented from scratch).
//
// What it is: a file-level save backup for the PARALLEL-instances model,
// ported from the *idea* of RDR2-coop's SaveGuard (src/Net/SaveGuard.cs,
// 0.9.0-beta.9 — GPL-3.0, patterns only, NO code copied). In RDR2-coop the
// guest's save is protected while playing in the host's story: on join every
// save file is copied to a backup folder, and nothing is ever deleted. The
// GTA V version does the same, adapted to parallel instances:
//
//   - The HOST's save is canonical: the host plays their own mission and
//     their save SHOULD advance (pass/fail/progress). The host does NOT
//     back up here.
//   - The NON-HOST's save is protected: before their local instance starts,
//     their own save files are copied to a timestamped backup folder. If
//     the parallel mission writes anything unexpected into their save
//     (autosave during a shared mission, a pass landing in the wrong save),
//     the pre-mission save is recoverable.
//
// HOOK (one-directional coupling — SaveGuard knows nothing about parallel
// internals; the parallel client drives it):
//   ParallelMissionClient.TryBackupSaveOnConnect(), on the SCRIPT thread,
//   on every tick while on a server (MissionSyncClient drives it): the
//   backup runs once per session, on a non-host, as soon as the session
//   host is known and no mission is active — BEFORE the local instance
//   starts, and before the player can reach any mission trigger.
//   v4.1: the backup used to run on the parallel join (BackupOnJoin in
//   EnterParallelMode) — by then the local mission was often already
//   active (the walk-up trigger fires before the host's relay arrives)
//   and BackupOnJoin refuses mid-mission, so the join-time call
//   protected nothing. The refusal itself is unchanged: a backup is
//   never taken mid-mission, and a refused connect-time attempt retries
//   after the mission ends. If the flag is already true the backup is
//   skipped with a log line (a late backup would copy a mid-mission save,
//   which is exactly what we are protecting against).
//
// RESTORE: there is NO client-side chat-command API in RAGECOOP to hang a
// restore command on — verified in RageCoop.Client/Scripting/API.cs
// (2026-12-03): API exposes SendChatMessage / LocalChatMessage /
// IsChatFocused only; no RegisterChatCommand / OnChatMessage exists
// anywhere in RageCoop.Client. So there is NO "/saveguard restore" command,
// and this file does not pretend one exists. Restore is:
//   (a) TryRestoreLatest() — a public method the parallel client can call
//       from a future UI hook (menu/key), and
//   (b) manual steps (exact paths) via GetManualRestoreSteps(), logged +
//       notified on demand.
// TryRestoreLatest() refuses while a mission is active and NEVER deletes a
// backup: restoring copies the backup back over the live save files; the
// backup folder stays on disk afterwards.
//
// NEVER deletes a backup. NEVER touches a save while a mission is active.
// Missing profile/save folders are logged and skipped (the game may store
// saves elsewhere — e.g. a non-default Documents location); the mission
// proceeds, unprotected, rather than failing.
//
// Save files: SGTA50000–SGTA50015 (slot saves) in
//   %USERPROFILE%\Documents\Rockstar Games\GTA V\Profiles\<profile-id>\
// Backups go to:
//   ...\Profiles\<profile-id>\StorySyncBackup\<yyyy-MM-dd_HH-mm-ss>\
// plus a backup-info.txt in each backup folder recording when/why it was
// taken. Multiple profiles are each backed up (a player can have several
// profile ids); each gets its own timestamped folder.
//
// C# 7.3, net48 (matches StorySync.Client). Nothing in this file throws
// out of a public method. All file work is plain BCL; the only GTA touches
// are Game.IsMissionActive (restore guard) and GTA.UI.Notification.Show
// (script thread only — callers must call these methods on the script
// thread, exactly like SharedMissionClient.Handle*).

using GTA;
using System;
using System.Collections.Generic;
using System.IO;

namespace StorySync.Client
{
    public sealed class SaveGuard
    {
        // Folder names (GTA V PC layout, Rockstar Games Launcher / Steam).
        public const string ProfilesFolderName = "Profiles";
        public const string BackupFolderName = "StorySyncBackup";
        public const string SaveFilePattern = "SGTA*";

        // Timestamp format for backup folders (also sorts chronologically).
        public const string BackupStampFormat = "yyyy-MM-dd_HH-mm-ss";

        private readonly Action<string> _log;
        private readonly HashSet<string> _loggedOnce = new HashSet<string>();

        // Last backup this session (per profile id -> backup folder), for
        // the restore path and the manual-steps text.
        private readonly Dictionary<string, string> _lastBackupByProfile =
            new Dictionary<string, string>();

        public SaveGuard(Action<string> log)
        {
            _log = log ?? delegate { };
        }

        // ------------------------------------------------------------------
        // Backup
        // ------------------------------------------------------------------

        /// <summary>
        /// Back up every profile's SGTA* save files to a timestamped
        /// StorySyncBackup folder. Call on the SCRIPT thread, BEFORE the
        /// local parallel instance starts (see header). Refuses — logs and
        /// returns false — when a mission is already active, when the
        /// Profiles folder is missing, or when nothing was copied.
        /// Never throws.
        /// </summary>
        public bool BackupOnJoin()
        {
            try
            {
                bool missionActive;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("flag-read", "SaveGuard: Game.IsMissionActive read failed: " + ex.Message);
                    return false;
                }
                if (missionActive)
                {
                    _log("SaveGuard: mission already active — backup SKIPPED. "
                        + "BackupOnJoin must be called before the local mission starts.");
                    Notify("~y~SaveGuard:~s~ Mission already active — save NOT backed up. "
                        + "Back up manually before the next parallel mission.");
                    return false;
                }

                string profilesRoot = FindProfilesRoot();
                if (profilesRoot == null || !Directory.Exists(profilesRoot))
                {
                    _log("SaveGuard: Profiles folder not found under Documents\\Rockstar Games\\GTA V "
                        + "(looked at: " + (profilesRoot ?? "(null)") + "). "
                        + "Saves may live elsewhere — backup skipped, mission proceeds unprotected.");
                    return false;
                }

                string stamp = DateTime.Now.ToString(BackupStampFormat);
                bool anyCopied = false;
                string[] profileDirs;
                try
                {
                    profileDirs = Directory.GetDirectories(profilesRoot);
                }
                catch (Exception ex)
                {
                    _log("SaveGuard: could not list profile folders: " + ex.Message);
                    return false;
                }
                foreach (string profileDir in profileDirs)
                {
                    try
                    {
                        if (BackupOneProfile(profileDir, stamp))
                        {
                            anyCopied = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        // One bad profile must not stop the others.
                        _log("SaveGuard: backup failed for profile " + profileDir + ": " + ex.Message);
                    }
                }

                if (!anyCopied)
                {
                    _log("SaveGuard: no save files found in any profile — nothing backed up.");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("backup", "SaveGuard: BackupOnJoin failed: " + ex.Message);
                return false;
            }
        }

        // Copy one profile's SGTA* files into its timestamped backup
        // folder. Returns true when at least one file was copied.
        private bool BackupOneProfile(string profileDir, string stamp)
        {
            string profileId = Path.GetFileName(profileDir);
            string[] saveFiles;
            try
            {
                saveFiles = Directory.GetFiles(profileDir, SaveFilePattern);
            }
            catch (Exception ex)
            {
                _log("SaveGuard: could not list saves in " + profileDir + ": " + ex.Message);
                return false;
            }
            if (saveFiles == null || saveFiles.Length == 0)
            {
                _log("SaveGuard: no " + SaveFilePattern + " files in profile " + profileId + " — skipped.");
                return false;
            }

            string backupDir = GetBackupFolder(profileDir, stamp);
            try
            {
                Directory.CreateDirectory(backupDir);
            }
            catch (Exception ex)
            {
                _log("SaveGuard: could not create backup folder " + backupDir + ": " + ex.Message);
                return false;
            }

            int copied = 0;
            foreach (string saveFile in saveFiles)
            {
                try
                {
                    File.Copy(saveFile, Path.Combine(backupDir, Path.GetFileName(saveFile)), true);
                    copied++;
                }
                catch (Exception ex)
                {
                    _log("SaveGuard: could not copy " + saveFile + ": " + ex.Message);
                }
            }
            if (copied == 0)
            {
                return false;
            }

            try
            {
                File.WriteAllText(Path.Combine(backupDir, "backup-info.txt"),
                    "StorySync SaveGuard backup\r\n"
                    + "Profile: " + profileId + "\r\n"
                    + "Taken: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n"
                    + "Files: " + copied + " (" + SaveFilePattern + ")\r\n"
                    + "Reason: pre-parallel-mission backup. Restore by copying these files back\r\n"
                    + "into " + profileDir + " while NOT in a mission. Backups are never deleted by StorySync.\r\n");
            }
            catch (Exception ex)
            {
                // The copies matter; the info file is a nicety.
                _log("SaveGuard: could not write backup-info.txt in " + backupDir + ": " + ex.Message);
            }

            _lastBackupByProfile[profileId] = backupDir;
            _log("SaveGuard: backed up " + copied + " save file(s) for profile " + profileId
                + " to " + backupDir);
            Notify("~g~SaveGuard:~s~ Save backed up to StorySyncBackup\\" + stamp);
            return true;
        }

        // ------------------------------------------------------------------
        // Restore
        // ------------------------------------------------------------------

        /// <summary>
        /// Copy the LATEST backup for each profile back over the live save
        /// files. Call on the SCRIPT thread, only when NOT in a mission
        /// (refuses otherwise — a mid-mission restore would corrupt the
        /// running mission's save). The backup folder is NEVER deleted.
        /// No chat command exists for this (see header); wire it to a
        /// future menu/key hook, or follow GetManualRestoreSteps().
        /// Never throws.
        /// </summary>
        public bool TryRestoreLatest()
        {
            try
            {
                bool missionActive;
                try
                {
                    missionActive = Game.IsMissionActive;
                }
                catch (Exception ex)
                {
                    LogOnce("flag-read", "SaveGuard: Game.IsMissionActive read failed: " + ex.Message);
                    return false;
                }
                if (missionActive)
                {
                    _log("SaveGuard: restore REFUSED while a mission is active. "
                        + "Fail/leave the mission first, then restore.");
                    Notify("~y~SaveGuard:~s~ Cannot restore during a mission. "
                        + "Leave the mission first.");
                    return false;
                }

                string profilesRoot = FindProfilesRoot();
                if (profilesRoot == null || !Directory.Exists(profilesRoot))
                {
                    _log("SaveGuard: Profiles folder not found — nothing to restore.");
                    return false;
                }

                bool anyRestored = false;
                string[] profileDirs;
                try
                {
                    profileDirs = Directory.GetDirectories(profilesRoot);
                }
                catch (Exception ex)
                {
                    _log("SaveGuard: could not list profile folders: " + ex.Message);
                    return false;
                }
                foreach (string profileDir in profileDirs)
                {
                    try
                    {
                        if (RestoreOneProfile(profileDir))
                        {
                            anyRestored = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        _log("SaveGuard: restore failed for profile " + profileDir + ": " + ex.Message);
                    }
                }
                if (!anyRestored)
                {
                    _log("SaveGuard: no backup found to restore.");
                    Notify("~y~SaveGuard:~s~ No StorySync backup found to restore.");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                LogOnce("restore", "SaveGuard: TryRestoreLatest failed: " + ex.Message);
                return false;
            }
        }

        // Copy the latest backup folder's files back over one profile's
        // live saves. The backup folder itself is left untouched.
        private bool RestoreOneProfile(string profileDir)
        {
            string profileId = Path.GetFileName(profileDir);
            string latest = FindLatestBackup(profileDir);
            if (latest == null)
            {
                _log("SaveGuard: no backup folder for profile " + profileId + " — skipped.");
                return false;
            }
            string[] backupFiles;
            try
            {
                backupFiles = Directory.GetFiles(latest, SaveFilePattern);
            }
            catch (Exception ex)
            {
                _log("SaveGuard: could not list backup files in " + latest + ": " + ex.Message);
                return false;
            }
            if (backupFiles == null || backupFiles.Length == 0)
            {
                _log("SaveGuard: backup folder " + latest + " has no save files — skipped.");
                return false;
            }
            int copied = 0;
            foreach (string backupFile in backupFiles)
            {
                try
                {
                    File.Copy(backupFile, Path.Combine(profileDir, Path.GetFileName(backupFile)), true);
                    copied++;
                }
                catch (Exception ex)
                {
                    _log("SaveGuard: could not restore " + backupFile + ": " + ex.Message);
                }
            }
            if (copied == 0)
            {
                return false;
            }
            _log("SaveGuard: restored " + copied + " save file(s) for profile " + profileId
                + " from " + latest + " (backup kept).");
            Notify("~g~SaveGuard:~s~ Save restored from StorySyncBackup ("
                + copied + " file(s)). Restart the game to load it.");
            return true;
        }

        /// <summary>
        /// Manual restore steps (exact paths) for the player, since no
        /// in-game restore command exists. Logged + notified by
        /// ShowManualRestoreSteps(); the string is also returned so a
        /// future UI hook can display it.
        /// Never throws.
        /// </summary>
        public string GetManualRestoreSteps()
        {
            try
            {
                string profilesRoot = FindProfilesRoot()
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "Rockstar Games", "GTA V", "Profiles");
                string latest = null;
                try
                {
                    if (Directory.Exists(profilesRoot))
                    {
                        foreach (string profileDir in Directory.GetDirectories(profilesRoot))
                        {
                            string candidate = FindLatestBackup(profileDir);
                            if (candidate != null
                                && (latest == null || string.CompareOrdinal(candidate, latest) > 0))
                            {
                                latest = candidate;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Fall through with latest == null.
                }
                string backupPath = latest ?? Path.Combine(profilesRoot, "<profile-id>",
                    BackupFolderName, "<yyyy-MM-dd_HH-mm-ss>");
                return "StorySync SaveGuard — manual restore (NOT in a mission):\r\n"
                    + "1. Close GTA V (or at least leave the mission).\r\n"
                    + "2. Open: " + backupPath + "\r\n"
                    + "3. Copy the SGTA* files from that folder into its parent profile folder:\r\n"
                    + "   " + profilesRoot + "\\<profile-id>\\\r\n"
                    + "   (overwrite the live SGTA* files when asked).\r\n"
                    + "4. Do NOT delete the backup folder — StorySync never deletes backups.\r\n"
                    + "5. Start GTA V and load the save.";
            }
            catch (Exception ex)
            {
                return "StorySync SaveGuard — manual restore steps unavailable: " + ex.Message;
            }
        }

        public void ShowManualRestoreSteps()
        {
            try
            {
                string steps = GetManualRestoreSteps();
                _log("SaveGuard manual restore:\r\n" + steps);
                Notify("~y~SaveGuard:~s~ No restore command exists. "
                    + "Manual restore steps are in the StorySync log — copy SGTA* files from "
                    + "StorySyncBackup back into your Profiles folder (NOT in a mission).");
            }
            catch (Exception ex)
            {
                LogOnce("manual", "SaveGuard: ShowManualRestoreSteps failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Static path helpers (public so the parallel client / a future UI
        // hook can use them without an instance; still no knowledge of
        // parallel internals).
        // ------------------------------------------------------------------

        /// <summary>
        /// %USERPROFILE%\Documents\Rockstar Games\GTA V\Profiles, or null
        /// when the Documents folder cannot be resolved. Never throws.
        /// </summary>
        public static string FindProfilesRoot()
        {
            try
            {
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(documents))
                {
                    return null;
                }
                return Path.Combine(documents, "Rockstar Games", "GTA V", ProfilesFolderName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Backup folder for one profile + timestamp stamp. Never throws.</summary>
        public static string GetBackupFolder(string profileDir, string stamp)
        {
            return Path.Combine(profileDir, BackupFolderName, stamp);
        }

        /// <summary>
        /// Latest (lexicographically greatest = newest stamp) backup folder
        /// for one profile, or null when none exists. Never throws.
        /// </summary>
        public static string FindLatestBackup(string profileDir)
        {
            try
            {
                string backupRoot = Path.Combine(profileDir, BackupFolderName);
                if (!Directory.Exists(backupRoot))
                {
                    return null;
                }
                string[] folders = Directory.GetDirectories(backupRoot);
                if (folders == null || folders.Length == 0)
                {
                    return null;
                }
                Array.Sort(folders, StringComparer.Ordinal);
                return folders[folders.Length - 1];
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Last backup folder recorded this session, per profile id (copy). Never throws.</summary>
        public Dictionary<string, string> LastBackupByProfile
        {
            get
            {
                try
                {
                    return new Dictionary<string, string>(_lastBackupByProfile);
                }
                catch (Exception)
                {
                    return new Dictionary<string, string>();
                }
            }
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        // Notifications must run on the script thread; callers guarantee
        // that (see header). A failure here must never break the backup.
        private void Notify(string message)
        {
            try
            {
                GTA.UI.Notification.Show(message);
            }
            catch (Exception ex)
            {
                LogOnce("notify", "SaveGuard: notification failed: " + ex.Message);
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
