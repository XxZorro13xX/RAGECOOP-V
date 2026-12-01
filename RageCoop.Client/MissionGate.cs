namespace RageCoop.Client
{
    /// <summary>
    /// StorySync v2 host-gate bridge (set by the StorySync client, read by EntityPool).
    ///
    /// A teammate's StorySync client sets these two flags:
    ///   MissionActive = a mission is currently locked by the session host.
    ///   IsMissionHost = this client IS the mission host.
    ///
    /// EntityPool only reads them. While MissionActive is true and this client is
    /// not the host, EntityPool never syncs mission entities and deletes them
    /// locally instead. Ambient/proximity spawning is NOT gated by these flags.
    ///
    /// HONEST LIMIT: nothing in a script mod can stop the game's own mission
    /// script from starting locally on a non-host's machine. The enforcement
    /// here is that a non-host's mission entities never sync to anyone and get
    /// cleaned up locally; a non-host's local mission will likely fail locally
    /// once its entities are deleted — that is intended.
    /// </summary>
    public static class MissionGate
    {
        public static volatile bool MissionActive;
        public static volatile bool IsMissionHost;
    }
}
