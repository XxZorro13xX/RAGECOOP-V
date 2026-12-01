# Research C — Can mission completions and achievements be pushed artificially to non-hosts?

Date: 2026-12-01. Scope: StorySync v3 direction (shared missions) for the RAGECOOP-V fork, Legacy only.
Method: reflection of the bundled SHVDN3 3.7.0.188 assembly
(`RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll`, via a pure-Python .NET metadata
reader — no .NET runtime on this VM; the method was validated against the v2-verified
value `IS_ENTITY_A_MISSION_ENTITY = 0xA7B270912999B3C`) plus web research.
No GitHub push, nothing touched remotely. All work local.

Claim tags used throughout: **VERIFIED-HERE** (checked the assembly/code myself),
**SOURCED-WEB** (with URL), **NEEDS-WINDOWS-TEST** (with the exact test that would settle it).

## Short answer

**Stats alone cannot push a real mission completion to a non-host.** The stat system
has no per-mission "completed" flag at all, and mission unlocking is driven by the
mission scripts' own saved state, not by stats. What *is* possible from a script mod:

1. **Cosmetic counters** — bump the aggregate stats (`MISSIONS_PASSED`,
   `PERCENT_STORY_MISSIONS`, `LAST_MISSION_NAME`) so the non-host's pause menu /
   100% checklist *looks* advanced. This does not unlock the next mission.
2. **Achievements directly** — `GIVE_ACHIEVEMENT_TO_PLAYER(achievementId)` is a real
   native that awards an achievement by index, bypassing gameplay. The index→name
   mapping is **not** verified here, and awarding the platform achievement does not
   advance the in-game story either.
3. **Real progression** — the non-host has to actually complete the mission locally
   (in their own game, with the host's entities synced), or the host's save is the
   only one that advances. There is no script-mod mechanism to write "mission X
   passed" into another player's save.

So v2's stated limitation ("No shared save progress… the host is the one whose
save advances") survives a stat-based push. A stat push would be a *display*
feature, not a *progression* feature, and it should be sold to the user as such.

---

## 1. Stat natives — verified by reflection (VERIFIED-HERE)

All of these exist in `GTA.Native.Hash` in the bundled SHVDN3 3.7.0.188. Hashes are
the 64-bit enum values read from the assembly's metadata (constant blobs).

| Native | Hash (verified) | Notes |
|---|---|---|
| `STAT_SET_INT` | `0xB3271D7AB655B441` | Signature per LCPDFR native DB: `BOOL STAT_SET_INT(Hash statName, int value, BOOL save)` — the stat name is passed as a joaat hash, and the third param is a `save` flag (SOURCED-WEB). |
| `STAT_SET_BOOL` | `0x4B33C4243DE0C432` | `BOOL STAT_SET_BOOL(Hash statName, BOOL value, BOOL save)` (SOURCED-WEB). |
| `STAT_SET_FLOAT` | `0x4851997F37FE9B3C` | `BOOL STAT_SET_FLOAT(Hash statName, float value, BOOL save)` (SOURCED-WEB). |
| `STAT_GET_INT` | `0x767FBC2AC802EF3D` | |
| `STAT_GET_BOOL` | `0x11B5E6D2AE73F48E` | |
| `STAT_GET_FLOAT` | `0xD7AE6C9C9C6AC54C` | |
| `STAT_SET_DATE` | `0x2C29BFB64F4FCBE4` | |
| `STAT_SET_GXT_LABEL` | `0x17695002FD8B2AE0` | |
| `STAT_SET_MASKED_INT` | `0x7BBB1B54583ED410` | |
| `STAT_SET_CURRENT_POSIX_TIME` | `0xC2F84B7F9C4D0C61` | |
| `STAT_INCREMENT` | `0x9B5A68C6489E9909` | |
| `STAT_SAVE` | `0xE07BCA305B82D2FD` | Signature per LCPDFR: `BOOL STAT_SAVE(int p0, BOOL p1, int p2, Any p3)` — parameter meanings not documented there (SOURCED-WEB). |
| `STAT_LOAD` | `0xA651443F437B1CE6` | `BOOL STAT_LOAD(int p0)`. |
| `STAT_LOAD_PENDING` | `0xA1750FFAFA181661` | |
| `STAT_SAVE_PENDING` | `0x7D3A583856F2C5AC` | |
| `STAT_CLEAR_SLOT_FOR_RELOAD` | `0xEB0A72181D4AA4AD` | |
| `STAT_SET_BLOCK_SAVES` | `0xF434A10BA01C37D0` | |
| `STAT_GET_BLOCK_SAVES` | `0x6A7F19756F1A9016` | |
| `STAT_SET_PROFILE_SETTING_VALUE` | `0x68F01422BE1D838F` | |
| `STAT_DELETE_SLOT` | `0x49A49BED12794D70` | |
| `STAT_SLOT_IS_LOADED` | `0x0D0A9F0E7BD91E3C` | |

**Not in the enum (VERIFIED-HERE — absent from `GTA.Native.Hash`):**
`STAT_CLEAR_SLOT`, `STAT_SET_PROFILE_SETTING`, `STAT_GET_PROFILE_SETTING`,
`STAT_GET_SAVE_COUNT`, `GIVE_ACHIEVEMENT`, `AWARD_ACHIEVEMENT`. (There *is*
`STAT_DELETE_SLOT` and `STAT_SET_PROFILE_SETTING_VALUE`; do not use the
non-existent names.)

**No SHVDN3 wrapper class exists** for stats or achievements (VERIFIED-HERE — a
search of all type and method names in the assembly found no `Stats`/`Achievement`
API; only unrelated matches like `TaskInvoker.AchieveHeading`). Calls would go
through `Function.Call(Hash.XXX, ...)` exactly the way v2 already calls natives,
with the stat name hashed via `Game.GenerateHash("MISSIONS_PASSED")` (joaat).

## 2. Which stats track story mission completion?

Source: the game's own single-player stat definition file,
`common.rpf/data/spstatssetup.xml`, as posted at
https://pastebin.com/raw/cnzgrjVS (SOURCED-WEB — a dump of Rockstar's own config
file, not a forum guess). Findings from that file:

### Aggregate counters that exist

| Stat | Type | What the file says | Implication |
|---|---|---|---|
| `MISSIONS_PASSED` | int, per-character (`characterStat="true"`), `Owner="script"` | "Number of missions passed" | A counter, incremented by mission scripts. Includes story + Strangers & Freaks per the GTA Wiki stats page (https://gta.fandom.com/wiki/Statistics_in_GTA_V). |
| `PERCENT_STORY_MISSIONS` | int, not per-character | "Total Story Missions Done" | One of the six 100% Checklist counters (with `PERCENT_AMBIENT_MISSIONS`, `PERCENT_HEISTS`, `PERCENT_ODDJOBS`, `PERCENT_HIDDEN_PACKAGES`, `PERCENT_USJS`). This is what the pause-menu 100% checklist displays. |
| `LAST_MISSION_NAME` | label, per-character | "The last mission this character completed" | Display only. |
| `SP_LAST_MISSION_NAME` | label | "SP last mission name. Character independent." | Display only. |
| `MISSION_NAME` | label, per-character | "Current Mission name" | Display only. |
| `TIMES_MISSION_SKIPPED` | int | "The number of SP missions that have been skipped by the player." | Counter. |

### Per-mission stats exist — but they are NOT completion flags

Every story mission has a block of `MS_*` stats in the file, e.g.
`SP_MISSION_FRANKLIN_1` → `MS_FRA1_TIME`, `MS_FRA1_ACCURACY`, `MS_FRA1_HEADSHOTS`;
`SP_MISSION_PROLOGUE`, `SP_MISSION_FINALE_A/B/C1`, etc. These are **gold-medal
challenge metrics** (target time, accuracy %, headshots, damage taken), each with
a "Target value" in the comment. None of them records "this mission is passed".
There is **no per-mission completion stat anywhere in `spstatssetup.xml`**
(SOURCED-WEB — searched the whole file for `MISSION_`, `PERCENT`, `GAME_PROGRESS`).

### The critical gap: mission unlock is not a stat

The file's own header comment says "The order of the stats dictates the order of
the save/load" — stats are a save-file *section*, but nothing in the file links
any stat to mission availability. Mission triggers and "what's next" are decided
by the mission scripts themselves (`main.scm` / `standard_global_init.c` flow
globals in the decompiled scripts — the same file the GTA V autosplitter cites
for its mission list, https://github.com/Sainan/GTA-V-Decompiled-Scripts).
That state lives in the save file's script-globals section, not in the stats
section. **Consequence: setting `MISSIONS_PASSED` / `PERCENT_STORY_MISSIONS` to a
higher number changes the numbers on the pause menu, but the next mission trigger
still checks the mission script's own passed-flag, which was never set.**
That is the exact thing that would break a stat-only push, and it is the reason
the honest answer is "stats alone cannot do this".

Two sub-points are still unproven and need the Windows tests in §5:
- Whether the 100% checklist / `PERCENT_STORY_MISSIONS` is *read back* by any
  mission-availability check (I found no evidence it is, but I did not read every
  decompiled mission script).
- The exact global(s) that record "mission X passed" (the method to find them is
  in §5, test T4).

## 3. Achievements

### A direct award native exists (VERIFIED-HERE + SOURCED-WEB)

| Native | Hash (verified) | Signature (SOURCED-WEB) |
|---|---|---|
| `GIVE_ACHIEVEMENT_TO_PLAYER` | `0xBEC7076D64130195` | `BOOL GIVE_ACHIEVEMENT_TO_PLAYER(int achievementId)` — LCPDFR native DB, https://www.lcpdfr.com/resources/nativedb/index/player/ ; also documented at https://docs.grove.mp/natives/client/Players ("Gives achievement to player", param `achievementId: int`, returns `bool`). |
| `SET_ACHIEVEMENT_PROGRESS` | `0xC2AFFFDABBDC2C5C` | Progress-based achievements (e.g. counters). |
| `GET_ACHIEVEMENT_PROGRESS` | `0x1C186837D0619335` | |
| `HAS_ACHIEVEMENT_BEEN_PASSED` | `0x867365E111A3B6EB` | `BOOL HAS_ACHIEVEMENT_BEEN_PASSED(int achievement)` — use this to check before awarding. |
| `SC_ACHIEVEMENT_INFO_STATUS` | `0x225798743970412B` | Social Club variants. |
| `SC_HAS_ACHIEVEMENT_BEEN_PASSED` | `0x418DC16FAE452C1C` | |

The parameter is a plain **integer index**, not a name or hash. A NativeDB
community note (via the Cfx EmmyLua mirror,
https://gitlab.madelew.com/wmade/cfx-EmmyLua/-/blob/dd68f2e0e077f349de645766056acddab0ad1fb7/src/main/resources/std/CfxLua54/natives/PLAYER.lua)
says: "Achievements from 0-57; more achievements came with update 1.29
(freemode events update), I'd say that they now go to 60, but I'll need to
check." **The index→achievement-name mapping is NOT verified here** — do not
guess that e.g. index N is "To Live or Die in Los Santos". The mapping has to
come from the decompiled scripts that call this native (see §5, test T5).

### Does setting a stat fire an achievement?

No evidence found that it does, and the structure says otherwise: the game
awards achievements from its own internal award path — the mission/freemode
scripts call `GIVE_ACHIEVEMENT_TO_PLAYER` when their conditions are met — not
from a stat-change listener. (SOURCED-WEB for the native's existence and use;
the "no stat trigger" part is an inference from the absence of any such link in
`spstatssetup.xml` plus the fact that a dedicated award native exists at all.
Treat as NEEDS-WINDOWS-TEST — test T3 below is the direct check.)
Note the one plausible exception: the 100% achievement ("Career Criminal") is
awarded when the checklist completes, and the checklist is computed from the
`PERCENT_*` stats — so maxing those stats *might* trip that one check. That is
speculation, not a finding; test T3 covers it.

### Does this work on PC (Steam / Rockstar)?

`GIVE_ACHIEVEMENT_TO_PLAYER` is the same native the game's own scripts use, so
calling it from a ScriptHookVDotNet script goes through the game's normal
achievement pipeline (Social Club → Steam overlay on Steam builds). Whether the
Steam pop actually appears for a script-initiated award on the Legacy Steam
build is NEEDS-WINDOWS-TEST (test T5). Known caveat: on some builds, awards
made while "cheats"/mods are active can be suppressed or flagged; I found no
reliable source stating this one way or the other for Legacy PC, so do not
promise it.

## 4. Does STAT_SAVE persist it, and is the save file separate from stats?

- `spstatssetup.xml`'s header states the stats are ordered for "save/load" —
  stats are persisted as part of the savegame (SOURCED-WEB). `STAT_SET_INT`'s
  own third parameter is a `save` bool (SOURCED-WEB, LCPDFR signature), so a
  `STAT_SET_INT(..., save: true)` call is *meant* to persist that stat without a
  separate `STAT_SAVE` call. `STAT_SAVE`'s own parameters are undocumented in
  the sources I found (`BOOL STAT_SAVE(int p0, BOOL p1, int p2, Any p3)`), and
  community usage shows it called with a stat hash as p0 — its exact role in
  the SP save flow is NEEDS-WINDOWS-TEST (test T2).
- **The save file records mission completion separately from stats.** The
  savegame contains a script-globals section (mission flow flags) *and* a stats
  section. Setting a stat alone therefore cannot unlock the next mission, for
  the reason in §2. This is the single most important finding of this task.
- Save-file editing (hand-editing SGTA50000 / profile stats with an external
  save editor) is a different thing from a script mod: it happens outside the
  running game, needs a reload, and is **out of scope for a SHVDN script** —
  a script cannot rewrite its own save file's globals section. Do not build
  the v3 design around it.

## 5. The realistic mechanism (what a push would actually look like)

Prerequisite the protocol does not have yet: `MissionEnded` currently carries
only `(string username)` — no mission id, no pass/fail. v2's README states
"Pass vs. fail is not known". So before any push, the client needs mission
identity + outcome (that is research task B's territory: how to detect which
mission ended and whether it passed).

Given that, the push would be:

1. Host's mission ends and is judged a **pass** → server broadcasts
   `MissionEnded` extended with `(missionId, passed)`.
2. Non-host client, on receipt, checks `HAS_ACHIEVEMENT_BEEN_PASSED` for the
   mapped achievement id (if any) and, if not already passed, calls
   `GIVE_ACHIEVEMENT_TO_PLAYER(id)` for the mission's achievement (if the
   mission has one — most story missions do not have their own achievement;
   only milestones like the finale do).
3. Same client sets the cosmetic counters: read `MISSIONS_PASSED` and
   `PERCENT_STORY_MISSIONS` with `STAT_GET_INT`, increment by 1, write back
   with `STAT_SET_INT(..., save: true)`, set `LAST_MISSION_NAME` /
   `SP_LAST_MISSION_NAME` to the mission's label, and optionally call
   `STAT_SAVE` + wait on `STAT_SAVE_PENDING() == false`.
4. Notify the player: "StorySync: marked [mission] complete in your stats.
   Your next mission is NOT unlocked — play it yourself or wait for the host."

What is plausible / unproven / broken:

| Part | Status |
|---|---|
| Stat natives exist and are callable from SHVDN3 | Plausible — VERIFIED-HERE that the hashes exist; calling convention matches v2's existing native use. |
| Counters change the pause-menu / checklist display | Plausible — these are the exact stats the pause menu reads (SOURCED-WEB). |
| `STAT_SET_INT(save: true)` / `STAT_SAVE` persists across a reload | Unproven — NEEDS-WINDOWS-TEST (T2). |
| `GIVE_ACHIEVEMENT_TO_PLAYER` pops the Steam/Rockstar achievement | Unproven — NEEDS-WINDOWS-TEST (T5), and the index mapping is unknown (T5). |
| Setting a stat fires an achievement by itself | No evidence; almost certainly no — the game awards from its own code path. |
| Next-mission unlock from stats alone | **Broken by design** — unlock state is in script globals, not stats (§2). |
| Per-mission "completed" flag to set | **Does not exist** — no such stat in `spstatssetup.xml`. |

## 6. Closest alternatives (since stats alone cannot do it)

1. **Local completion (recommended).** The non-host plays the mission in their
   own game while the host's entities are synced — i.e. the v3 "shared mission"
   as actually playing together, not as a stat push. Their own mission script
   then records the pass in their own save. This is the only mechanism that
   advances story progression for real, and it is already what v2's entity
   sync enables.
2. **Cosmetic-only stat push** (§5) as a companion feature, clearly labelled
   as display-only, for players who care about the pause-menu counters.
3. **Direct achievement award** via `GIVE_ACHIEVEMENT_TO_PLAYER` for milestone
   achievements only, once the index mapping is verified — a platform
   trophy/achievement feature, not story progression.
4. **Save-file editing — out of scope.** An external save editor can flip
   mission flags in SGTA50000, but a SHVDN script cannot do that to a live
   save, and it would require the player to quit, edit, and reload. Do not
   design v3 around it.

## 7. Exact Windows tests needed

Run on Legacy (build 3411/3889), SHVDN3 .188, two players, same StorySync build.

- **T1 — Stat write/read round-trip.** In a scratch SHVDN script (not
  StorySync), call `STAT_GET_INT(Game.GenerateHash("MISSIONS_PASSED"), ...)`,
  then `STAT_SET_INT(hash, value + 1, save: true)`, then `STAT_GET_INT` again
  in the same session and after a save + reload. Settles: the natives work
  from SHVDN3 and the `save` flag persists.
- **T2 — STAT_SAVE persistence.** After T1, call `STAT_SAVE(0, true, 0, 0)`
  (and variants with the stat hash as p0), poll `STAT_SAVE_PENDING()` until
  false, quit to desktop, reload the save, read `MISSIONS_PASSED` again.
  Settles: whether `STAT_SAVE` is needed at all and what its parameters mean
  in SP.
- **T3 — Stats do not unlock / do not award.** Set `PERCENT_STORY_MISSIONS`
  to 69 and `MISSIONS_PASSED` high on a fresh save, save + reload, then check:
  (a) does any later mission trigger become available that was not available
  before? (b) does the "Career Criminal" achievement pop? Settles the core
  claim of §2/§3. Expect (a) no, (b) unknown.
- **T4 — Find the real completion flag.** Open the decompiled scripts
  (Sainan/GTA-V-Decompiled-Scripts) and grep `standard_global_init.c` and one
  mission script (e.g. `franklin_1`) for the mission-flow globals / the code
  that runs on mission pass; confirm whether any `STAT_GET_INT` gates a
  trigger. Alternative: dump the save with a save editor before/after passing
  one mission and diff which non-stats section changes. Settles the exact
  unlock mechanism.
- **T5 — Achievement award.** In a scratch script, call
  `HAS_ACHIEVEMENT_BEEN_PASSED` then `GIVE_ACHIEVEMENT_TO_PLAYER(id)` for a
  known-safe index (start with an already-earned one to check the call does
  not crash, then a locked low-risk one), and watch for the Steam/Rockstar
  pop. First establish the index→name mapping by grepping the decompiled
  scripts for `GIVE_ACHIEVEMENT_TO_PLAYER` call sites and their constant
  arguments. Settles: does the direct award work on Legacy PC, and which
  index is which achievement.
- **T6 — End-to-end push (only if T1–T3 pass).** Host passes a mission;
  non-host client receives the extended `MissionEnded`, applies the §5 steps,
  and the non-host verifies in the pause menu that the counters moved — and
  confirms the next mission did *not* unlock.

## 8. Sources

- Bundled assembly reflected here:
  `~/workspace/ragecoop-fork/RAGECOOP-V-draythianna/libs/ScriptHookVDotNet3.dll`
  (SHVDN3 3.7.0.188).
- Rockstar's SP stat definitions, `common.rpf/data/spstatssetup.xml`:
  https://pastebin.com/raw/cnzgrjVS
- GTA Wiki, Statistics in GTA V: https://gta.fandom.com/wiki/Statistics_in_GTA_V
- LCPDFR native DB, STATS: https://www.lcpdfr.com/resources/nativedb/index/stats/
  (signatures for `STAT_SET_INT`, `STAT_SAVE`, etc.)
- LCPDFR native DB, PLAYER: https://www.lcpdfr.com/resources/nativedb/index/player/
  (`GIVE_ACHIEVEMENT_TO_PLAYER`, hash `0xBEC7076D64130195`)
- Grove native docs, Players: https://docs.grove.mp/natives/client/Players
  (`giveAchievementToPlayer(achievementId) → bool`)
- Cfx EmmyLua mirror, PLAYER.lua (NativeDB comment "Achievements from 0-57…"):
  https://gitlab.madelew.com/wmade/cfx-EmmyLua/-/blob/dd68f2e0e077f349de645766056acddab0ad1fb7/src/main/resources/std/CfxLua54/natives/PLAYER.lua
- GTA V autosplitter (mission ids from decompiled `standard_global_init.c`):
  https://raw.githubusercontent.com/TheStonedTurtle/GTAV-AutoSplitter/master/GTAV-Auto-Splitter.asl

## 9. Gaps / things not established

- A GitHub fetch of `Sainan/GTA-V-Decompiled-Scripts/.../standard_global_init.c`
  failed with a network error in this session and was not retried (per
  instruction); the exact mission-flow globals are therefore unverified — see
  test T4 for the method that settles it.
- `STAT_SAVE`'s parameter meanings in single-player are undocumented in every
  source found; test T2 settles it.
- The achievement index→name mapping (0–57 base game, more after update 1.29)
  is unverified; test T5 settles it.
- No claim is made about Enhanced (different build, out of scope for v2/v3).
