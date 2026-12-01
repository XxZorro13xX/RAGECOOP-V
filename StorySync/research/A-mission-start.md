# Research A — How can a non-host's game enter the host's mission?

**StorySync v3 direction. Date: 2026-12-01. Scope: question A only — getting a
non-host's game into the host's mission. No code written, nothing pushed.**

## Verdict up front

There is exactly **one** verified mechanism that can put a real mission
instance into a non-host's game: **`START_NEW_SCRIPT` / `START_NEW_SCRIPT_WITH_ARGS`**
with the mission's script name. Both natives exist in the bundled SHVDN3
3.7.0.188 (verified by reflection below), and the game's own scripts use
`START_NEW_SCRIPT` to launch mission-related scripts.

**But it does not do what v3 wants on its own.** Starting the mission script
on a non-host creates a **second, independent instance** of that mission in
that player's game — with its own entities, its own objectives, and its own
pass/fail — which is precisely the duplication v2's `MissionGate` was built
to suppress. Worse, under v2's rules the non-host's locally-started mission
would **self-destruct**: `EntityPool` deletes local mission entities on a
non-host while a mission is locked. So a v3 built on `START_NEW_SCRIPT` must
also solve the instance problem (see §5 and the ranked list in §6).

The most plausible v3 direction given the "no duplicate entities" constraint
is therefore **not** "start the script on the non-host" but **"ghost mode"**:
the non-host does *not* run the mission script at all — it sets the mission
flag, teleports to the host, and plays along inside the host's already-synced
mission entities, with objectives relayed as data. That is ranked #1 in §6,
but it is a design decision for the parent, not a verified mechanism: no
native exists that joins a player to another game's running script thread.

### Ranked candidate mechanisms

| Rank | Mechanism | Status |
|---|---|---|
| 1 | **Ghost mode — don't start the script.** Non-host sets mission flag (`SET_MISSION_FLAG` / `Game.IsMissionActive = true`), teleports to the host, fights/drives in the host's synced mission entities; objectives/pass-fail relayed from the host over the wire. No duplicate entities by construction. | Plausible design; every piece exists (flag native verified, teleport is existing tech). **NEEDS-WINDOWS-TEST** as a whole: does the non-host's game tolerate a set mission flag with no local mission script? |
| 2 | **`START_NEW_SCRIPT` with the mission script name** (plain, no args). The only way to get a genuine local mission instance. | Native + names **VERIFIED-HERE / SOURCED-WEB**; behaviour **NEEDS-WINDOWS-TEST**. Creates a second instance — duplicates unless paired with a new suppression/inversion rule. |
| 3 | **`START_NEW_SCRIPT_WITH_ARGS`** — same as #2, passing args into the script's parameters. | Native **VERIFIED-HERE**; whether any story mission script reads start args is **unknown** — no evidence any of them do. Only useful if a script's entry is found to read `ScriptParam_*`. |
| 4 | **Teleport the non-host onto the mission trigger and let it fire naturally.** | Works only if the trigger fires for that player (right protagonist, mission available in their save, not already completed). Still creates a second instance — same duplication problem as #2, with less control. Fallback only. |
| 5 | **`SET_MISSION_FLAG` alone** (or `Game.IsMissionActive = true`) as "joining". | Flips the flag / blocks saving only. Starts nothing, shows no objectives. A component of #1, not a mechanism by itself. |
| — | Editing script globals / memory to flip the triggerer state (the way the autosplitter reads mission state, or `mission_triggerer_*` internals). | **Not available**: SHVDN exposes no script-global read/write API, and memory-editing the game from a RAGECOOP client script is out of scope and fragile across builds. Do not pursue without an explicit decision. |

---

## 1. Verified native inventory (bundled SHVDN3 3.7.0.188)

Method: a small .NET 10 program (`~/.dotnet/dotnet`, 10.0.404) loaded
`~/workspace/ragecoop-fork/RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll`
with `Assembly.LoadFrom` and enumerated `GTA.Native.Hash` exactly as v2 did
(6,460 entries total). All hashes below are **VERIFIED-HERE** — read out of
that assembly on this VM, 2026-12-01.

| Native (exact `Hash` name) | Hash | Notes |
|---|---|---|
| `START_NEW_SCRIPT` | `0xE81651AD79516E48` | `int START_NEW_SCRIPT(string scriptName, int stackSize)` — returns script thread id, 0 on failure (signature SOURCED-WEB, §2). |
| `START_NEW_SCRIPT_WITH_ARGS` | `0xB8BA7F44DF1575E1` | `int START_NEW_SCRIPT_WITH_ARGS(string scriptName, Any* args, int argCount, int stackSize)`. |
| `START_NEW_SCRIPT_WITH_NAME_HASH` | `0xEB1C67C3A5333A92` | Same as `START_NEW_SCRIPT` but takes the joaat hash of the name instead of the string. Useful if a name's hash is known. |
| `START_NEW_SCRIPT_WITH_NAME_HASH_AND_ARGS` | `0xC4BB298BD441BE78` | Hash + args variant. |
| `GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` | `0x2C83A9DA6BFFC4F9` | Takes a script-name hash; returns how many threads of it are running. The guard against double-starting a mission. |
| `DOES_SCRIPT_EXIST` | `0xFC04745FBE67C19A` | Takes a script-name hash; whether the script exists in the game files. |
| `REQUEST_SCRIPT` | `0x6EB5F71AA68F2E8E` | Request (load) a script by name before starting it. |
| `REQUEST_SCRIPT_WITH_NAME_HASH` | `0xD62A67D26D9653E6` | Same, by hash. |
| `HAS_SCRIPT_LOADED` | `0xE6CC9F3BA0FB9EF1` | Poll after `REQUEST_SCRIPT` until true. |
| `SET_SCRIPT_AS_NO_LONGER_NEEDED` | `0xC90D2DCACD56184C` | Release a requested script. |
| `TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME` | `0x9DC711BC69C548DF` | Kill every thread of a named script. The abort path for a locally-started mission. Effect on a half-run mission's entities/blips is NEEDS-WINDOWS-TEST. |
| `IS_THREAD_ACTIVE` | `0x46E9AE36D8FA6417` | Takes a thread id (the return of `START_NEW_SCRIPT`); whether it is still running. The "is my local mission still alive?" poll. |
| `GET_ID_OF_THIS_THREAD` | `0xC30338E8088E2E21` | Current script thread id. |
| `TERMINATE_THIS_THREAD` | `0x1090044AD1DA76FA` | Kill the calling thread. (Not useful for cross-script control; listed for completeness.) |
| `GET_HASH_OF_THIS_SCRIPT_NAME` | `0x8A1C8B1738FFE87E` | joaat of a script name — the bridge between string names and the hash-taking natives above. |
| `SET_MISSION_FLAG` | `0xC4301E5121A0ED73` | `void SET_MISSION_FLAG(bool toggle)` — sets/clears the mission flag; while true the player can't save (SOURCED-WEB, §2). This is what the mission flag *is*. |
| `GET_MISSION_FLAG` | `0xA33CDCCDA663159E` | `bool GET_MISSION_FLAG()` — the native behind `Game.IsMissionActive`. |
| `SET_MISSION_NAME` | `0x5F28ECF5FC84772F` | Sets the mission name shown in UI (used by the game for the "mission" label). Possibly useful for ghost mode to label the HUD; effect NEEDS-WINDOWS-TEST. |
| `CAN_PLAYER_START_MISSION` | `0xDE7465A27D403C06` | Exists. Exact semantics not established from any fetched source — do not rely on it until tested (probably gates on wanted level / being in a vehicle / mission flag). |
| `SET_PLAYER_IS_REPEATING_A_MISSION` | `0x9D8D44ADBBA61EF2` | Exists. Related to mission replay; semantics not established. |
| `IS_ENTITY_A_MISSION_ENTITY` | `0xA7B270912999B3C` | Already used by v2's `EntityPool`. Confirmed again here. |
| `SET_ENTITY_AS_MISSION_ENTITY` | `0xAD738C3085FE7E11` | Mark an entity as a mission entity. |

**NOT in the enum (checked, exact-match miss):** `IS_MISSION_ACTIVE` (no such
native — `Game.IsMissionActive` is the `GET_MISSION_FLAG` wrapper),
`START_NEW_STREAMED_SCRIPT`, `START_NEW_STREAMED_SCRIPT_WITH_ARGS`,
`DOES_SCRIPT_WITH_NAME_EXIST`, `REQUEST_SCRIPT_WITH_NAME` (only the
`..._WITH_NAME_HASH` variant exists), `FORCE_START_NEW_SCRIPT`,
`BG_START_NEW_SCRIPT`.

**SHVDN API surface around these natives (VERIFIED-HERE by reflection):**
- `GTA.Game` has **only** `bool IsMissionActive { get; set; }` — there is
  **no** `Game.MissionFlag` property. The setter presumably wraps
  `SET_MISSION_FLAG`; that is inference, not verified IL — NEEDS-WINDOWS-TEST
  (toggle it and watch `GET_MISSION_FLAG` / save availability).
- `GTA.Native.Function.Call<T>(Hash, params InputArgument[])` overloads exist
  up to 16 args, plus `Call(Hash, ...)` void overloads and
  `CallLongBlockingFunc<T>` variants — so all of the above are callable from
  C# with `Function.Call<int>(Hash.START_NEW_SCRIPT, name, stackSize)`.
  `GTA.Native.OutputArgument` and `GTA.Native.InputArgument` types exist.
  Passing the `Any* args` pointer for `START_NEW_SCRIPT_WITH_ARGS` from C#
  needs an `OutputArgument`/pinned-buffer pattern — no verified snippet exists
  in this repo; that is a NEEDS-WINDOWS-TEST detail, and it only matters if a
  mission script is found to read start args (none is known to).

---

## 2. What `START_NEW_SCRIPT` actually does (SOURCED-WEB)

Signatures (agree across all fetched native DBs):

- `int START_NEW_SCRIPT(const char* scriptName, int stackSize)` — hash
  `0xE81651AD79516E48`. Returns the new script thread id, **0 if failed**.
- `int START_NEW_SCRIPT_WITH_ARGS(const char* scriptName, Any* args, int argCount, int stackSize)` — hash `0xB8BA7F44DF1575E1`. "Pass pointer to struct of args in p1, size of struct goes into p2."
- `int START_NEW_SCRIPT_WITH_NAME_HASH(Hash scriptHash, int stackSize)` — `0xEB1C67C3A5333A92`.
- `int START_NEW_SCRIPT_WITH_NAME_HASH_AND_ARGS(Hash scriptHash, Any* args, int argCount, int stackSize)` — `0xC4BB298BD441BE78`.

Sources: PyloaderV native reference
(`https://pyloaderv.readthedocs.io/en/latest/reference/natives/builtin.html`),
LCPDFR GTA5 NativeDB SYSTEM section
(`https://www.lcpdfr.com/resources/nativedb/index/system/`), RAGE MP wiki
(`https://wiki.rage.mp/w/index.php?title=System%3A%3AstartNewScriptWithArgs&oldid=1386`),
RedM/borderline native pages (same hashes as GTA V).

**The game itself uses this native to launch mission-related scripts.**
Evidence (SOURCED-WEB): the decompiled `launcher_hunting.c` (SkillzCortar
1.52 fork of Sainan's repo,
`https://raw.githubusercontent.com/SkillzCortar/GTA-V-Decompiled-Scripts-1.52/master/decompiled_scripts/launcher_hunting.c`)
contains `SYSTEM::START_NEW_SCRIPT("mission_stat_watcher", 1828);` — i.e. a
launcher script starts the mission-stat watcher with an explicit stack size
of 1828, after `REQUEST_SCRIPT`-style loading and a
`GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH`-style guard
(the decompiled code checks the thread count before/while starting it).
That establishes the *pattern* (request → check not already running →
`START_NEW_SCRIPT` with a stack size → mark no longer needed) as genuine
Rockstar practice, not just a modding trick. It does **not** establish that a
*story mission* script is ever started this way by the game — see §3.

`SET_MISSION_FLAG` / `GET_MISSION_FLAG` semantics (SOURCED-WEB): RedM native
docs (`https://natives.borderlinerp.com/natives/MISC/SET_MISSION_FLAG`):
"void SET_MISSION_FLAG(BOOL toggle) — If true, the player can't save the
game." `GET_MISSION_FLAG`: "Returns true if the mission flag is set, meaning
a mission is considered active." GTA IV-era headers agree
(`SET_MISSION_FLAG(boolean isMission)`). So the flag is a *marker* the engine
and scripts consult (save blocking, blip visibility, wasted/busted handling),
not a mission starter.

---

## 3. How the game normally starts a story mission (and what we could NOT verify)

What is known:

- Story missions live in individual scripts named after the mission
  (`prologue1`, `armenian1`, …) — see §4.
- Four scripts named `mission_triggerer_a` / `_b` / `_c` / `_d` exist in the
  game's script list (VERIFIED-HERE: present in `all_script_names.txt`,
  SOURCED-WEB). These are the game's mission-trigger machinery: they watch
  the player's position/protagonist/save state and launch the appropriate
  mission script when its trigger conditions are met. **No fetched source
  shows their internals** — an attempt to open the decompiled
  `standard_global_init.c` (which the autosplitter cites as the source of the
  mission-id table) failed at fetch time, and it was not retried. So the
  exact native the triggerer uses to launch a mission script
  (`START_NEW_SCRIPT` vs. an internal launch path) is **unverified**.
- Mission availability/progress is stored in the save + script globals, and
  tracked at runtime by `mission_stat_watcher` / `mission_stat_alerter`
  (both exist in the script list). The autosplitter reads mission state from
  game memory (`lastMission`, `in_m` bytes), not from any script API.
- `main_persistent`, `main`, `startup`, `standard_global_init` and the
  `launcher_*` scripts (one per Strangers & Freaks / activity line, e.g.
  `launcher_hunting`, `launcher_barry`, `launcher_epsilon`) form the
  always-running scaffolding that decides what can start.

What this means for v3: the "official" path into a mission is *through the
triggerer* (walk into the trigger with the right protagonist and save state),
not a direct script start. Any direct `START_NEW_SCRIPT` of a mission script
**bypasses** the triggerer, the availability check, and whatever globals the
triggerer sets up first. Whether the mission script tolerates that is the
central unknown — see §5.

---

## 4. Mission script names — sourcing status

### 4a. VERIFIED: 13 missions (from the local `Shared/CutsceneMap.json`)

These were verified by the v2 team against the decompiled script
(`Sainan/GTA-V-Decompiled-Scripts`, master, fetched 2026-11-21) *and* the
autosplitter's mission-id table *and* (for cutscenes) DurtyFree's
`cutsceneNames.json`. The `missionScript` field is the script name to pass
to `START_NEW_SCRIPT`. The `missionId` is the autosplitter id.

| missionId | Script name (`missionScript`) | Display name | Protagonist |
|---|---|---|---|
| 53 | `prologue1` | Prologue | Michael, Trevor (2004) |
| 0 | `armenian1` | Franklin and Lamar | Franklin |
| 1 | `armenian2` | Repossession | Franklin |
| 40 | `franklin0` | Chop | Franklin |
| 2 | `armenian3` | Complications | Franklin (Michael introduced) |
| 17 | `family1` | Father/Son | Michael (+ Franklin) |
| 19 | `family3` | Marriage Counseling | Michael (+ Franklin) |
| 18 | `family2` | Daddy's Little Girl | Michael |
| 44 | `lester1` | Friend Request | Michael |
| 86 | `jewelry_setup1` | Casing the Jewel Store | Michael (+ Lester) |
| 90 | `jewelry_heist` | The Jewel Store Job | Michael, Franklin (+ crew) |
| 62 | `trevor1` | Mr. Philips | Trevor |
| 63 | `trevor2` | Nervous Ron | Trevor |

Three more mappings are recorded in the local `CUTSCENE-MAP.md` ("How to add
a new mission" §1) from the same v2 procedure — treat as **sourced-locally,
lower confidence than the 13 above** (they were not re-verified in this task):

| missionId | Script name | Display name |
|---|---|---|
| 41 | `franklin1` | Hood Safari |
| 43 | `lamar1` | The Long Stretch |
| 12 | `trevor3` | Trevor Philips Industries |

Also noted in `CUTSCENE-MAP.md`: `jewelry_prep1a` and `jewelry_prep1b`
exist and contain no `REQUEST_CUTSCENE` calls, but **which prep mission each
is (Carbine Rifles vs. Bugstars Equipment) was not verified** — do not map
them until checked.

### 4b. SOURCED-WEB: full story-mission id → display-name table (69 missions)

Source: `GTAV-Auto-Splitter.asl`, `vars.missions`
(`https://raw.githubusercontent.com/TheStonedTurtle/GTAV-AutoSplitter/master/GTAV-Auto-Splitter.asl`,
fetched 2026-12-01; the file itself cites `standard_global_init.c` L1653 for
the ids). This gives every story mission's id and display name, but **not**
its script name. It is the checklist for completing the mapping in §4a.

| id | Mission | id | Mission |
|---|---|---|---|
| 53 | Prologue | 14 | Minor Turbulence |
| 0 | Franklin & Lamar | 91 | Paleto Score Setup |
| 1 | Repossession | 15 | Predator |
| 40 | Chop | 92 | Military Hardware |
| 2 | Complications | 93 | Paleto Score |
| 17 | Father/Son | 16 | Derailed |
| 19 | Marriage Counseling | 39 | Monkey Business |
| 44 | Friend Request | 65 | Hang Ten |
| 18 | Daddy's Little Girl | 76 | Surveying the Score |
| 86 | Casing the Jewel Store | 46 | Bury the Hatchet |
| 89 | Carbine Rifles | 11 | Pack Man |
| 90 | The Jewel Store Job | 47 | Fresh Meat |
| 43 | The Long Stretch | 66 | Cleaning out the Bureau |
| 62 | Mr. Philips | 22 | Reuniting the Family |
| 12 | Trevor Philips Industries | 67 | Architect's Plans |
| 63 | Nervous Ron | 68 | Fire Truck (Bureau Raid) |
| 13 | Crystal Maze | 69 | Bureau Raid (Covert) |
| 64 | Friends Reunited | 70 | Bureau Raid (Roof) |
| 20 | Fame or Shame | 60 | Ballad of Rocco |
| 29 | Dead Man Walking | 61 | Legal Trouble |
| 30 | Three's Company | 48 | The Wrap Up |
| 41 | Hood Safari | 42 | Lamar Down |
| 71 | Scouting the Port | 49 | Meltdown |
| 21 | Did Somebody Say Yoga? | 77 | Big Score Intro |
| 31 | By The Book | 80 | Gauntlet A |
| 72 | Minisub | 81 | Gauntlet B |
| 32 | Blitz Play Intro | 82 | Gauntlet C |
| 33 | Garbage Truck | 78 | Stingers |
| 34 | Tow Truck | 79 | Driller |
| 36 | Masks | 83 | Sidetracked |
| 37 | Boiler Suits | 84 | Big Score (Subtle) |
| 73 | Cargobob (Merryweather Heist) | 85 | Big Score (Obvious) |
| 74 | Merryweather Heist (Freighter) | 3 | The Hotel Assassination |
| 75 | Merryweather Heist (Offshore) | 4 | The Multi-Target Assassination |
| 38 | Blitz Play Finale | 5 | The Vice Assassination |
| 8 | I Fought The Law | 6 | The Bus Assassination |
| 9 | Eye in the Sky | 7 | The Construction Assassination |
| 59 | Mr. Richards | — | (finale choice missions use script names `finalea` / `finaleb` / `finalec1` / `finalec2` etc. — see §4c; the autosplitter's `vars.endings` maps cutscenes `fin_a_ext` / `fin_b_ext` / `fin_ext_p2` to the three endings, not mission ids) |
| 45 | Caida Libre | | |
| 10 | Deep Inside | | |

### 4c. SOURCED-WEB, unmapped: story-mission-shaped script names known to exist

Source: `all_script_names.txt`
(`https://raw.githubusercontent.com/SkillzCortar/GTA-V-Decompiled-Scripts-1.52/master/all_script_names.txt`,
fetched 2026-12-01; build 1.52 list — story script names are stable across
builds, but this list is older than the Legacy 3889 target, so treat it as
"exists in the game files", not "current build"). **These names are confirmed
to exist; their mapping to the display names in §4b is NOT verified except
where §4a says otherwise. Do not guess mappings from the names alone.**

`agency_heist1`, `agency_heist2`, `agency_heist3a`, `agency_heist3b`,
`agency_prep1`, `agency_prep2amb`, `assassin_bus`, `assassin_construction`,
`assassin_hooker`, `assassin_multi`, `assassin_rankup`, `assassin_valet`,
`carsteal1`, `carsteal2`, `carsteal3`, `carsteal4`, `chinese1`, `chinese2`,
`docks_heista`, `docks_heistb`, `docks_prep1`, `docks_prep2b`, `docks_setup`,
`exile1`, `exile2`, `exile3`, `extreme1`, `extreme2`, `extreme3`, `extreme4`,
`family4`, `family5`, `family6`, `fbi1`, `fbi2`, `fbi3`, `fbi4`,
`fbi4_intro`, `fbi4_prep1`, `fbi4_prep2`, `fbi4_prep3`, `fbi4_prep3amb`,
`fbi4_prep4`, `fbi4_prep5`, `fbi5a`, `fbi5b`, `finalea`, `finaleb`,
`finalec1`, `finalec2`, `finale_choice`, `finale_credits`, `finale_endgame`,
`finale_heist1`, `finale_heist2a`, `finale_heist2b`, `finale_heist2_intro`,
`finale_heist_prepa`, `finale_heist_prepb`, `finale_heist_prepc`,
`finale_heist_prepd`, `finale_heist_prepeamb`, `finale_intro`, `franklin2`,
`jewelry_prep1a`, `jewelry_prep1b`, `jewelry_prep2a`, `martin1`, `michael1`,
`michael2`, `michael3`, `michael4`, `michael4leadout`, `rural_bank_heist`,
`rural_bank_prep1`, `rural_bank_setup`, `solomon1`, `solomon2`, `solomon3`,
`trevor4`, plus the §4a names.

**To complete the mapping** (the exact next step): read
`decompiled_scripts/standard_global_init.c` in Sainan's repo (the table the
autosplitter cites) or, equivalently, fetch each `<name>.c` from
`https://raw.githubusercontent.com/Sainan/GTA-V-Decompiled-Scripts/master/decompiled_scripts/<name>.c`
and confirm which mission id / display name its cutscenes and strings belong
to — the same procedure `CUTSCENE-MAP.md` documents for adding a mission.
One fetch of `standard_global_init.c` was attempted during this task and
failed at the network layer; it was not retried.

### 4d. What the CutsceneMap does NOT carry

Confirmed by reading `Shared/CutsceneMap.json`: it carries `missionScript`
(the 13 names in §4a) and cutscene names — but **no mission start
coordinates, no trigger positions, no protagonist-switch behaviour, and no
start-args**. It is sufficient to *name* the script for the first 13
missions and nothing more.

---

## 5. Mechanics questions — known vs. unknown

### What a `START_NEW_SCRIPT`'d mission script needs

- **Args? — UNKNOWN.** No evidence any story mission script reads start
  args. The game's own `START_NEW_SCRIPT` call found in the wild
  (`launcher_hunting.c` → `mission_stat_watcher`) passes **no args**. Story
  mission scripts are entered with their state in globals/stats, not
  parameters, as far as anyone has shown. Default assumption for a first
  test: plain `START_NEW_SCRIPT(name, stackSize)`, no args. If a mission
  script's decompiled entry is later found reading `ScriptParam_*`, revisit
  with `START_NEW_SCRIPT_WITH_ARGS`.
- **Stack size? — UNKNOWN for mission scripts.** The only observed value is
  1828 (for `mission_stat_watcher`). Mission scripts are large; the correct
  value is presumably recorded in each `.ysc` header / the game's own
  `REQUEST_SCRIPT` flow. Do not invent a number — the Windows test should try
  the value the triggerer would use, or read it from the decompiled script's
  metadata. A too-small stack risks a crash; a too-large one is likely
  harmless but unverified.
- **Request first? — PROBABLY.** The GTA IV-era modding pattern (and the
  `launcher_hunting.c` flow) is `REQUEST_SCRIPT` → poll `HAS_SCRIPT_LOADED`
  → `START_NEW_SCRIPT` → `SET_SCRIPT_AS_NO_LONGER_NEEDED`. All four natives
  exist (verified). Whether `START_NEW_SCRIPT` alone also works is a test
  detail.
- **Protagonist? — UNKNOWN, likely load-bearing.** Mission scripts are written
  for a specific protagonist (see §4a). If the non-host is on a different
  character, the script may switch the character itself, may wait forever,
  or may fail. The v2 cutscene path already handles protagonist switching
  for cutscenes (`Game.Player.ChangeModel` + snapshot/restore); whether a
  mission script does its own switch is untested. Test with matching
  protagonist first, mismatched second.
- **Position / trigger state? — UNKNOWN.** In normal play the player is
  standing in the trigger when the mission starts. A directly-started script
  may teleport/fade the player to its start (most mission intros open with a
  cutscene at a fixed origin — the map's `origin` fields are all null, so
  this is unmeasured), or it may expect the player to already be there and
  misbehave. Test from the trigger location first, then from elsewhere.
- **Mission flag? — KNOWN, partially.** The mission script itself sets the
  mission flag when it runs (that is what `Game.IsMissionActive` observes —
  v2's `MissionSyncClient` polls it). The flag going true is how the host's
  start is detected today. Setting the flag manually does not start a
  script; it only marks state.

### Objectives, markers, pass/fail

- **If the script runs locally, objectives/markers should appear** — they are
  created by the mission script itself (blips, help text, objective strings).
  That is inference from how the scripts are written (they call the blip /
  objective natives themselves), not a verified observation for a
  directly-started script.
- **Pass/fail is per-game.** Completion is recorded by the local
  `mission_stat_watcher` into local stats/save. A non-host who "completes"
  the host's mission via a local script instance would advance **their own**
  save — which may or may not be desired, and which the host cannot see
  except through the `MissionEnded` relay. There is no native that reports
  "mission passed" vs "mission failed" — v2 already records this limitation
  (`MissionEnded` reason is only `ended` / `aborted` / `host-left`, never
  "passed"). A v3 that needs pass/fail must infer it (e.g. host's flag edge
  + subsequent `mission_stat_watcher` state, or the "Mission Passed" screen
  the autosplitter reads at `mpassed`) — all NEEDS-WINDOWS-TEST.
- **The duplicate-instance problem, restated.** If host and non-host each run
  `armenian1`, each game spawns its own Lamar, its own Simeon cars, its own
  mission peds. RAGECOOP will then sync *both* sets (or, under v2 rules,
  delete the non-host's). "Same mission" in the sense of *one shared
  instance* is not something the engine offers: a script thread is local to
  one game. Any v3 must pick which game's instance is canonical (the host's)
  and make the other games *not* run the script (ghost mode) or run it in a
  neutered form (unknown whether that is even possible — the script's spawns
  are its own code; you cannot selectively disable them from outside except
  by deleting the entities after the fact, which is what v2 already does and
  which breaks the local script's logic).

### Interaction with v2's MissionGate (important)

Under v2, while a mission is locked and this client is not the host,
`EntityPool` **deletes local mission entities and never syncs them**
(`RageCoop.Client/MissionGate.cs`, `RageCoop.Client/Sync/EntityPool.cs` —
re-read for this task; the gate is `MissionActive` + `IsMissionHost` booleans,
checked at ped/vehicle pickup and in the already-synced cleanup passes).
Consequences for v3:

1. A non-host that `START_NEW_SCRIPT`s the mission will watch its own
   mission entities get deleted by its own client — the local mission will
   almost certainly fail or soft-lock. Any `START_NEW_SCRIPT` path **must**
   change the gate first (e.g. a third state: "in a shared mission, allow
   local mission entities but don't sync them" — but then the local script
   runs a parallel instance anyway; or "allow and sync them" — duplicates).
2. In ghost mode the gate needs no change for entities (the non-host has no
   local mission entities to delete), but the *flag* side needs one: today
   `MissionSyncClient` only reports a mission start when the session host's
   flag flips, and a non-host's local flag is ignored. A ghost non-host that
   sets its own flag must not be mistaken for a mission host — the client
   must distinguish "flag set by ghost-join" from "flag set by my own
   trigger". That is a protocol detail, not a native problem.

---

## 6. Alternatives assessed

1. **Ghost mode (no local script).** Ranked #1 — see verdict. Pieces:
   `SET_MISSION_FLAG` / `Game.IsMissionActive = true` (verified),
   `SET_MISSION_NAME` to label the HUD (verified, effect untested), teleport
   to the host (existing RAGECOOP/player-position tech), objectives as synced
   strings (new wire data — the host would have to *know* its current
   objective, which no native exposes; the practical version is relaying the
   host's mission *stage* from its own game, e.g. cutscene names + flag edges,
   or hand-authored per-mission objective text). Open question: does the
   non-host's game do anything weird with a set flag and no script (save
   blocking is expected; wasted/busted handling may behave oddly)?
   NEEDS-WINDOWS-TEST.
2. **`START_NEW_SCRIPT` (local instance).** Ranked #2. Only genuine entry.
   Needs: script name (§4), stack size, request-first flow, protagonist
   match, MissionGate rework. Even if it works, it is a *parallel* mission,
   not the host's — objectives will drift apart the moment anything differs
   (e.g. the host kills a target the non-host hasn't reached). Shared
   pass/fail would need the non-host's instance to be driven to the same
   outcome, which nothing enforces.
3. **Trigger teleport.** Ranked #4. Same instance problem as #2, plus
   availability gates (save state, protagonist, already-completed). Only
   advantage: uses the game's own entry path, so no stack-size/args guessing.
   Worth one test as a control (does the trigger even fire for a second
   player while the host is mid-mission?).
4. **Kill the non-host's trigger entirely + pure spectator.** Not a join
   mechanism, but the fallback if #1 fails: the non-host watches the host's
   synced entities (which v2 already provides) with no flag and no
   objectives. Included so the parent can see the floor.
5. **Memory/global editing.** Ruled out for now (see ranked table) — no SHVDN
   API, build-fragile, and the triggerer/global layout for 3889 is unverified.

---

## 7. Exact Windows tests needed

Run on Legacy, SHVDN3 .188, both players on the same StorySync/RAGECOOP
builds. Use `armenian1` (Franklin and Lamar, missionId 0) as the test mission:
short, Franklin-only, first mission after the prologue, script name verified
in §4a. Player A = host (connects first), B = non-host. Both as Franklin,
standing together at Simeon's dealership (the `armenian_1_int` trigger area).

**T0 — Baseline (control).** A triggers the mission normally. Confirm B sees
A's mission entities synced, B's own flag stays false, and B gets no
objectives. (Expected: current v2 behaviour.)

**T1 — Does `START_NEW_SCRIPT` start a story mission at all?**
On B only (solo, off-server, fresh save where the mission is available):
`REQUEST_SCRIPT("armenian1")` → poll `HAS_SCRIPT_LOADED` → record
`GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` (hash of
`"armenian1"` via `GET_HASH_OF_THIS_SCRIPT_NAME`) → `START_NEW_SCRIPT("armenian1", <stackSize>)`.
Vary stackSize only if the first value fails: start with 1828 (the observed
`mission_stat_watcher` value), then try the value from the script's own
metadata if known. Record: return value (thread id or 0), whether
`Game.IsMissionActive` flips true, whether the intro cutscene
(`armenian_1_int`) plays, whether objectives/blips appear, and whether the
player is teleported. Then terminate with
`TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME("armenian1")` and record what is left
behind (entities, blips, flag state).

**T2 — Same, from the trigger vs. from elsewhere.** Repeat T1 with B standing
in the trigger, then with B across the map. Record any difference in
teleport/cutscene/objective behaviour.

**T3 — Same, wrong protagonist.** Repeat T1 with B as Michael. Record:
does the script switch B to Franklin, wait, or fail?

**T4 — Same, mission already completed in B's save.** Repeat T1 on a save
where Franklin & Lamar is done. Record: does the script start, instantly
exit, or replay from the beginning?

**T5 — Two instances at once (the duplication check).** A triggers the mission
normally; B runs T1 at the same time. Record: does B see duplicate Lamar /
Simeon cars? Does RAGECOOP sync both sets? What does B's local mission do
when A completes/fails (does B's instance keep running independently)?

**T6 — Ghost mode.** A triggers normally. B does **not** start any script;
B sets `Game.IsMissionActive = true` (or `SET_MISSION_FLAG(true)`) and
teleports next to A. Record: does B's game stay stable with the flag set and
no local script? Can B still save (expected: no)? Does B's flag flip confuse
any existing StorySync logic (B must not be treated as mission host)? Does
B see A's mission entities and can B damage/enter them? End the test by
having A finish the mission, then B clears the flag — record whether B's
game needs anything else to return to normal (flag false, save re-enabled).

**T7 — Abort path.** After T1, kill B's local mission with
`TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME("armenian1")`. Record: flag state,
leftover entities/blips, whether B can re-trigger the mission afterwards,
and whether the game needs a reload.

**T8 — Guard natives.** While a mission is running, confirm
`GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH` returns ≥1 for
that mission and 0 when idle, and `IS_THREAD_ACTIVE` tracks the thread id
returned by `START_NEW_SCRIPT`. (These are the guards a v3 implementation
would rely on to avoid double-starts.)

**Do not** run T1–T5 with `MissionGate` active in its v2 form and expect a
working local mission — the gate will delete B's mission entities. For T1–T4
(solo, off-server) the gate is inert (no server, no lock). For T5, note the
gate's effect explicitly as a separate observation.

---

## 8. Sources

- **VERIFIED-HERE:** `GTA.Native.Hash` enum + `GTA.Game` + `GTA.Native.Function`
  / `OutputArgument` / `InputArgument`, reflected from
  `~/workspace/ragecoop-fork/RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll`
  (SHVDN3 3.7.0.188, 6,460 hash entries) with a .NET 10 reflection program
  on this VM, 2026-12-01. Reflection scratch project kept only in `/tmp`
  (`/tmp/hashreflect`); no repo files touched.
- **Local files read:** `StorySync/README.md`,
  `StorySync/Shared/StorySyncEvents.cs`,
  `StorySync/Client/MissionSyncClient.cs`,
  `StorySync/Shared/CutsceneMap.json` (13 missions, `missionScript` fields),
  `StorySync/CUTSCENE-MAP.md` (mapping procedure + `franklin1`/`lamar1`/
  `trevor3` mappings + `jewelry_prep1a/b` note),
  `RAGECOOP-V-draythianna/RageCoop.Client/MissionGate.cs`,
  `RAGECOOP-V-draythianna/RageCoop.Client/Sync/EntityPool.cs` (gate checks).
- **SOURCED-WEB:**
  - `https://raw.githubusercontent.com/SkillzCortar/GTA-V-Decompiled-Scripts-1.52/master/all_script_names.txt`
    — full script-name list incl. `mission_triggerer_a–d`, all §4c names.
  - `https://raw.githubusercontent.com/SkillzCortar/GTA-V-Decompiled-Scripts-1.52/master/decompiled_scripts/launcher_hunting.c`
    — `START_NEW_SCRIPT("mission_stat_watcher", 1828)` in the game's own code.
  - `https://raw.githubusercontent.com/TheStonedTurtle/GTAV-AutoSplitter/master/GTAV-Auto-Splitter.asl`
    — `vars.missions` (69 story missions, ids + display names), `vars.endings`,
    `vars.cutsceneNames`; cites `standard_global_init.c` L1653 for the ids.
  - `https://pyloaderv.readthedocs.io/en/latest/reference/natives/builtin.html`
    — `START_NEW_SCRIPT` / `START_NEW_SCRIPT_WITH_ARGS` signatures + hashes.
  - `https://www.lcpdfr.com/resources/nativedb/index/system/` — same, plus
    `START_NEW_SCRIPT_WITH_NAME_HASH(_AND_ARGS)` hashes.
  - `https://natives.borderlinerp.com/natives/MISC/SET_MISSION_FLAG` and
    `https://natives.borderlinerp.com/natives/SCRIPT/START_NEW_SCRIPT_WITH_ARGS`
    — `SET_MISSION_FLAG` semantics ("can't save"), `WITH_ARGS` signature.
  - `https://github.com/Sainan/GTA-V-Decompiled-Scripts` — the decompiled
    scripts repo the v2 map was built from (master, fetched 2026-11-21 by the
    v2 team). One fetch of `standard_global_init.c` from it failed at the
    network layer during this task and was not retried.
- **No prototype code was written** for this task, per the brief — the only
  new code is the throwaway `/tmp` reflection program above.
