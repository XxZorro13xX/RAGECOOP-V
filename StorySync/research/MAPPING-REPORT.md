# GTA V Story-Mission → Script-Name Mapping Report

Date: 2026-12-01
Author: research subagent (StorySync v3 mapping task)
Deliverable for: `~/workspace/ragecoop-fork/StorySync/Shared/MissionScripts.cs`

## 1. Summary

- **77 of 77 autosplitter story missions are now mapped and Verified** in
  `MissionScripts.cs` — every id in the LiveSplit autosplitter's
  `vars.missions` table has a script name, display name, and (where a source
  states it) protagonist(s).
- **61 missions were newly mapped** in this pass (the 61 that were unmapped
  when the task started).
- **2 entries promoted** from LowerConfidence to Verified with proof:
  (41, `franklin1`, Hood Safari) and (43, `lamar1`, The Long Stretch) —
  both confirmed by their intro cutscenes, and their protagonists filled
  from GTA Wiki (Hood Safari: Franklin, Trevor; The Long Stretch:
  Franklin).
- **1 LowerConfidence entry corrected**: (12, `trevor3`, "Trevor Philips
  Industries") was WRONG. The game's registry says id 12 = `chinese1`
  and id 64 = `trevor3`, confirmed by the scripts' intro cutscenes (see
  §4). The table now has (12, `chinese1`, "Trevor Philips Industries",
  "Trevor") and (64, `trevor3`, "Friends Reunited", "Trevor").
- **LowerConfidence is now empty.** No mission was left unmapped because
  of a conflict; the only unmapped story-shaped scripts are ones with no
  autosplitter id at all (see §6).
- **Count correction:** the task brief said 69 autosplitter missions with
  53 unmapped. The autosplitter's `vars.missions` actually contains **77
  entries**, so **61 were unmapped, not 53**. GTA Wiki's "69 story
  missions" counts differently — it excludes prep/split missions such as
  Carbine Rifles, Gauntlet A/B/C, Stingers, Driller, Sidetracked, Paleto
  Score Setup, and Military Hardware.

## 2. Method

The mapping is a join of two authoritative tables on the autosplitter
mission id, plus cross-checks:

1. **The game's own mission registry** — `standard_global_init.c`,
   `func_64()` (lines ~6999–7187) calls `func_66(id, "scriptName",
   "CODE", ...)` for every story mission, writing id → script name into
   `Global_93249`. The first argument IS the autosplitter mission id:
   all 13 previously verified entries agree with it (e.g.
   `func_66(53, "prologue1" ...)`, `func_66(90, "jewelry_heist" ...)`),
   and the ids also agree with the old commit the autosplitter cites
   (`245d1611c36454ccce2e1c047026f817f7f33`).
2. **The autosplitter id → display-name table** — TheStonedTurtle
   GTAV-AutoSplitter `vars.missions` (77 entries, §5).
3. **Cross-checks** — the autosplitter's `vars.cutsceneNames` (intro
   cutscene → display name) was matched against the decompiled mission
   scripts' `REQUEST_CUTSCENE` calls; the autosplitter's
   `vars.noCollectibleStates` and `vars.segmentsStart` give further
   direct script-name → display-name pairs. Where the join was ambiguous
   (approach pairs and prep missions), the mission scripts themselves
   were read (§3.4).

Script names are written lowercase in the table (per `all_script_names.txt`
and the existing table style); script names are case-insensitive for
joaat/`ByScript`. Display names use the autosplitter spellings, except
"Franklin and Lamar" (the existing table's spelling; the autosplitter
uses "Franklin & Lamar").

**Protagonist rule:** the field is the PLAYABLE protagonist(s), following
the existing 13 (e.g. Complications = "Franklin" even though Michael
appears in it as an NPC). It is filled only where a source states the
playable character(s) — Grand Theft Wiki's protagonist table (involvement,
single-protagonist rows only) and GTA Wiki (fandom) mission descriptions
("X must…", "X and Y steal…", explicit "Playable Characters" lists).
Blank (`""`) means unknown or "any protagonist can do this prep" — never
guessed. 13 entries are blank (§5, §7).

## 3. Sources

All fetched 2026-12-01 unless noted.

### 3.1 Primary (the join)

- `https://raw.githubusercontent.com/Sainan/GTA-V-Decompiled-Scripts/master/decompiled_scripts/standard_global_init.c`
  — `func_64`/`func_66` mission registry (master). Also the old commit
  `245d1611c36454ccce2e1c047026f817f7f29f33` of the same file (the commit
  the autosplitter cites) — same ids for every entry checked.
- `https://raw.githubusercontent.com/TheStonedTurtle/GTAV-AutoSplitter/master/GTAV-Auto-Splitter.asl`
  — `vars.missions` (77 ids + display names), `vars.cutsceneNames`,
  `vars.noCollectibleStates`, `vars.segmentsStart`, `vars.endings`.

### 3.2 Decompiled mission scripts read (same repo, `decompiled_scripts/`)

- `trevor3.c` — `REQUEST_CUTSCENE("trevor_drive_int", 8)` (line 19935);
  autosplitter: `trevor_drive_int` = "Start Friends Reunited".
- `chinese1.c` — `REQUEST_CUTSCENE("chinese_1_int", 8)` (line 239035);
  autosplitter: `chinese_1_int` = "Start TPI".
- `trevor4.c` — `func_589("TRV_5_INT", 0)` (line 209682),
  `REPLAY_CHECK_FOR_EVENT_THIS_FRAME("M_HangTen", 0)`; autosplitter:
  `trv_5_int` = "Start Hang Ten".
- `carsteal4.c` — `REQUEST_CUTSCENE("CAR_5_MCS_1", 8)` (lines 224041,
  225784); autosplitter: `car_5_mcs_1` = "Pack Man: Start Packer Drive".
- `agency_heist3a.c` — `AH_3A_MOPPING_STAGE`, `move_p_m_zero_janitor`,
  `AH_3A_GET_TO_FIRETRUCK`, `AH_3A_INFILTRATE_FIB_SCENE` → janitor /
  fire-truck (Covert) approach. `agency_heist3b`'s autosplitter
  cutscenes (`ah_3b_mcs_*`: jump out of heli, start hack, start
  repelling) → Roof approach.
- `docks_heista.c` — `REQUEST_CUTSCENE_WITH_PLAYBACK_LIST("lsdh_2a_int", ...)`
  (line 264711); only generic vehicle-table `cargobob` refs → Freighter.
  `docks_heistb.c` — `LSDH_2B_INT` / `LSDH_2B_MCS_1` cutscenes and
  extensive `submersible` gameplay (`CREATE_VEHICLE(joaat("submersible"), ...)` etc.)
  → Offshore.
- `finale_heist_prepa.c` — spawns a Police Transporter at a fixed
  location: `func_400(372.9868f, -1623.531f, 28.2928f, 321.7075f,
  joaat("policet"))` (line 73912); no "stinger" string, but the
  Police Transporter is the Stingers mission's vehicle (GTA Wiki:
  "Steal a Police Transporter from the South Los Santos police
  station"). → Stingers (78).
- `finale_heist_prepb.c` — `WorkerPedMainGroup` / `GuardMainGroup`
  (construction-site/warehouse crew), `SET_VEHICLE_MODEL_IS_SUPPRESSED(joaat("packer"), true)`,
  mission area (903.1, -1548.8, 29.8) in La Mesa; GTA Wiki: "Steal a
  driller from a warehouse in La Mesa". No "TUNNEL"/"BORING"/"GAUNTLET"
  gameplay strings (the gauntlet hits are generic vehicle-table code).
  → Driller (79).
- `fbi4_prep3.c` — see §6.1 (stays unmapped; no autosplitter id).
- `jewelry_prep1a.c` — `StringCopy(&cLocal_643,
  "JEWEL_STORE_HEIST_SETUP_BUGSTAR_ALARMS", 64)` (line 2745),
  `ADD_RELATIONSHIP_GROUP("BUGSTAR", ...)` (line 30058) → Bugstars
  Equipment (id 87, no autosplitter id — see §6.3).
- `jewelry_prep1b.c` — `JHP1B_STEAL_VAN` / `JHP1B_RTNVAN` /
  `JHP1B_BACK_VAN` labels and `barracks` / `barracks2` (military
  convoy trucks); no "CARBINE"/"carbinerifle" string. → Carbine Rifles
  (89) by the join + elimination: the other two Jewel Store preps are
  positively identified as Bugstars (prep1a) and BZ Gas (prep2a), and
  GTA Wiki describes Carbine Rifles as "Steal some Carbine Rifles from
  the police".
- `jewelry_prep2a.c` — `JHP2A_TAKEBZ`, `JHP2A_RTNBZ`, `JHF_BZD2`,
  `joaat("weapon_bzgas")` (line 30970) → BZ Gas Grenades (id 88, no
  autosplitter id — see §6.3).

### 3.3 Protagonists

- `https://www.grandtheftwiki.com/index.php?title=Missions_in_GTA_V`
  (crawled 2026-04-09) — protagonist Yes/No involvement table. Used
  only for single-protagonist rows (involvement = playability there);
  multi-protagonist rows were NOT taken from this table because it
  counts characters centrally involved, not playable ones (e.g.
  Complications: Michael Yes, Franklin Yes — but the verified table
  says Franklin only, Michael is an NPC in the back seat). Its
  footnote superscripts (No1, No2, "3") were not explained in the
  fetched text; the "3" rows (Trash Truck, Boiler Suits, Masks, Tow
  Truck, Getaway Vehicle, Fire Truck, Military Hardware, Stingers,
  Gauntlet, Driller, Sidetracked) are treated as "any protagonist can
  do this prep" → protagonist blank.
- `https://gta.fandom.com/wiki/Missions_in_GTA_V` — per-mission
  descriptions naming the playable characters (e.g. "Michael, Franklin,
  and Trevor must steal agency funds…", "Trevor must torture Mr. K…",
  "Franklin must find and rescue Michael…"). Also:
  `https://gta.fandom.com/wiki/Hood_Safari` and
  `http://game8.co/games/GTA-5/archives/377736` — "Playable Characters:
  Trevor, Franklin" for Hood Safari.

### 3.4 Cutscene cross-checks (autosplitter `vars.cutsceneNames` vs scripts)

`franklin_1_int` → "Start Hood Safari" (franklin1 = Hood Safari, 41);
`lamar_1_int` → "Start The Long Stretch" (lamar1, 43);
`chinese_2_int` → "Start Crystal Maze" (chinese2, 13);
`family_4_mcs_2` → "Fame or Shame" (family4, 20);
`family_5_mcs_*` → Yoga (family5, 21); `fam_6_mcs_*` → Reuniting the
Family (family6, 22); `fbi_1_int` → "Start Dead Man Walking" (fbi1,
29); `fbi_2_*` → Three's Company (fbi2, 30); `fbi_3_int` → "Start By
the Book" (fbi3, 31); `fbi_5_int` → "Start Monkey Business" (fbi5a,
39); `martin_1_mcs_1` → "Caida Libre" (martin1, 45);
`mic_1_int` → "Start Bury the Hatchet" (michael1, 46);
`mic_2_int` → "Start Fresh Meat" (michael2, 47);
`mic_3_int` → "The Wrap Up: Meet Dave" (michael3, 48);
`mic_4_int` → "Meltdown: Lazlow Cutscene" (michael4, 49);
`sol_1_mcs_2/3` → Mr. Richards (solomon1, 59);
`sol_2_int_alt1` → "Third Way" segment (solomon2 = Ballad of Rocco,
60); `exile_3_int` → "Fresh Meat" segment (exile3 = Derailed, 16);
`ah_1_int` → "Bureau Raid" (agency_heist1 = Cleaning out the Bureau,
66); `car_1_int_concat` → "Deep Inside" segment (carsteal1 = I Fought
The Law, 8); `fam_4_int_alt1` → "Blitz Play" (family4, 20);
`exl_1_mcs_1_p3_b` → "Minor Turbulence: Enter Cargo Jet" (exile1, 14);
`rbhs_mcs_1` → "Paleto Score Setup: Enter Paleto Bay"
(rural_bank_setup, 91); `rbh_2a_mcs_*` → Paleto Score
(rural_bank_heist, 93); `bss_1_mcs_2/3` → "Survey the Score:…"
(finale_heist1, 76); `bs_2a_mcs_*` → "Big Score Subtle:…"
(finale_heist2a = Big Score (Subtle), 84; 2b = Obvious, 85, by
elimination — only two approaches); `ah_1_mcs_1` → "Cleaning the
Bureau: Confront Janitor" (agency_heist1, 66); `ah_3b_mcs_*` →
"Bureau Raid: Jump out of Heli / Start Hack / Start Repelling"
(agency_heist3b = Roof, 70); `trv_5_int` → "Start Hang Ten" (trevor4,
65); `car_5_mcs_1` → "Pack Man: Start Packer Drive" (carsteal4, 11);
`ass_int_2_alt1` → "Start Hotel Assassination" (assassin_valet, 3);
`lsdh_int` → "Start Scouting the Port", `lsdh_2a_int` → "Start
Merryweather Heist". `vars.noCollectibleStates` maps `martin1` →
"Caida Libre", `assassin_valet` → "The Hotel Assassination",
`assassin_hooker` → "The Vice Assassination", `franklin1` → "Hood
Safari", `bs_1_int` → "Begin Surveying the Score" directly.

## 4. The id-12 correction (why the old LowerConfidence entry was wrong)

The old table had (12, `trevor3`, "Trevor Philips Industries"). Two
independent sources say otherwise, and they agree with each other:

- `standard_global_init.c` `func_66`, master AND old commit
  `245d1611`: `func_66(12, "chinese1", ...)` and
  `func_66(64, "trevor3", ...)`.
- The scripts' intro cutscenes: `chinese1.c` requests
  `chinese_1_int`, which the autosplitter labels "Start TPI" and
  `chi_1_mcs_1` "TPI: Arrive at Meth Lab" → chinese1 = Trevor Philips
  Industries (id 12). `trevor3.c` requests `trevor_drive_int`, which
  the autosplitter labels "Start Friends Reunited" and
  `trv_dri_mcs_concat` "Friends Reunited: Look over Los Santos" →
  trevor3 = Friends Reunited (id 64).

The autosplitter's `vars.missions` agrees: id 12 = "Trevor Philips
Industries", id 64 = "Friends Reunited". The old entry had the right
display name and id but the wrong script name (it was presumably
inferred from the script name, not verified).

## 5. Full table (77 Verified)

Blank protagonist = unknown, or "any protagonist can do this prep"
(see §2). Display names are the autosplitter spellings, except
"Franklin and Lamar".

| id | script | display name | protagonist |
|---:|---|---|---|
| 53 | prologue1 | Prologue | Michael, Trevor |
| 0 | armenian1 | Franklin and Lamar | Franklin |
| 1 | armenian2 | Repossession | Franklin |
| 40 | franklin0 | Chop | Franklin |
| 2 | armenian3 | Complications | Franklin |
| 17 | family1 | Father/Son | Michael |
| 19 | family3 | Marriage Counseling | Michael |
| 18 | family2 | Daddy's Little Girl | Michael |
| 44 | lester1 | Friend Request | Michael |
| 86 | jewelry_setup1 | Casing the Jewel Store | Michael |
| 89 | jewelry_prep1b | Carbine Rifles | Michael |
| 90 | jewelry_heist | The Jewel Store Job | Michael, Franklin |
| 41 | franklin1 | Hood Safari | Franklin, Trevor |
| 43 | lamar1 | The Long Stretch | Franklin |
| 62 | trevor1 | Mr. Philips | Trevor |
| 63 | trevor2 | Nervous Ron | Trevor |
| 12 | chinese1 | Trevor Philips Industries | Trevor |
| 13 | chinese2 | Crystal Maze | Trevor |
| 64 | trevor3 | Friends Reunited | Trevor |
| 20 | family4 | Fame or Shame | Michael, Trevor |
| 29 | fbi1 | Dead Man Walking | Michael |
| 30 | fbi2 | Three's Company | Michael, Franklin, Trevor |
| 31 | fbi3 | By The Book | Michael, Trevor |
| 71 | docks_setup | Scouting the Port | Trevor |
| 72 | docks_prep1 | Minisub | Trevor |
| 73 | docks_prep2b | Cargobob (Merryweather Heist) | Trevor |
| 74 | docks_heista | Merryweather Heist (Freighter) | Michael, Franklin, Trevor |
| 75 | docks_heistb | Merryweather Heist (Offshore) | Michael, Franklin, Trevor |
| 21 | family5 | Did Somebody Say Yoga? | Michael |
| 3 | assassin_valet | The Hotel Assassination | Franklin |
| 32 | fbi4_intro | Blitz Play Intro | — |
| 33 | fbi4_prep1 | Garbage Truck | — |
| 34 | fbi4_prep2 | Tow Truck | — |
| 36 | fbi4_prep4 | Masks | — |
| 37 | fbi4_prep5 | Boiler Suits | — |
| 38 | fbi4 | Blitz Play Finale | Michael, Franklin, Trevor |
| 8 | carsteal1 | I Fought The Law | Michael, Franklin, Trevor |
| 9 | carsteal2 | Eye in the Sky | Franklin, Trevor |
| 59 | solomon1 | Mr. Richards | Michael |
| 45 | martin1 | Caida Libre | Michael, Trevor |
| 10 | carsteal3 | Deep Inside | Franklin |
| 14 | exile1 | Minor Turbulence | Trevor |
| 91 | rural_bank_setup | Paleto Score Setup | Michael, Trevor |
| 92 | rural_bank_prep1 | Military Hardware | — |
| 15 | exile2 | Predator | Michael, Franklin, Trevor |
| 93 | rural_bank_heist | Paleto Score | Michael, Franklin, Trevor |
| 16 | exile3 | Derailed | Michael, Trevor |
| 39 | fbi5a | Monkey Business | Michael, Trevor |
| 65 | trevor4 | Hang Ten | Trevor |
| 76 | finale_heist1 | Surveying the Score | Michael, Franklin, Trevor |
| 46 | michael1 | Bury the Hatchet | Trevor |
| 11 | carsteal4 | Pack Man | Franklin, Trevor |
| 47 | michael2 | Fresh Meat | Franklin |
| 66 | agency_heist1 | Cleaning out the Bureau | Michael |
| 67 | agency_heist2 | Architect's Plans | Franklin |
| 68 | agency_prep1 | Fire Truck (Bureau Raid) | — |
| 22 | family6 | Reuniting the Family | Michael |
| 69 | agency_heist3a | Bureau Raid (Covert) | Michael, Franklin |
| 70 | agency_heist3b | Bureau Raid (Roof) | Michael, Franklin |
| 48 | michael3 | The Wrap Up | Michael, Trevor |
| 42 | franklin2 | Lamar Down | Michael, Franklin, Trevor |
| 60 | solomon2 | Ballad of Rocco | Michael |
| 61 | solomon3 | Legal Trouble | Michael |
| 49 | michael4 | Meltdown | Michael |
| 77 | finale_heist2_intro | Big Score Intro | — |
| 78 | finale_heist_prepa | Stingers | — |
| 79 | finale_heist_prepb | Driller | — |
| 80 | finale_heist_prepc | Gauntlet A | — |
| 81 | finale_heist_prepc | Gauntlet B | — |
| 82 | finale_heist_prepc | Gauntlet C | — |
| 83 | finale_heist_prepd | Sidetracked | — |
| 84 | finale_heist2a | Big Score (Subtle) | Michael, Franklin, Trevor |
| 85 | finale_heist2b | Big Score (Obvious) | Michael, Franklin, Trevor |
| 4 | assassin_multi | The Multi-Target Assassination | Franklin |
| 5 | assassin_hooker | The Vice Assassination | Franklin |
| 6 | assassin_bus | The Bus Assassination | Franklin |
| 7 | assassin_construction | The Construction Assassination | Franklin |

Notes on individual rows:

- **32 Blitz Play Intro, 77 Big Score Intro** — cutscene-only planning
  intros (all three protagonists meet; no gameplay protagonist), so the
  protagonist is blank. The display names are the autosplitter's
  ("Blitz Play Intro", "Big Score Intro"); GTA Wiki calls 77 "Planning
  the Big Score".
- **33/34/36/37 (Blitz Play preps), 68 (Fire Truck), 78/79/80/81/82/83
  (Big Score preps)** — any protagonist can do these preps, so the
  protagonist is blank by design, not by ignorance.
- **92 Military Hardware** — blank: sources disagree on who plays it
  (Grand Theft Wiki lists it among the "any protagonist" preps; GTA
  Wiki files it under the FIB section with Michael+Trevor icons).
  Needs an in-game check (see §7).
- **14 Minor Turbulence** — "Trevor": the mission's gameplay centres
  on Trevor (truck chase, plane hijack); Michael is present in the
  opening. Flagged for an in-game confirm (§7).
- **39 Monkey Business** — "Michael, Trevor": Michael infiltrates the
  facility, Trevor does the helicopter extraction. Whether Franklin is
  playable in it is unconfirmed — flagged (§7).
- **31 By The Book** — "Michael, Trevor": Trevor tortures Mr. K, then
  Michael (with Dave) identifies and assassinates the target.
- **80/81/82 Gauntlet A/B/C** — all three share the script name
  `finale_heist_prepc`. The A/B/C assignment rests on the ordering:
  `func_66` lists FHPC1→80, FHPC2→81, FHPC3→82 and the autosplitter
  lists Gauntlet A→80, B→81, C→82. Both orderings agree; confirm the
  order in-game (§7). Consequence: `ByScript("finale_heist_prepc")`
  returns only the first entry — Gauntlet missions must be looked up
  by id (`ById`), not by script name.
- **84/85 Big Score (Subtle)/(Obvious)** — `finale_heist2a` = Subtle
  is confirmed by the autosplitter cutscenes (`bs_2a_mcs_*` → "Big
  Score Subtle:…"); 2b = Obvious by elimination (only two approaches).

## 6. Unmapped missions — and why

No autosplitter mission is unmapped. The story-shaped scripts below
exist in the game files but have **no autosplitter mission id**, so
they cannot be entered in this table (missionId is the autosplitter
id; unknown = -1 is never invented). They are listed here so the next
person knows they were considered, not missed.

### 6.1 `fbi4_prep3` (registry id 35) — likely the Blitz Play "Getaway Vehicle" prep, unproven

`func_66(35, "fbi4_prep3", "FBIPR3", ...)` exists, but there is no
autosplitter entry for it — the autosplitter's Blitz Play group jumps
from prep2 (Tow Truck, 34) to prep4 (Masks, 36). What was found in
`fbi4_prep3.c` (184,411 lines): entry label `FBIPRAU`, help text
`PRC_FCAR` ("prep C — find car"?), `REQUEST_ADDITIONAL_TEXT("FBIPRC", 0)`,
mission trigger at (1115.422, -1235.797) in East LS (from
`func_71(192, ...)` in `standard_global_init.c`). No "GETAWAY",
"VESPUCCI" (mask shop) or "BOILER" strings — so it is NOT the Masks
or Boiler Suits prep; the mask-related code in it is generic shared
clothing-shop code. The other Blitz Play preps are all accounted for
(Trash Truck = prep1, Tow Truck = prep2, Masks = prep4 — its trigger
(-1335.314, -1277.943) is at the Vespucci mask shop, Boiler Suits =
prep5 — its trigger (16.6176, -1116.313) is at a clothing store), so
by elimination prep3 is the remaining Blitz Play prep, the Getaway
Vehicle. That is circumstantial, not proven — it stays unmapped, and
if it ever needs an id it needs an in-game check. Note: if prep3
turned out to be Masks after all, the 36/37 assignments (prep4 =
Masks, prep5 = Boiler Suits) would need revisiting — but the trigger
coordinates argue against that.

### 6.2 Finale endings — `finale_intro` (23), `finalea` (24), `finaleb` (25), `finalec1` (26), `finalec2` (27), `finale_credits` (28)

The three endings (Something Sensible / The Time's Come / The Third
Way) plus intro/credits. The autosplitter handles endings via
`vars.endings` cutscenes (`fin_a_ext`, `fin_b_ext`, `fin_ext_p2`), not
via mission ids. No autosplitter id exists, so they stay unmapped.
(If shared-mission support ever needs the endings, the scripts to
start are these — but the "which ending" choice is a player decision,
not a host broadcast, and needs design work first.)

### 6.3 Jewelry preps with no autosplitter id — `jewelry_prep1a` (87), `jewelry_prep2a` (88)

Positively identified from their scripts (§3.2): prep1a = Bugstars
Equipment, prep2a = BZ Gas Grenades. GTA Wiki lists exactly these
three Jewel Store preps (Carbine Rifles, Bugstars Equipment, BZ Gas
Grenades); only Carbine Rifles (89) has an autosplitter id. The other
two stay unmapped for lack of an id, not for lack of identification.

### 6.4 Michael's family Strangers & Freaks — `me_amanda1` (50), `me_jimmy1` (51), `me_tracey1` (52)

The Good Husband / Doting Dad / Parenting 101 side missions. In the
registry but not in the autosplitter's story-mission table; out of
scope for the story-mission mapping.

### 6.5 `drf1`–`drf5` (54–58)

In the registry (`func_66(54..58, "drf1".."drf5", ...)`), no
autosplitter mission entries, no display names established. Not
identified; left alone.

### 6.6 Scripts with no `func_66` entry and no autosplitter id

`fbi4_prep3amb`, `agency_prep2amb`, `finale_heist_prepeamb`,
`assassin_rankup`, `extreme1`–`extreme4`, `michael4leadout`,
`finale_choice`, `finale_endgame` exist in `all_script_names.txt`
but have no registry entry and no autosplitter id. Not mapped.

## 7. Things that need a Windows in-game check

1. **START_NEW_SCRIPT per mission** — this mapping proves id →
   script name from the game's registry and the scripts' contents;
   it does not prove that `START_NEW_SCRIPT("<name>")` from a
   RAGECOOP client actually starts that mission cleanly (mission
   triggers, prerequisites, and the `func_71` trigger zones may
   matter). Test at least: one early mission (e.g. 0 armenian1), one
   heist prep (e.g. 89 jewelry_prep1b), one heist finale (e.g. 38
   fbi4), and one approach-split mission (69/70, 74/75, 84/85).
2. **Gauntlet A/B/C order (80/81/82)** — confirm that starting
   `finale_heist_prepc` with the id-80 context really is Gauntlet A
   (and 81 = B, 82 = C), and work out how the A/B/C instance is
   selected at runtime (the three share one script name).
3. **Protagonist blanks and flags** — Military Hardware (92: who
   plays it?); Minor Turbulence (14: is Michael playable, or Trevor
   only?); Monkey Business (39: is Franklin playable?); the
   any-protagonist preps (33/34/36/37/68/78/79/80/81/82/83: confirm
   any protagonist can start them, and what happens to the other
   players' protagonist state when the host starts one).
4. **Blitz Play Intro (32) and Big Score Intro (77)** — cutscene-only
   planning intros; confirm how they behave under START_NEW_SCRIPT
   (they may need the cutscene-broadcast path, not the mission path).
5. **`fbi4_prep3`** — if the Getaway Vehicle prep ever needs mapping,
   confirm in-game that prep3 is it (see §6.1).
6. **Protagonist switches** — for the multi-protagonist missions, the
   table's Protagonist field is the full playable set; the switch
   logic still needs to decide WHICH protagonist the non-host (ghost)
   player should be during each mission, especially the heists where
   roles differ by approach.

## 8. Files changed

- `~/workspace/ragecoop-fork/StorySync/Shared/MissionScripts.cs` —
  rewritten data table: 77 Verified entries (13 original unchanged +
  64 added), LowerConfidence emptied, header comment updated with
  the method, the count correction, the id-12 correction, and the
  Gauntlet `ByScript` caveat. Structure, lookup methods, and the
  `MissionScriptInfo` / `MissionConfidence` types are unchanged.
  Verified by grep: 77 `new MissionScriptInfo(` calls, 77 unique ids,
  no duplicates.
- `~/workspace/ragecoop-fork/StorySync/research/MAPPING-REPORT.md` —
  this file.

Nothing was pushed to GitHub and no other file was touched.
