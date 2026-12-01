# Research D — armenian1 ("Franklin and Lamar") deep dive

**Goal:** answer, from the decompiled scripts themselves, how `armenian1` works,
what it spawns and where, what can be relocated, how it tracks progress, and what
it writes on pass/fail — so StorySync can run a **second, independent, fully-live
instance** of the mission on the non-host's game with offsets instead of ghost mode.

**Sources (local clones, greppable):**
- `~/workspace/ragecoop-fork/StorySync/research/gta-scripts/decompiled_scripts/armenian1.c`
  (132,216 lines; sparse clone of `calamity-inc/GTA-V-Decompiled-Scripts`, branch
  `senpai`; the `Sainan` org URL in the brief now redirects to `calamity-inc` and the
  old `master` branch / repo-root layout is gone — files live under `decompiled_scripts/`).
- `family1.c` (128,073 lines) and `jewelry_heist.c` (141,987 lines) cloned alongside;
  only grep-level counts were taken for those two (see §8).
- All line numbers below are into `armenian1.c` in that clone.

**Claim tags:** VERIFIED = read in the decompiled script (file + line cited);
SOURCED-WEB = from a URL; UNVERIFIED = inference / gameplay knowledge, not in the
script text; NEEDS-WINDOWS-TEST = can only be settled in-game on the RAGECOOP build.

---

## 1. How armenian1 works, end to end (VERIFIED)

### Entry
- `__EntryFunction__` (line 596) initialises ~300 locals, hard-codes the mission's
  coordinate table (`Local_2720` … `Local_2768`), anim-dict / cutscene names
  (`sLocal_2771 = "mattarmenian"`, `sLocal_2772 = "armenian_1_int"`,
  `sLocal_2773 = "armenian_1_mcs_1"`, `sLocal_2774 = "arm_1_mcs_2_concat"`), and
  model hashes (`iLocal_2931 = joaat("ninef2")`, `iLocal_2932 = joaat("rapidgt2")`,
  `iLocal_2933 = joaat("manana")`, plus `s_m_m_armoured_01`, `s_m_m_security_01`,
  beach-ped models, `jetmax`, `marquis`).
- Line 736: `MISC::SET_MISSION_FLAG(true);` — the only `SET_MISSION_FLAG` in the
  file. The script sets the mission flag itself; a second instance does the same.
- Line 737–744: if `PLAYER::HAS_FORCE_CLEANUP_OCCURRED(3)` (i.e. this is a
  restart after a fail), it runs the fail-cleanup path (`func_977()`), sets
  `iLocal_3153 = 1`, `Global_97486 = 3`, and calls `func_969()` (cleanup).
- `func_954()` (line 129362) does mission setup: registers the "ARM1" text,
  registers Franklin's blip, stores the two repo cars' **home positions**
  (`Local_3065[0].f_2 = {-1878.579, -579.5922, 10.777}`, heading 320.3026;
  `Local_3065[1].f_2 = {-1881.198, -577.008, 10.769}`, heading 319.7534),
  assigns the cars' vehicle-recording ids (`.f_6 = 1` and `2`), suppresses the
  repo-car models from ambient traffic
  (`VEHICLE::SET_VEHICLE_MODEL_IS_SUPPRESSED(joaat("ninef2"), true)` etc.),
  sets clock to 08:00, and adds a scenario-blocking area at the dealership.
- Restart handling (lines 752–790): `func_953()` checks `Global_102486 == 10 ||
  Global_102486 == 9` (fail/restart states); `func_952()` returns
  `Global_102486.f_2` as the checkpoint index, and `func_951(checkpoint, …)`
  jumps straight into a mid-mission stage. See §4.

### The stage machine
The main loop (lines ~800–1002) dispatches on **`iLocal_3152`** (0–11), one
function per stage. Stages advance monotonically (each stage function assigns the
next value):

| Stage | Function | Line | What happens |
|---|---|---|---|
| 0 | `func_559` | 55654 | Intro. Player teleported to Vespucci Beach `(-1907.35, -577.2352, 19.1223)`, heading 136.97; traffic/ped budgets set to 0; intro cutscene `armenian_1_int` requested; → 1 (line 55978) |
| 1 | `func_557` | 55054 | Repo lot, beach. Spawns Lamar (`func_293(Local_2744, …)`) and the two repo cars at their home positions (`func_386/385` with `Local_3065[].f_2`); player chooses a car (`iLocal_2631` = player's car, `iLocal_2632` = Lamar's, lines 55347–55361); objective `AR1_CHOOSE` / `AR1_WAIT`; → 2 (line 55619) |
| 2 | `func_555` | 54478 | Get-in / drive-off. Requests the cars' vehicle recordings (`mattarmenian` ids 1 and 2), snaps cars to home positions (`SET_ENTITY_COORDS(Local_3065[0], Local_3065[0].f_2, …)` lines 54682/54691); objectives `AR1_PARK`, `AR1_CHASE`; → 3 (line 55025) |
| 3–4 | `func_459` | 46296 | The chase / drive to the dealership. Re-spawns repo cars at beach if missing (lines 46357–58), teleports player's car to chase mid-point `(-1153.198, -875.2174, 10.6185)` (lines 46384/46416), spawns beach ped, runs the recorded-path chase (recordings 330–333, 993, tanker — see §2); → 4 (line 46695), → 5 (line 47874) |
| 5 | `func_431` | 44877 | Cops join. Spawns `police3` at `(7.542, -578.0831, 36.6983)`, heading 336.27 (line 44995) with 2× `s_m_y_cop_01`; requests recordings `iLocal_2633/2634/2635` + 300; objective `AR1_GOGARAGE`; → 6 (line 45589) |
| 6 | `func_414` | 42111 | Lose the cops / arrive at dealership. Player teleported to `(35.2234, -646.9493, 30.6292)` on restart; spawns a second `police3` at `(87.5619, -588.9714, 30.599)`, heading 160.20 (line 42160); recording 300; → 7 (line 42586) |
| 7 | `func_409` | 41693 | Dealership approach. Density multiplier forced to 0; re-spawns repo cars at dealership coords `(34.0424, -638.7692)` / `(44.0424, -638.7692)` if missing; teleports cars to showroom slots `Local_2762` / `Local_2765`; → 8 (line 42029) |
| 8 | `func_405` | 41360 | Park in the showroom / set up the dealership cutscene; → 9 (line 41636) |
| 9 | `func_390` | 40921 | Dealership cutscene `armenian_1_mcs_1` (`REQUEST_CUTSCENE(sLocal_2773, 8)`). Lamar + Simeon + Jimmy placed at showroom coords; player's car teleported to `Local_2762`; → 10 (line 41099) |
| 10 | `func_299` | 36984 | Lead-out. Synchronised scene for Simeon (`_leadout_simeon`) and Jimmy (`_leadout_jimmy`) at `(-39.546, -1092.79, 25.422)`; Lamar gets in Franklin's car (`TASK::TASK_ENTER_VEHICLE(Local_2954.f_0, iLocal_2792, 40000, …)`, line 37101); drive-home objective `AR1_HOME` / `AR1_WAIT`; on completion deletes both repo cars (`func_375(…, 1)`, lines 37647–48); → 11 (line 37673) |
| 11 | `func_2` | 1044 | Outro. Player + Lamar teleported to Franklin's house `(-13.9541, -1446.656, 30.5515)`; outro cutscene `arm_1_mcs_2_concat`; on cutscene end calls `func_4(0)` = **mission pass** (see §5) |

### Cutscenes (VERIFIED)
Three, all requested with `CUTSCENE::REQUEST_CUTSCENE(name, 8)` + `START_CUTSCENE(8)`:
`armenian_1_int` (stage 0), `armenian_1_mcs_1` (stage 9), `arm_1_mcs_2_concat`
(stage 11). During each, player control is forced off
(`PLAYER::SET_PLAYER_CONTROL(…, false, …)`), the player is teleported by
`SET_ENTITY_COORDS`, and mission entities are registered into the cutscene
(e.g. line 40988: `CUTSCENE::REGISTER_ENTITY_FOR_CUTSCENE(Local_2954.f_0, "Lamar", 0, 0, 0)`).
Cutscene skip is handled (`CUTSCENE::WAS_CUTSCENE_SKIPPED()` → jump to
`iLocal_3153 = 3`, func_2 lines ~1150–1160).

### Objectives / blips / markers (VERIFIED)
Objectives are shown via `func_57("AR1_…")` help text and `func_329("AR1_…")`
objective text, e.g. `AR1_CHOOSE`, `AR1_WAIT`, `AR1_CHASE`, `AR1_PARK`,
`AR1_GOGARAGE`, `AR1_HOME`, `AR1_VIEWSTATS`. Blips are created by `func_50`
(e.g. func_2 line ~1230: house blip at `(-14.3803, -1438.514, 30.1015)`,
sprite 40). There is **no native that exposes the current objective** — the
objective strings are local calls; a second instance shows its own objectives
locally. This confirms the prior finding: objectives cannot be relayed live;
each instance displays its own.

### Fail monitoring (VERIFIED, main loop lines ~830–900)
Every tick the main loop checks, and calls `func_888(code)` (the fail handler,
line 125242) on:
- Lamar injured → code 1 (`AR1_FAILBUDDY`); Simeon injured → 19
  (`AR1_FAILSIMDEAD`); Jimmy injured → 20 (`AR1_FAILJIMDEAD`)
- Either repo car undriveable → codes 2/3/4 (`AR1_FAILCAR` / `AR1_FAILCAR2` /
  `AR1_FAILCARS`); Franklin's car destroyed → 6 (`CMN_GENDEST`)
- Car stuck / lost / left / cops / damage / showroom fails → codes 5, 7–18, 21, 22
  (`AR1_FAILLOST`, `AR1_STUCK`, `AR1_FRANSTUCK`, `AR1_FAILLEFT`, `AR1_FAILCOPS`,
  `AR1_FAILDAM`, `AR1_FAILDAMAF`, `AR1_FAILCARLEF`, `AR1_FAILSHOW1–5`,
  `AR1_FAILDAM2`, `AR1_FCOPSDEAL`)

---

## 2. Spawn inventory — what the script creates, and where

Coordinates are **fixed world literals** unless marked "relative". The script
teleports the key entities repeatedly with `SET_ENTITY_COORDS`, so "spawn
coords" are only the *initial* placement — the script moves them afterwards.

### Vehicles

| # | Handle | Model | Spawn coords (x, y, z / heading) | Created by | Notes |
|---|---|---|---|---|---|
| V1 | `Local_3065[0]` | `ninef2` (Obey 9F Cabrio), white (colours 111,111), plate `5912FL34`, health 2000, strong axles, no tyre burst | Dealership `(34.0424, -638.7692, 30.6252)`, hdg 0 — stages 7/9/10; **or** beach home `(-1878.579, -579.5922, 10.777)`, hdg 320.30 — stages 1/2/3/4 | `func_386` (line 40799; called e.g. lines 37031, 40954, 42144, 46357, 54506, 55085) | One of the two repo cars. Player's or Lamar's depending on choice (`iLocal_2631`/`2632`). Teleported by script at stage boundaries (e.g. lines 42188, 46384, 54682, 54972). Deleted at end of stage 10 (`func_375(…,1)`, lines 37647–48). |
| V2 | `Local_3065[1]` | `rapidgt2` (Dewbauchee Rapid GT), colours 28,28, plate `2603AM56`, health 2000 | Dealership `(44.0424, -638.7692, 30.6252)`, hdg 0; **or** beach home `(-1881.198, -577.008, 10.769)`, hdg 319.75 | `func_385` (line 40765; called lines 37030, 40954, 42145, 46358, 54506, 55085) | Other repo car. Same teleport/delete behaviour as V1. |
| V3 | `iLocal_2792` | Franklin's personal car — model via `func_291(1, 1)` → generic vehicle table `func_289` (**model hash NOT resolvable from this file alone — UNVERIFIED**; gameplay: white Bravado Buffalo) | Dealership `Local_2735 = (-16.1017, -1079.592, 25.6721)`, hdg 123.744; or Franklin's house `Local_2753 = (-24.9598, -1437.647, 29.6552)` (stage 11) | `func_193` (line 31773) → `func_194` | Lamar is tasked into this car (stage 10, line 37101; stage 11, func_2). Script teleports it (e.g. func_2: `SET_ENTITY_COORDS(iLocal_2792, -25.169, -1427.966, 29.6567)`). |
| V4–V7 | `iLocal_2796[0..3]` | `ninef`, `bjxl`, `ninef`, `bjxl` (showroom dressing) | `(-49.9, -1094.7, 26.1366, hdg 96.86)`, `(-46.5, -1097.5, 26.35, hdg 108.81)`, `(-41.7, -1099.5, 26.0304, hdg 137.61)`, `(-36.8, -1101.2, 26.0912, hdg 151.73)` — all inside Simeon's showroom | `func_387` (lines 40846–40859) | Static dressing; frozen (`SET_ENTITY_SHOULD_FREEZE_WAITING_ON_COLLISION`). |
| V8 | `iLocal_2801[0]` | `blista` | `(-8.6907, -1082.098, 25.6721)`, hdg 128.83, outside showroom | `func_388` (line 40892) | Static dressing. |
| V9 | `iLocal_2790` | `police3` (+ 2× `s_m_y_cop_01` inside, see P4) | Stage 5: `(7.542, -578.0831, 36.6983)`, hdg 336.27 (line 44995). Stage 6: `(87.5619, -588.9714, 30.599)`, hdg 160.20 (line 42160) | `func_431` / `func_414` | Police chase car; driven by recording 300 (`mattarmenian`). |
| V10 | `iLocal_2795` | `tanker` (trailer) | **Relative:** `GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS(iLocal_2411[15], 0, -10, 0)` — 10 m behind chase vehicle 15, then `ATTACH_VEHICLE_TO_TRAILER` | `func_501` (line 49291) | Chase-set piece; position derives from another entity, not a literal. |
| V11 | `iLocal_2411[0..15]` | Chase-traffic vehicles (models from table `iLocal_2219[]`, coords from `Local_1926[]`) | Array-driven, literal coords in `Local_1926` (not individually extracted) | `func_517` (line 51249) | Vehicles following recordings 330–333 / 993; the on-rails chase traffic. |
| V12 | `iLocal_2395[]`, `iLocal_2261[]` | Traffic vehicles (models `iLocal_2203[]` / `iLocal_2085[]`, coords `Local_1880[]` / `Local_1528[]`) | Array-driven literals | `func_517`-area helpers (lines 51984, 52215) | More chase/ambient traffic. |
| V13 | `iLocal_2803[]` | Vehicles with a ped driver inside (see P9) | Via `func_570` params (line 56880) | `func_570` | Ambient traffic helper. |
| V14 | `iLocal_2825` | `jetmax` (boat) | `(-1657.1, -1174, 0.5)`, hdg 91.6 — Del Perro pier water | `func_562` (line 56323) | Beach ambience; ped inside (P10). |
| — | (generic) | Models from `Global_114963.f_2370.f_539.f_2407` | Via generic helper params | lines 31840, 31926, 32013 | Generic "spawn mission vehicle" helper shared with other scripts, not armenian1-specific. Not counted as mission spawns. |

### Peds

| # | Handle | Model | Spawn coords (x, y, z / heading) | Created by | Notes |
|---|---|---|---|---|---|
| P1 | `Local_2954.f_0` | **Lamar** — model index 19 → `Global_2349[19]`; `func_295` special-cases `joaat("ig_lamardavis")` (line 36894), so index 19 is almost certainly `ig_lamardavis` (**UNVERIFIED** as a hash — the table lives in globals, not this file) | Showroom `Local_2741 = (-42, -1095.5, 25.43)`, hdg −87.9; beach `Local_2744 = (-1899.216, -593.5246, 10.8973)`; Franklin's house `(-17.8292, -1458.012, 29.4598)` (stage 11) | `func_293` (line 36806, via `func_295`) | **The** critical ped. Blip "LAMAR". Given `TASK_ENTER_VEHICLE` into V3 then the repo car; registered into cutscenes as "Lamar"; fail if injured (`AR1_FAILBUDDY`). Teleported by script at every stage boundary (`SET_ENTITY_COORDS(Local_2954.f_0, Local_2741, …)` lines 37088, 41079, 41133). |
| P2 | `Local_2959.f_0` | **Simeon** — model index 18 → `Global_2349[18]` (**UNVERIFIED** hash; gameplay: `ig_simeonyetarian`) | Showroom `Local_2759 = (-43.98, -1095.47, 25.41)`, hdg −160.9 | `func_381` (line 40677, via `func_295`) | Showroom only. Fail if injured (`AR1_FAILSIMDEAD`). Synchronised scene `_leadout_simeon` (stage 10). |
| P3 | `Local_2964.f_0` | **Jimmy** — model index 14 → `Global_2349[14]` (**UNVERIFIED** hash; gameplay: `ig_jimmydesanta`) | Showroom `Local_2756 = (-42.95, -1097.3, 25.41)`, hdg 17.3 | `func_384` (line ~40730, via `func_295`) | Showroom only. Fail if injured (`AR1_FAILJIMDEAD`). Synchronised scene `_leadout_jimmy` (stage 10). |
| P4 | `iLocal_2828[0..1]` | `s_m_y_cop_01` ×2 | **Inside V9** (`CREATE_PED_INSIDE_VEHICLE`, driver + passenger) | lines 42166–70, 44998–45001 | Police chase crew. |
| P5 | `iLocal_2832` | `a_m_y_beach_02` | `(-1886.833, -579.0045, 10.8163)`, hdg 315.06 — in the beach repo lot | lines 46372 (`func_459`), 54542 (`func_555`) | Beach ped standing by the repo cars. |
| P6 | `Local_3049.f_0` | `s_m_m_armoured_01` | `(-73.6282, -676.848, 32.9306)`, hdg 69.26 | line 50060 | Security guard on the chase route (exact role not fully determined). |
| P7 | `Local_2969[]`, `Local_2990[]`, `Local_3006[]`, `Local_3054[]` | Ped arrays (models from tables) | `Local_3006` entries e.g. `(19.3756, -730.0198, -1161.135)` — note z ≈ −1161, i.e. an interior far below the map (cutscene/movie interior); others array-driven | lines 49498, 49677, 49854, 49944–64 | Chase/movie-extra peds. Roles not individually resolved — see §7 gaps. |
| P8 | `iLocal_2845[0..7]` | `a_m_y_beachvesp_01`, `a_f_y_hipster_02`, `a_f_y_fitness_02`, `a_m_y_beach_01`… | Del Perro Beach, e.g. `(-1773.272, -707.4338, 9.7757)`, `(-1809.953, -683.1652, 9.4015)`, `(-1827.309, -660.8422, 9.9164)` | `func_562` (lines 56537–93) | Ambient beach peds near the repo lot. |
| P9 | `iLocal_2845[]` (via `func_570`) | Ped inside `iLocal_2803[]` vehicles | Via params | line 56884 | Ambient drivers. |
| P10 | `iLocal_2833` | `a_m_y_beach_01` | Inside V14 (`jetmax`) | line 56324 | Boat driver. |

### Objects (cutscene props, fixed coords)
- `iLocal_2884` `p_cs_shirt_01_s` at `(-11.7, -1439.255, 30.099)`; `iLocal_2885`
  `prop_ld_health_pack` at `(-17.92, -1436.34, 30.2033)`; `iLocal_2886[0/1]`
  wardrobe doors at `(-12.7/-10.7, -1439.255, 20.099)` — all Franklin's-house
  interior, outro cutscene only (func_2). Trivially duplicable; fixed to the
  interior, moving them would break the cutscene framing.

### Which spawns stack if both games run armenian1?
**VERIFIED:** every fixed-coordinate spawn above (V1, V2, V4–V9, P1–P3, P5, P6,
P8, P10, and the objects) is created at the **same literal coordinates in both
instances** — two `ninef2`s at `(34.0424, -638.7692, 30.6252)`, two Lamars at
`(-42, -1095.5, 25.43)`, two Simeons, two Jimmys, etc. The only relative spawn
is V10 (tanker, 10 m behind a chase vehicle — it stacks only if the chase
vehicles stack, which they do, since they follow identical recordings).
The two repo cars also share the same number plates (`5912FL34`, `2603AM56`).

---

## 3. What can be relocated after spawn, and what cannot?

Judgement per entity (VERIFIED spawn/task facts + reasoning; the "safe?" column
is the deliverable's assessment, tag accordingly):

| Entity | Safe to offset? | Why |
|---|---|---|
| V1/V2 repo cars (`ninef2` / `rapidgt2`) | **YES, with a catch** — offset at creation AND re-apply continuously | The user permits duplicates. The cars are plain drivable vehicles; nothing in the script reads their absolute position except (a) stage-transition teleports that **overwrite** any mod-applied offset (`SET_ENTITY_COORDS` at lines 42188/42193, 45245, 45514/45519, 46384/46416, 54682/54691, 54972/54977, 55118/55159), and (b) proximity checks (e.g. `func_418` "get in car" checks at line 42314, `func_320` at 37210). A one-time move is undone at the next teleport. The offset must be **re-applied every tick** (or the script's teleport destinations must be shadowed), OR applied as a lateral offset the script's own proximity checks tolerate (a few metres — the "get in" radius is ~2 m per `func_418`/`func_320` params `0.001f, 0.001f, 2f`). Recommended: offset **perpendicular to the road / sideways**, ~4–6 m, re-applied per-frame after the script's teleports. NEEDS-WINDOWS-TEST for the exact radius the script tolerates. |
| V3 Franklin's car | **YES, same catch as V1/V2** | Same teleport-overwrite behaviour (func_2 teleports it to `(-25.169, -1427.966, 29.6567)`). Lamar is tasked to enter it, so the offset must keep the car reachable by Lamar's `TASK_ENTER_VEHICLE` (40 s timeout, line 37101) — a few metres is fine, across the map is not. |
| V9 police car + P4 cops | **YES (low value)** | Recording-driven (recording 300); its path is fixed. Offsetting it laterally would desync it from its recording path — the recording will steer it back. Best left alone; two police cars on the same recording will stack, but they are transient chase dressing and the player is expected to lose them. Alternatively suppress the non-host's police spawn — but the script creates it unconditionally; a mod cannot prevent a script-internal `CREATE_VEHICLE`. **NEEDS-WINDOWS-TEST:** whether RAGECOOP even syncs the second instance's police car (see §6). |
| V10 tanker | **NO (don't touch)** | Position is derived from chase vehicle 15 (`GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS(…, 0, -10, 0)`) and then attached as a trailer. Moving it breaks the attach; moving the parent breaks the recording. Leave it. |
| V11/V12 chase traffic | **NO** | Recording-driven (330–333, 993). Their whole point is to follow pre-recorded paths in world coordinates. Offsetting them breaks the chase choreography. They are also the least harmful duplicates — they exist to be driven past. |
| V4–V8 showroom dressing | **NO (no need)** | Static, frozen, inside an interior the player only walks through in cutscene. Two overlapping `blista`s in a showroom are invisible in practice. |
| V14 boat + P10 | **NO (no need)** | Ambient, far from the action (Del Perro pier water). |
| P1 Lamar | **NO — do not offset** | The most position-sensitive ped in the mission. The script teleports him at every stage boundary (`SET_ENTITY_COORDS(Local_2954.f_0, …)`), tasks him into specific vehicles (`TASK_ENTER_VEHICLE` with 20–40 s timeouts), registers him into cutscenes by name, and gives him synchronised scenes. Any offset is overwritten at the next stage transition anyway, and during a stage he must be within arm's reach of the player/car. **Two Lamars standing in the same spot is the core duplication problem for peds** — it cannot be solved by offsetting. It must be solved at the sync layer (see §6): e.g. the non-host's Lamar is the one that matters locally, and RAGECOOP must not merge the two games' Lamars into one visible ped. NEEDS-WINDOWS-TEST. |
| P2 Simeon, P3 Jimmy | **NO (no need / cannot)** | Showroom-only, synchronised-scene actors, teleported by the script, fail the mission if injured. They exist for ~1 minute of cutscene + lead-out. Leave them. |
| P5 beach ped, P6 guard, P8 beach peds | **YES (trivially, but pointless)** | Ambient; a few metres either way changes nothing. Not worth the effort. |
| P7 arrays | **UNVERIFIED** | Roles not individually resolved; leave alone. |

**Bottom line:** only the two repo cars (+ Franklin's car) are worth offsetting,
and the offset must be **persistent (re-applied per tick)** because the script
teleports them at stage boundaries. Everything else is either recording-driven
(cannot be moved without breaking the choreography), cutscene-registered
(cannot be moved), or harmless to duplicate.

---

## 4. How the script tracks progress / stage

**VERIFIED:**
- **Primary stage:** local `iLocal_3152` (0–11), initialised to 0 at line 571,
  dispatched in the main loop's `switch` (lines ~930–1000), advanced by direct
  assignment inside each stage function (lines 55978, 55619, 55025, 46695,
  47874, 45589, 42586, 42029, 41636, 41099, 37673). It is a **script local** —
  a SHVDN mod **cannot read or write another script's locals**. There is no
  way to force a running instance to a stage from outside.
- **Sub-state:** local `iLocal_3153` (0–4) is the per-stage phase machine
  (0 = run, 1 = cutscene playing, 2 = cutscene done/pass, 3 = cutscene skipped,
  4 = **restart-from-checkpoint setup**). `iLocal_3153 == 4` is the re-entry
  path every stage function implements: teleport the player to the stage's
  start coords, re-spawn all entities, then set `iLocal_3153 = 0`.
- **Car choice:** locals `iLocal_2631` (player's car) / `iLocal_2632` (Lamar's
  car), with `func_389()` keeping them distinct; the choice is persisted in
  **global `Global_98895`** and re-read on restart (line 40909:
  `iLocal_2631 = Global_98895`). A mod **can** write this global before the
  choice point to bias which car the player gets.
- **External state the script reads (mod-influenceable globals):**
  - `Global_102486` — mission flow state. `9`/`10` = failed / awaiting
    restart; `.f_2` = checkpoint index (`func_952`, lines 129344–129362).
    After a fail the game sets this, and the next start of `armenian1`
    resumes at the checkpoint. **This is the game's own re-sync mechanism.**
  - `Global_96638` — selects the checkpoint variant (lines 758–790).
  - `Global_97486` — mission status: set to `1` when the outro cutscene
    starts (func_2, `if (!func_61(0)) { Global_97486 = 1; }`), set to `3` on
    fail/restart paths (lines 742, 131674-area in `func_969`). Readable by a
    mod as a pass/fail signal.
  - `Global_93213[]` — mission-slot table (7 slots × 5 fields). Bit 2 of
    `.f_1` = mission active (found by `func_6`, lines 1541–1558); bit 4 =
    passed; bit 5 = failed. `func_5`/`func_892`/`func_977` read and write it.
  - `Global_114963.f_9094` — story-progression struct (mission unlock bits,
    `f_99.f_219[]` flags set by `func_8`).
  - `Global_80608.f_109[]` — mission-id table; `Global_80602`/`Global_80603`
    = last-completed mission id + game timer (set by `func_5`).
- **Checkpoints (named restart points, VERIFIED in `func_951`, lines
  129316–129342):** `CHOOSE_CAR` (stage < 4), `CHASE_MID_POINT` (stages 4–5),
  `LOSE_COPS` (stages 6–9), `GO_TO_HOUSE` (stage ≥ 10). `func_951` sets
  `iLocal_3152`, `iLocal_3153 = 4`, calls `func_969()` (cleanup), and shows the
  checkpoint prompt via `func_903`.
- **What a mod can actually influence:** globals (`Global_102486`,
  `Global_98895`, `Global_97486` — all readable/writable from SHVDN via the
  global pool), entities (move/teleport/delete mission cars and peds), and the
  script's lifecycle (`START_NEW_SCRIPT` / `TERMINATE_ALL_SCRIPTS_WITH_THIS_NAME`
  — already verified natives). What it **cannot** do: write `iLocal_3152`, read
  the current objective, or read the host's stage. Stage sync therefore has to
  be: (a) RAGECOOP custom packets carrying the host's stage, plus (b) the
  **checkpoint-restart mechanism** (`Global_102486` + terminate + restart) to
  pull a lagging instance forward, or (c) driving the lagging instance forward
  through its own triggers (player drives into the marker). (a)+(b) is the only
  verified-in-script lever; (c) is gameplay, not code.

---

## 5. Pass / fail, concretely

### Fail — `func_888(code)` (line 125242, VERIFIED)
1. Clears prints/help, runs `func_301()`/`func_900()`/`func_15(5, 0)` (clears the
   save-house bit), unfreezes the repo cars, makes Simeon/Jimmy flee.
2. Maps the code to a fail string (`AR1_FAILCAR`, `AR1_FAILBUDDY`,
   `AR1_FAILSIMDEAD`, `AR1_FAILJIMDEAD`, `AR1_FAILCOPS`, … — full list in §1).
3. `func_891()` → `func_892(0)` → if the mission slot is active, sets **bit 5
   (failed)** in `Global_93213[slot].f_1` and `Global_102522 = 0`; `func_893()`
   runs the fail bookkeeping (`START_FIRING_AMNESTY`, `SPECIAL_ABILITY_CHARGE_ON_MISSION_FAILED`,
   mission-stats update via `func_894`/`func_897`, fail counter
   `Global_114963.f_9094.f_330[mission].f_1++`).
4. Waits for the fail screen to be acknowledged (`func_890()`: `Global_4` or
   `Global_102486 == 7 || 8`), then calls `func_969()` (cleanup). The game
   then offers retry from the last checkpoint via the `Global_102486` path (§4).
- `func_977()` (line 132178) is the same bit-5 marking used on force-cleanup
  (called from the entry point when `HAS_FORCE_CLEANUP_OCCURRED(3)`).

### Pass — `func_4(0)` (line 1470, VERIFIED), called from stage 11 (`func_2`)
when the outro cutscene finishes:
1. `func_15(5, 1)` — sets bit 0 of `Global_114963.f_7236[5]` and calls
   `MISC::SET_SAVE_HOUSE(Global_97499[5].f_8, true, true)` — unlocks Franklin's
   house as a save point (plus `func_16`/`func_17`/`func_19`/`func_21` flag
   updates).
2. `func_12(2, 1)` — sets `Global_79127[2] = 1` (mission-related unlock flag;
   `func_13`/`func_14` manage the underlying bits).
3. `PLAYER::SPECIAL_ABILITY_UNLOCK(func_9(1), 0)` — **unlocks Franklin's
   special ability** (driving focus). This is a permanent character unlock.
4. `func_8(6, 0, 1)` — sets bit 0 of `Global_114963.f_9094.f_99.f_219[6]`
   (story-progression flag).
5. `func_5(0, 0)` (line 1494) — the mission-pass record: finds the active
   mission slot via `func_6()` (bit 2 set), sets **bit 4 (passed)** in
   `Global_93213[slot].f_1`, sets bit 1 of `Global_80586`, and writes
   `Global_80602 = <mission id>` / `Global_80603 = GET_GAME_TIMER()`.
6. `func_969()` (line 131674) — full cleanup: restores traffic/ped budgets,
   wanted level, radio, camera, unpins interiors, removes navmesh blocks,
   un-suppresses the repo-car models, deletes/as-no-longer-needed all mission
   entities (`func_971/972/973`), then `SCRIPT::TERMINATE_THIS_THREAD()`.
   (If `iLocal_3153 == 4` it takes the restart branch instead and does **not**
   terminate.)
- Note: **no `STAT_SET_INT` for mission completion** exists in this file's pass
  path (the 6 `STAT_SET_INT` hits are in generic helpers: `sp_unlock_exclus_content`,
  parachute tints, `clo_stored_initial`). Mission completion is recorded in
  **globals** (`Global_93213` bit 4, `Global_80586`, `Global_80602/80603`),
  not in stats. This corroborates the prior finding that stats alone cannot
  push real completion — but it also means **each instance genuinely completes
  the mission in its own game**: the non-host's instance writes its own
  passed-bit, unlocks its own ability and save house. "Real progression" for
  armenian1 = the five writes above, all local to the completing game.

---

## 6. Implications for full integration (assessment, not script text)

1. **The duplication problem is real and total.** Every fixed spawn stacks.
   The repo cars are the only entities worth offsetting, and the offset must be
   re-applied per tick because the script teleports them at stage boundaries.
2. **Cutscenes are the hardest blocker.** Three full-screen cutscenes freeze
   the player, teleport the player, and register entities by name. If both
   players trigger the intro cutscene at slightly different times, both are
   frozen and teleported independently — the games diverge from the first
   minute. NEEDS-WINDOWS-TEST: whether two clients can play `armenian_1_int`
   concurrently, and what RAGECOOP does to a cutscene-registered ped that
   another client also registered.
3. **The chase is on rails — which helps.** Lamar's car and the chase traffic
   follow pre-recorded paths (`mattarmenian` recordings 1, 2, 300, 330–333,
   993). Deterministic paths mean the two instances' chases are identical
   *except* for the player's own driving. If both players drive the same car
   choice, the chase plays out the same in both games; the only divergence is
   player input. The recording system is therefore a **sync asset**, not just a
   problem — but it also means the non-host's Lamar-car cannot be offset
   (it follows its recording).
4. **Car choice must be agreed.** `Global_98895` persists the player's pick.
   If host picks `ninef2` and non-host picks `rapidgt2`, the instances run
   different choreography (different recordings per car). The mod should force
   the same choice on both games (write `Global_98895` before stage 1's choice
   point) or accept divergence. VERIFIED that the global is read on restart
   (line 40909); NEEDS-WINDOWS-TEST that writing it pre-choice works.
5. **Stage sync has exactly one verified lever: checkpoint restart.**
   `iLocal_3152` is unreachable from a mod. The workable pattern is:
   host broadcasts its stage (RAGECOOP custom packet) → if the non-host is
   behind by more than one checkpoint, terminate `armenian1` on the non-host,
   set `Global_102486 = 10` / `.f_2 = <checkpoint>` (the game's own retry
   values), and `START_NEW_SCRIPT("armenian1")` — the script resumes at the
   checkpoint via `func_951`. This is how the game itself implements retry, so
   it is the lowest-risk re-sync. Finer-grained sync (same stage, not just same
   checkpoint) is **not** achievable by this lever; it would require the
   lagging player to catch up through normal play.
6. **Fail sync is required.** The main loop fails the mission the instant
   Lamar is injured or a repo car is undriveable *in that game*. If the host's
   Lamar dies but the non-host's doesn't, one instance fails and the other
   continues. The mod must propagate fail: watch `Global_102486` (goes to
   9/10 on fail) or the `Global_93213` bit 5, and fail/restart the other
   instance to match. NEEDS-WINDOWS-TEST for the exact global transitions.
7. **Open question — RAGECOOP's treatment of script-spawned entities
   (NEEDS-WINDOWS-TEST).** Everything in §2 is created by the *mission
   script*, not by the mod. Whether RAGECOOP syncs those entities to the other
   client at all (and if so, whether the two Lamars merge, duplicate, or
   conflict) determines whether offsetting even matters. If RAGECOOP does not
   sync script-created mission entities, the two instances are already
   isolated and the only shared state is the players themselves — in which case
   full integration is nearly free, and the work is stage/cutscene/fail sync
   only. This is the single most important thing to test in-game.

---

## 7. Gaps / not verified

- Model hashes for `Global_2349[14/18/19]` (Jimmy / Simeon / Lamar) and for
  `func_291(1, 1)` (Franklin's car, V3) are **not resolvable from `armenian1.c`
  alone** — the tables live in the game's global pool. The names in §2 for
  P1–P3 and V3 are gameplay-consistent inferences, tagged UNVERIFIED.
- The P7 ped arrays (`Local_2969/2990/3006/3054`) and V11/V12 traffic arrays
  were not individually resolved to model/coords; only their creation sites
  and the `Local_3006` interior coords were read.
- `func_61(0)` (the condition guarding `Global_97486 = 1` in func_2) was not
  traced.
- Whether `Global_102486` transitions to 9/10 immediately on fail, and the
  exact values the game writes for each checkpoint, need a live read
  (NEEDS-WINDOWS-TEST).
- All RAGECOOP-behaviour claims in §6 are NEEDS-WINDOWS-TEST.

---

## 8. Second examples (grep-level only, not deep-read)

- `family1.c` ("Father/Son"): 13 `CREATE_VEHICLE`, 14 `CREATE_PED`,
  1 `SET_MISSION_FLAG`, 13 `STAT_SET_INT`; `__EntryFunction__` at line 3149.
  Same single-flag pattern as armenian1.
- `jewelry_heist.c` ("The Jewel Store Job"): 44 `CREATE_VEHICLE`,
  33 `CREATE_PED`, 1 `SET_MISSION_FLAG`, 15 `STAT_SET_INT`;
  `__EntryFunction__` at line 2162. Larger spawn surface (crew + bikes +
  getaway cars) — expect more stacking, and a multi-stage heist structure
  rather than armenian1's linear chase. Not deep-read; treat as a pointer for
  a follow-up pass, not as findings.

---

## 9. Source note

Repo moved: the brief's `Sainan/GTA-V-Decompiled-Scripts` (master) now lives at
`calamity-inc/GTA-V-Decompiled-Scripts`, default branch `senpai`, scripts under
`decompiled_scripts/`. The SkillzCortar 1.52 fork was not needed — the
calamity-inc clone fetched cleanly. Local sparse clone kept at
`~/workspace/ragecoop-fork/StorySync/research/gta-scripts/` (3 files only) for
follow-up greps by the other research threads.
