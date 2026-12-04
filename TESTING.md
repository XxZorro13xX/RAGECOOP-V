# Testing — RAGECOOP-V + StorySync (Legacy)

Playtest checklist for the fork. Written from the setup as actually
verified on 2026-11-21 — if anything below doesn't match your machine,
fix the setup first, then test.

## 0. Pull first

Your local clone is behind `main`. Before building anything locally:

```
git pull
```

Fork head is `3385fdd` (Dec 3, 2026) — StorySync v4.2: four fixes
from the Dec 3 tonya1 test 2 — the rig crashed at 20:14:19, the exact
tick the intro cutscene ended (last rig log line is the join
teleport), and its car vanished from the street slot at spawn. (1)
Adopt-before-request: if the profile's script is already running
locally when the host relay arrives, adopt that instance instead of
calling `REQUEST_SCRIPT` on it (three signals: the rogue guard's
record, the thread-count native, the mission flag). (2) The join
teleport waits 1.5 s after a cutscene ends before landing, so the
mission script finishes its post-cutscene setup first. (3) When the
local instance is already running, the join teleport is skipped
entirely (the player is already in the mission). (4) Parked car: the
car is marked a mission entity right after parking (stops the game's
ambient despawn at spawn) and its handle is registered as protected
in `MissionGateV3`, so the gate / EntityPool / WorldThread never
shadow or delete the player's own car; plus a fast first re-check
(~5 s after parking, then ~30 s) that respawns it at its slot if it
is gone. Windows gate for this batch: D-16–D-18 in
`StorySync/PARALLEL-MODE.md` §5, run before D-9 — D-16 (non-host
triggers first, host joins: rig must NOT crash, mission must
continue, no black screen, teleport skipped), D-17 (adopt path: the
rig's log must contain "already running locally — joining that
instance" and must NOT contain "requesting local instance" for
tonya1 after the join), D-18 (parked car still at its street slot a
few seconds after the rig spawns in, before any mission, and again
after the tonya1 intro; also check `DisableTraffic` in the rig's
`RageCoop.Client.Settings.xml`).

**StorySync v4.3 (staged as fork-push21, not yet pushed — NIGHTLY):**
seven items from the Dec 3 tonya1 test 3 runs plus Cole's direction
(Dec 3 ~21:26 CST) that the stuck-cutscene watchdog is a safety net
ONLY — the seamless start must be locked down before this build
launches. Run 1 (rig-first, v4.2): NO crash, mission played ~4.5 min
to the impound, both ended passedState 0 — a QUIT artifact (Cole
shut both rigs off mid-mission at the tow-truck stage), NOT a
genuine fail; the pass/fail inference is UNCHANGED. Run 2
(host-first, v4.2): the rig's `tonya_mcs_1` froze at
`cutsceneTimeMs=0` for 119 s and the screen stayed black — a
game-level cutscene-system stall (the broadcast is notify-only and
the join is 15 s later, so neither caused it; the mission script
itself advanced past the cutscene — the impound blip appeared at
21:16:23), but the StorySync bug was that the join WAITED on the
stuck cutscene (the adopt check had no cutscene signal and sat
after the cutscene wait, so the join wedged for the full 120 s and
the fade-in never ran). (1) Seamless start, model (b) — both
trigger locally: the adopt gains a cutscene signal (a cutscene
active near the profile's trigger = the local instance is
running), the adopt check runs BEFORE the cutscene wait, and the
join never fades out over a cutscene. (2) Broadcast race closed:
in parallel mode `HandleBroadcast` never auto-plays and never
calls `AbandonCurrent` (log + notify only). (3) Stuck-cutscene
watchdog — safety net only: a cutscene whose time has not advanced
for 10 s is stopped and the screen faded back in. (4) Tonya
flicker: the gate does not shadow mission peds during the
interaction / trigger phase (before the mission flag flips). (5)
Parked cars at the curb: curb offset 2.5 m → 4.5 m and the lateral
direction is now toward the house, not a fixed "right". (6) Do NOT
move the host's car: the parking pass skips the host (slot 0) —
only non-host cars are parked; the host's car stays in the
driveway. Despawn note: the mission-entity flag is NOT a
guarantee (run 2: the host's car despawned at ~65 s despite the
flag; the re-check / respawn net saved it). (7) Duplicate tow
truck: a remote offset-model vehicle gets no visible entity (the
rig sees only his own tow truck at the impound). (8)
Progress-flag relay: the host's "wait for Tonya" condition is
relayed and the non-host replicates it (warps its player / Tonya
into its local tow truck, attaches the nearest mission car) —
condition-replication, not a flag write (the stage is a script
local). Windows gate for this batch: D-19–D-26 in
`StorySync/PARALLEL-MODE.md` §5, run before D-9 — D-19
(host-first seamless start, the run-2 order), D-20 (rig-first,
regression), D-21 (watchdog, opportunistic), D-22 (Tonya
flicker), D-23 (cars at the curb + host car not moved), D-24
(one tow truck), D-25 (progress-flag relay), D-26 (host-car
despawn note). **v4.3 is a NIGHTLY** — it needs the two workflow
drafts committed via GitHub Desktop before the push, or it lands
on Legacy a third time.

## 1. Prerequisites (verified)

| Item | Verified version / value |
|---|---|
| Game | Legacy `VER_1_0_3889_0` (check `GTA5.exe` → Properties → Details) |
| ScriptHookV | v3889.0 / 1158.13 (15 Jul 2026) — must match the game build |
| ScriptHookVDotNet | **3.7.0-nightly .188 — the version that works on the test rig.** The .206 loader crashes at startup (log ends at launching `main()` for `ScriptHookVDotNet-Loader.asi`, Scripts empty, Nov 28). Stable 3.6.0 breaks on game 3258+ |
| LemonUI SHVDN3 | 2.2.0.0 |
| .NET Framework | 4.8 Developer Pack installed (client is net48) |
| .NET SDK | 10.0.404 (server is net10.0 since `3b7cc76`; the .NET 6 runtime is end-of-support and missing from the Actions runner) |
| `ScriptHookVDotNet.ini` | `ScriptTimeoutThreshold=15000` — the .188 zip's stock `.ini` has 5000, set it back after a manual .188 swap |

**Double-loader trap (bit us on 2026-11-21):** `ScriptHookVDotNet.asi`
(old name) and `ScriptHookVDotNet-Loader.asi` (new name) must not both
be in the GTA folder. Having both loads SHVDN twice and every
RAGECOOP script fails with `NullReferenceException` at
`GTA.Script..ctor()` line 41, plus garbled console text. Which one to
keep depends on the version: **.188 keeps `ScriptHookVDotNet.asi`
(delete any `ScriptHookVDotNet-Loader.asi`)**; .206 keeps the Loader
one (delete the old `.asi`). The installer pins SHVDN to the .188
nightly (the .206 loader crashes on the test rig) and deletes any
leftover .206 `ScriptHookVDotNet-Loader.asi` and
`ScriptHookVDotNet.dll` — mixing .206 core with .188 is forbidden
by SHVDN's FAQ.

## 2. Build to test — use the release zip, don't build locally

Download from the fork's **Legacy builds** release
(`https://github.com/XxZorro13xX/RAGECOOP-V/releases`):

```
Legacy_RageCOOP-V-StorySync-main-20261121-233552.zip  (8.7 MB)
```

It contains the client installer, the server, and both StorySync DLLs
already in the right resource folders
(`Resources/Server/StorySync/StorySync.dll`,
`Resources/Client/StorySync/StorySync.Client.dll`).
A fresh zip is published automatically on every push to `main`.

Install order (one-click, since installer commit `19ec6b1`):
extract the release zip anywhere except the GTA folder, run
`RageCoop.Client.Installer.exe` from the `Installer` folder, pick
`GTA5.exe` when asked. The installer now fetches anything missing or
too old itself — ScriptHookV matching your game build, the latest
SHVDN nightly, LemonUI 2.2 (embedded), .NET Framework 4.8 — removes
the old `ScriptHookVDotNet.asi` if both loaders are present, and sets
`ScriptTimeoutThreshold=15000`. It still deletes old `RageCoop.*`
files itself and keeps `RageCoop.Client.Settings.xml`. Before any of
that, the installer runs a **clean**: it silently deletes only known
mod files and folders (ScriptHookV, the ASI loader, ScriptHookVDotNet,
trainers, any `*.asi`, the `Scripts` / `mods` / `plugins` folders) so a
previous broken install can't survive into this one. Anything it
doesn't recognize is left alone, so it can never delete a default file
or break the game — and it never asks you to verify a list. Every
deletion is written to the installer log. The installer also writes
`RageCoop.Client.Installer.log` next to itself (game folder, OS and
installer version, versions found, downloads with sizes, every file
copied, every clean deletion) — send that file if an install goes
wrong. Manual
fallback (if a download fails): ScriptHookV from dev-c.com, SHVDN
nightly from
`github.com/scripthookvdotnet/scripthookvdotnet-nightly/releases`,
LemonUI 2.2, `.NET Framework 4.8` runtime. Fixed in installer commit
`88131ef` (Nov 22): the ScriptHookV download used to fail with "End of
Central Directory record could not be found" because dev-c.com redirects
hotlinked downloads to its homepage — the installer now sends the right
Referer and checks the download is a real zip before extracting.

## 3. Test A — solo smoke test (v2)

- [ ] Start the server (`RageCoop.Server.exe`). Log shows
      `StorySync server loaded: mission lock ready (v2: session host = first player to connect). Use /mission status.`
      and `StorySync: cutscene broadcast handlers registered.`
- [ ] Launch GTA V story mode, press **F9**, connect to
      `127.0.0.1:4499`.
- [ ] Welcome message appears; F9 menu opens.
- [ ] You are the session host (first to connect). Run `/host` →
      you. Run `/mission` → "no mission in progress".
- [ ] Your car is parked on the street in front of the house, not
      on top of the spawn point.
- [ ] Walk into the Franklin intro trigger. You see
      "You are the mission host." Finish or fail it; you see
      "Mission ended". `/mission` → no mission in progress.

## 4. Test B — two-player v2 (host role, mission entities, parking)

Both players on identical builds (same game build, SHV, SHVDN
**.188**, LemonUI, release zip). Do these in order. **A connects
first (A is host); B second.**

- [ ] **B1 Connect + host:** both join, both see each other in the
      world and in the player list. A sees "You are the session
      host". Both run `/host` → A. Server log shows the v2 load line.
- [ ] **B2 Parking:** after spawning at the house, A's car and B's
      car are on the street in front in different spots — not
      stacked on each other or on the host. (Switch protagonist
      and re-check: Franklin, Michael, and Trevor each park at
      their own house's street.)
- [ ] **B3 Status:** either player runs `/mission` → "no mission in
      progress".
- [ ] **B4 Host trigger:** A (Franklin) walks into the first
      mission trigger. A sees "You are the mission host." B sees
      "[A] started a mission. Don't trigger one."
- [ ] **B5 Second player joins:** B drives to A, fights / drives
      along. No duplicated mission peds or vehicles. B runs
      `/mission` → host is A. Drive away from A: ambient peds and
      vehicles still spawn around B normally — the world around B
      must NOT be empty (ambient spawning stays distributed).
- [ ] **B6 Mission fail:** fail the mission on purpose. Both see
      "Mission ended (ended). You can start a mission now."
      `/mission` → "no mission in progress", last mission shows A.
- [ ] **B7 Retry:** A restarts the mission, completes it. B sees the
      lock the whole time and never triggers a second copy.
- [ ] **B8 Denied path (v2 enforcement — watch closely):** while A
      is in a mission, B deliberately walks into a *different*
      mission trigger. B should get "Only the session host (A) can
      start a mission" — and B's local mission entities should
      vanish instead of syncing (A sees no duplicate mission peds
      or vehicles from B). Note what B's game actually did: B's
      local mission will likely fail once its entities are deleted
      — that is the enforcement working, not a bug. **Edge case:**
      if B is sitting in a mission vehicle when the lock starts,
      note whether B is ejected cleanly or stranded/killed.
- [ ] **B9 Host disconnect:** while A hosts a mission, A Alt-F4s.
      B becomes host ("You are now the session host", `/host` → B)
      and the mission transfers to B. If nobody is left, everyone
      sees "Mission ended (host-left)" and the lock clears.
- [ ] **B10 Late join:** C joins mid-mission. C immediately sees
      "[A] is already in a mission. Don't trigger one." and `/host`
      shows the right host.
- [ ] **B11 Abort:** A hosts, then runs `/mission abort`. Everyone
      sees "Mission ended (aborted)". B runs `/mission abort` while
      A hosts → "only the mission host can abort".
- [ ] **B12 Reconnect:** a player disconnects and reconnects
      mid-session. They get a new (higher) parking slot — the old
      slot is not reused. No invisible-player or duplicate-ID issues
      from StorySync (that fix lives in the Draythianna base).

## 5. Test C — host cutscene broadcast (v2, two-player)

A is host, B is a player, both on the same builds. The watcher is
now wired into the client build — no separate setup.

- [ ] **C1 Host cutscene plays for everyone:** A triggers a mission
      with a cutscene (Franklin intro). B's screen plays the same
      cutscene at the same time, starting in sync (within ~2 s of
      A's). Check the watcher log
      (`Scripts\RageCoop\StorySync-Cutscene.log`) on A's machine —
      it records the cutscene name (expected `armenian_1_mcs_1`
      for the intro, if the memory pattern resolved it), position,
      and duration. **Record the name + position + duration**: that
      fills in the origin/duration blanks in the mission→cutscene
      map (`StorySync/Shared/CutsceneMap.json`).
- [ ] **C2 Protagonist switch:** B switches to Michael (or Trevor)
      before A triggers a Franklin cutscene. B auto-switches to
      Franklin for the cutscene, then is restored to Michael after
      it ends (same position, health, model). No switch happens
      when B already matches.
- [ ] **C3 Shared skip:** during a broadcast cutscene, A skips.
      It skips for B too. Then repeat with B skipping: only B's
      playback ends (B desyncs, rejoins freeroam); A's keeps playing.
- [ ] **C4 Non-host cutscene stays local:** B triggers a cutscene
      outside a mission (or while A is not in a mission). A sees
      nothing — no broadcast, no playback on A's screen.
- [ ] **C5 Name unknown (native-only mode):** if the watcher log
      shows the cutscene name as unknown (no verified memory
      pattern yet), B should still get the "Host is in a cutscene
      (name unknown)" notification and no broken playback. The map
      fallback only fires when it finds exactly one candidate —
      note whether it resolved or not.

## 6. If the game crashes loading into story mode

The logs often don't name the cause: `ScriptHookV.log` ends right
after launching the ASIs, and the `ScriptHookVDotNet.log` on disk can
be stale — check its timestamps match the crashing run before trusting
it. Isolate in order (re-add after each step):

1. Move `Scripts\RageCoop\` out of the game folder and retry. Loads
   fine → the crash is in the RAGECOOP scripts; still crashes → it
   isn't.
2. Remove `NativeTrainer.asi` from the game folder and retry.
3. Check Windows Event Viewer → Windows Logs → Application for the
   crash entry at that time — it names the faulting module.
4. Remove `ScriptHookVDotNet-Loader.asi` (SHV only, no .NET scripts)
   and retry.
5. Rename `dinput8.dll` to `dinput8.dll.bak` (fully vanilla, no ASI
   loading) and retry. If vanilla also crashes, verify the game
   files in Steam — that's a game-install problem, not a mod one.

Known Nov 22–28 (test system): blackscreen then straight to desktop,
no Event Viewer entry, story mode worked before RAGECOOP and with
the OG mod — and steps 1–2 did NOT fix it, so the crash is not in
the RAGECOOP scripts or the trainer. Deleting
`ScriptHookVDotNet-Loader.asi` DID fix it: game boots fully with SHV
only. So the crash is SHVDN-side. The empty-Scripts test still
crashed (Nov 28) and the SHV log ends at launching `main()` for the
Loader — the crash is inside the **.206 loader itself at startup**.
.188 boots clean. **So: if the game crashes on load, check the SHVDN
version first — .206 is the prime suspect, use .188** (manual swap
per §1, including deleting a leftover .206 `ScriptHookVDotNet.dll`).
Do NOT re-download .206 fresh expecting a fix — that was the Nov 22
advice and it is wrong now.

Note (Nov 22): a `Could not load file or assembly 'Lidgren.Network'`
line while SHVDN scans `RageCoop.Core.dll` is most likely a benign
scan artifact — Lidgren is embedded in both RAGECOOP DLLs by Costura
and the scripts start fine after it. Don't chase it unless the
scripts actually fail to start.

## 7. What to record

For every failure, keep: game build, SHV / SHVDN / LemonUI versions,
the exact log lines (`ScriptHookVDotNet.log`,
`Scripts\RageCoop\Data\RageCoop.Client.log`,
`Scripts\RageCoop\StorySync-Cutscene.log`,
`RageCoop.Server.log`), and what each player saw — especially the
denied-path result in B8, the parking positions in B2, and the
cutscene name + origin + duration from C1 (those fill the map).
