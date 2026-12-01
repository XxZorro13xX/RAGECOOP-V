# D — Spawn interception, script modification, and other co-op mods

Research for StorySync v3 (shared missions). Thread 3 of 3. Date: 2026-12-01.
Scope: can mission-entity spawns be intercepted or relocated instead of merely
hidden, can a mission script be patched and reloaded, and what did other
co-op efforts try? No code written, nothing pushed.

Builds on, and does not re-litigate, the prior threads:
- **A** (`A-mission-start.md`): no native joins a player to another game's
  running script thread; `START_NEW_SCRIPT` with a mission script name creates
  a second, independent mission instance; objectives cannot be relayed live;
  stats alone cannot push real completion.
- **B** (`B-duplicate-suppression.md`): hide-only suppression (don't sync +
  `IsVisible = false`, never delete in shared mode) is the verified-safe
  baseline; `IS_ENTITY_A_MISSION_ENTITY` distinguishes local mission entities
  from host-synced copies on a non-host (NEEDS-WINDOWS-TEST T1); matching is
  model + position + heading, heuristic but reversible.
- **C** (`C-completion-push.md`): real progression requires the non-host to
  actually complete the mission in their own game.

Conventions used below (same as A/B):
- **VERIFIED** — checked against a primary source in this task (repo, docs,
  or a fetched issue page).
- **SOURCED-WEB** — a URL was fetched and supports the claim; secondary
  source, not the primary code.
- **UNVERIFIED** — reasoning / inference, no source found; labelled as such.
- **NEEDS-WINDOWS-TEST** — can only be settled by a live Legacy playtest;
  the exact test is named where it matters.

## Verdict up front

1. **SHVDN cannot intercept spawns. Proven, not assumed** (§1). A C#
   `Script` gets exactly three events — `Tick`, `KeyUp`, `KeyDown` — plus
   `Aborted`. There is no entity-created event, no native-hook registration,
   and the public ScriptHookV SDK exports no `GetNativeHandler` / hook API.
2. **A native .ASI MinHook plugin could intercept spawns in principle, but
   it is a rabbit hole for this project** (§2). The technique is real and
   precedented, but it means a second, C++, build-fragile, per-game-build
   component, with its own pattern-scan / crossmap maintenance, for a gain
   over the SHVDN-only path measured in a single frame.
3. **Detect-and-relocate after spawn is the most promising spawn approach**
   (§3). It is SHVDN-only, needs no new component, and the detection latency
   is ~1 frame. Its open questions are all testable in one playtest session
   (does a moved tasked ped/vehicle keep its task; do coord blips follow).
4. **There is no working public .ysc compiler** (§4). Decompilers exist
   (Sainan's, and a newer .NET 10 one); nothing takes the decompiled `.c`
   back to a loadable `.ysc`. The realistic patch route is **binary patching
   of float constants inside the original .ysc** (or a patcher the user runs
   on their own copy), loaded via OpenIV's `mods` folder — not recompilation,
   and not distributable as a modified Rockstar script.
5. **Every prior co-op effort hit the same wall and stopped at "only one
   player starts the mission"** (§5). RAGECOOP issue #35 is literally our
   problem (duplicated Simeon cars exploding); issue #88 is the next failure
   mode after that (mission NPCs read as enemies on the other client).
   GTACoop, TinyMP and TwoPlayerMod never solved it either; FiveM sidesteps
   it entirely by not running Rockstar's story scripts at all.

## Ranked feasibility table — the four spawn/script approaches

| Rank | Approach | Feasibility | Why (one line) |
|---|---|---|---|
| 1 | **Detect-and-relocate after spawn (SHVDN-only)** | Feasible; build next | No new component, ~1-frame latency, tasks are handle/coordinate-based so a move should not clear them — but task/blip behaviour is NEEDS-WINDOWS-TEST (§3). |
| 2 | **Hide-only (B's baseline)** | Feasible; already designed | Zero spawn work, reversible, cannot fail a mission — but the local copy still physically exists at the spawn point, so it can still collide/shove the host's copy unless collision is also disabled (§3.5, B §2.3). |
| 3 | **Intercept-hook (native .ASI + MinHook on native handlers)** | Possible in principle; rabbit hole | Real technique with precedents, but a second C++ component, per-build pattern-scan/crossmap fragility, NativeContext parsing, and no supported SDK export for the handler address (§2). |
| 4 | **Patch-and-recompile (.ysc)** | Not feasible as "recompile" | No public .ysc compiler exists; decompile is one-way. Binary patching of constants is the only real variant, and it is per-build, per-mission hand work with a distribution problem (§4). |

Reading the table: **build #1, keep #2 as the fallback floor, do not start
#3 unless #1 fails in a way only pre-spawn interception can fix, do not
pursue #4 as recompilation at all.**

---

## 1. Spawn interception from a C# SHVDN script — answer: no

### 1.1 What SHVDN exposes to a script

**VERIFIED** — SHVDN wiki, "Getting Started"
(https://github.com/scripthookvdotnet/scripthookvdotnet/wiki/Getting-Started):
"Every mod/script you write must inherit from the `GTA.Script` class. This
class provides 3 events: `Tick`, `KeyUp`, `KeyDown`." The same three events
appear in every example and tutorial fetched, e.g. the `ScriptInstance.cs`
example
(https://github.com/scripthookvdotnet/scripthookvdotnet/blob/main/examples/ScriptInstance.cs)
which wires only `Tick`, `KeyDown` and `Aborted` (`Aborted` is a lifecycle
event, not a game event). The SHVDN wiki "How Tos"
(https://github.com/scripthookvdotnet/scripthookvdotnet/wiki/How-Tos) shows
entity *creation* only as an action the script itself performs
(`World.CreatePed`, `World.CreateVehicle`, `World.CreateProp`, or direct
`CREATE_PED` native calls) — never as something the script observes another
script doing.

There is no `OnEntityCreated`, `OnNativeCalled`, `EntitySpawned`, or
equivalent event anywhere in the SHVDN API surface as documented, and no
fetched source mentions one. The search that would have found it —
"SHVDN API intercept CREATE_PED CREATE_VEHICLE entity creation event hook" —
returned only spawn-how-tos and the entity system docs, which list creation
methods (`CreatePed`, `CreateVehicle`, `CreateProp`) and query methods
(`GetClosestEntity<T>`, `World.GetAllPeds` / `GetAllVehicles` via the SDK's
`worldGetAll*` functions) and nothing event-like.

### 1.2 Why it cannot exist at this layer

**UNVERIFIED (architectural reasoning, consistent with the sources below):**
SHVDN is itself an ASI plugin loaded by ScriptHookV. It *calls* natives
through ScriptHookV's `nativeInit` / `nativePush64` / `nativeCall` pipeline;
it does not sit between the game's script VM and the native table. A mission
script's `CREATE_PED` call goes from the RAGE script VM straight to the
native handler — SHVDN is never in that path, so it has nothing to intercept.
To intercept, code must patch the native handler itself (see §2), which is a
native-code operation, not a .NET-script operation.

Supporting evidence, **SOURCED-WEB** — the public ScriptHookV SDK function
list, as documented for OpenVHook (a source-compatible reimplementation,
https://deepwiki.com/ivanmeler/OpenVHook/6-sdk-reference) and for MenyooSP
(https://deepwiki.com/itsjustcurtis/MenyooSP/2.2-scripthookv-api-integration):
the SDK exports 23 functions in categories — script lifecycle
(`scriptRegister`, `scriptWait`, `scriptUnregister`), native invocation
(`nativeInit`, `nativePush64`, `nativeCall`), rendering
(`presentCallbackRegister`, `createTexture`, `drawTexture`), input
(`keyboardHandlerRegister`, `WndProcHandlerRegister`), world queries
(`worldGetAllVehicles`, `worldGetAllPeds`, `worldGetAllObjects`,
`worldGetAllPickups`), and game state (`getGlobalPtr`,
`getScriptHandleBaseAddress`, `getGameVersion`). **No function in that list
registers a hook, returns a native handler address, or notifies on native
invocation.** The only callbacks the SDK offers are Present (rendering) and
keyboard/WndProc (input).

### 1.3 The one near-miss: SHVDN Enhanced's internal hooking

**SOURCED-WEB** — SHVDN Enhanced (Chiheb-Bacha/ScriptHookVDotNetEnhanced)
ships `MinHook.x64.dll` and, since v1.1.0.0, has an internal `Hooking.cs`
class supporting "both CallHooks and MinHook Hooks"
(https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases,
v1.1.0.0 changelog; also
https://www.gta5-mods.com/tools/script-hook-v-net-enhanced). The same
release notes say, verbatim in substance: a small attempt was made to expose
this class through the API so script developers could leverage hooking, some
issues were encountered, so the author decided to work on exposing it in
another release — **"this class is currently for internal use only."**
So: hooking infrastructure exists *inside* a SHVDN fork, but it is not an
API StorySync can call, and StorySync targets stock SHVDN3 .188, not
SHVDNE. Depending on SHVDNE's internal, unexposed hooking class would mean
switching the whole mod's runtime to a fork for one feature — not a path,
and not evidence that stock SHVDN can intercept spawns.

### 1.4 What this rules in / out

- Ruled **out**: any C#-only design in which our script sees a mission
  entity *before* it exists, vetoes/modifies the spawn call, or rewrites
  its arguments in flight.
- Ruled **in**: polling detection (§3) — the script sees the entity on the
  next tick after it exists, via `World.GetAllPeds()` /
  `World.GetAllVehicles()`, which is exactly the scan `EntityPool.DoSync()`
  already does every tick (B §3, VERIFIED in the RAGECOOP client code).
- **NEEDS-WINDOWS-TEST**: none for the "no" itself — the API surface is
  documented. What remains testable is only §3's latency/behaviour.

---

## 2. Native .ASI plugin with function hooking (MinHook on native handlers)

### 2.1 What the technique is

MinHook (TsudaKageyu/minhook, https://github.com/TsudaKageyu/minhook,
BSD-2-Clause, v1.3.3) is a minimal x86/x64 inline-hooking library:
`MH_Initialize`, `MH_CreateHook(pTarget, pDetour, ppOriginal)`,
`MH_EnableHook` / `MH_DisableHook`, plus queued enable/disable
(**SOURCED-WEB** — https://reverseengineering.wiki/index.php/Library:MinHook).
It overwrites the first bytes of a target function with a jump to a detour,
building a trampoline that calls the original. To hook a GTA V native you
need the native handler's address in memory, then a detour with the native
calling convention that can read/modify the `scrNativeCallContext`
(arguments pushed by the script VM) before calling the trampoline.

The classic community recipe is exactly this, **SOURCED-WEB** — MPGH,
"DEVELOPER MODE v0.2 … incl. SOURCE for HOOKING NATIVES"
(https://www.mpgh.net/forum/thread/1055033-developer-mode-v0-2-dev-t-shirts-sctv-creator-incl-source-for-hooking-/page/2):
a `hookNative(hash, hookFunction, trampoline)` helper that resolves the
handler via `GetNativeHandler(hash)`, then `MH_CreateHook` +
`MH_EnableHook` on it, with the detour reading arguments from the
`NativeContext`. The same thread notes the sharp edge: natives shorter than
14 bytes need a shorter jump, requiring free memory in a 2 GB region around
the native function — "MinHook is a nice library which does exactly that"
(i.e. it handles the trampoline placement, but short functions are a known
failure mode, `MH_ERROR_UNSUPPORTED_FUNCTION` in MinHook terms).

### 2.2 Precedents — who actually hooks natives this way

| Mod / project | What it hooks | Status / lesson |
|---|---|---|
| MPGH "Developer Mode" (2015-era menu) | Native handlers via `GetNativeHandler` + MinHook (e.g. `IS_DLC_PRESENT`, network natives) | **Precedent that the technique works** for GTA V natives. Cheat-menu lineage — see §2.4 on why that matters for perception, not for SP legality. |
| Menyoo / MenyooSP | Vendors MinHook as a git submodule (README: "The repo uses git submodules for `pugixml`, `simpleini`, `dirent`, and `MinHook`", https://github.com/greygxds/MenyooSP/blob/HEAD/README.md) | **Precedent that a mainstream SP trainer ships MinHook.** But: no fetched source shows Menyoo hooking `CREATE_PED`/`CREATE_VEHICLE` specifically — do not claim it does. Its hooking is for its own features, not spawn interception. |
| SHVDN Enhanced | MinHook internally (`MinHook.x64.dll` required since v1.1.0.0; internal `Hooking.cs`, §1.3) | **Precedent inside our own stack's fork**, but internal-only and unexposed. |
| gtav-allin1 (2026) | MinHook for `fiDeviceLocal::OpenBulk`/`GetFileSize`/`GetFileTime` file redirection + a despawn fix via pattern scan | **Precedent — and a cautionary one.** The author *removed* the MinHook/pattern-scan approach in a later rewrite ("Replace the pattern-scan + MinHook file-redirect approach (which failed on Enhanced Edition) with ScriptHookV's native function API"), because it broke across editions. See §2.3. |
| ScriptHookV itself (Alexander Blade) | Hooks the game at a lower level (pattern scans for the native table, script threads, Present, etc.) | The reason every game patch breaks ScriptHookV until Blade ships a new build — the fragility is structural, not a bug in any one mod. |
| OpenVHook (ivanmeler/OpenVHook) | Open-source ScriptHookV replacement; internally resolves native handlers (`ScriptEngine::GetNativeHandler()`, native hash map "6,354 functions × 24 version columns") | Shows the *scale* of the mapping problem: handler resolution is a per-build crossmap, maintained as data, not a stable API. |

Notably, **RAGECOOP itself does not hook natives.** Its sync is SHVDN-level
polling (`EntityPool.DoSync()` scanning `World.GetAllPeds()` /
`World.GetAllVehicles()` every tick, B §3) plus `CREATE_PED` /
`CREATE_VEHICLE` calls to materialise remote entities (B §1.2 #4). No
fetched RAGECOOP source or issue mentions native hooking. If the incumbent
co-op mod — which has the same problem we do — solved it by polling, that
is weak but real evidence that hooking was not the cheap answer for them
either.

### 2.3 Feasibility assessment

**Feasible in principle, expensive in practice. Components:**

1. **A new C++ ASI component.** StorySync today is C# on SHVDN3 + a C#
   .NET server. A hook plugin is a separate native `.asi` (C++, VS2022,
   ScriptHookV SDK, MinHook vendored), loaded by ScriptHookV alongside
   `ScriptHookVDotNet.asi`, needing its own build/release/install path in
   the one-click installer. It must communicate with the C# client (shared
   memory, named pipe, or a file) to know *which* spawns to offset (mission
   active? which player index am I? what offset?) — the hook alone cannot
   know the session state.
2. **Handler resolution per build.** `GetNativeHandler` is **not** in the
   public ScriptHookV SDK export list (§1.2). The MPGH recipe assumes an
   environment where it is available; in the stock SDK it is not. The hook
   author must therefore obtain handler addresses another way: pattern-scan
   the native registration table / crossmap at load (the way ScriptHookV
   and OpenVHook do), or reuse OpenVHook's open-source resolver. Either way
   this is per-game-build data: every Rockstar patch that moves the table
   breaks the plugin until the patterns/crossmap are updated. Legacy
   1.0.3889.0 is the current target; the next patch restarts the clock.
   (ModSafe tracked 11 Legacy patches in ~2 years, roughly one every ~58
   days — https://modsafe.app/gta-v-legacy/ — so "per-build" is not
   hypothetical, it is the normal cadence.)
3. **NativeContext parsing.** The detour receives a
   `scrNativeCallContext`: arguments are pushed positionally, and
   `CREATE_PED` / `CREATE_VEHICLE` take a model hash + a `Vector3*` +
   heading (+ flags). The detour must decode those slots correctly for
   the build's native signature, mutate the position in place, and call
   the trampoline — without corrupting the stack, without re-entering its
   own hook when *our own* code calls the same native, and without racing
   the game's script threads (mission scripts run on their own threads;
   the hook runs on whatever thread invoked the native). Getting any of
   this wrong crashes the game, not just the mod.
4. **Which natives, exactly?** Spawns do not go through one door.
   `CREATE_PED`, `CREATE_VEHICLE`, `CREATE_PED_INSIDE_VEHICLE`,
   `CREATE_RANDOM_PED`, `CREATE_RANDOM_PED_AS_DRIVER`, plus
   `CREATE_OBJECT` / pickups — a mission script may use several. Each
   hooked native is another short-function / signature risk. And some
   spawns are not native calls at all in the relevant sense: population
   spawns and cutscene entities arrive through other paths. Hooking the
   two headline natives does not provably cover every spawn.
5. **What "offset" means at hook time.** The detour sees a position and a
   model hash. It does *not* see "is this a mission entity" (the mission
   flag is set *after* creation by the script, via
   `SET_ENTITY_AS_MISSION_ENTITY` — B §1.2) or "is this a duplicate of the
   host's copy" (that needs the host's position, which lives in the C#
   client, not in the hook). So the hook can only apply a blunt rule —
   e.g. "offset every `CREATE_VEHICLE` while a shared mission is active" —
   which would also offset vehicles the mission *should* spawn at an exact
   spot (a car that must be at a marker, a plane on a runway), or a
   context-aware rule fed from the C# side per frame, which reintroduces
   latency and a second channel. The cleanest version — hook, ask the C#
   client "is this spawn a duplicate?", wait for the answer — cannot wait:
   the detour runs synchronously inside the game's script thread.

**Net:** the hook buys exactly one thing over §3 — the entity is *born*
at the offset position instead of being *moved* there one frame later.
Everything else (which entities, how far, in which direction, task
safety) is the same per-mission tuning problem, now split across two
languages and a fragile per-build resolver. That is a bad trade unless §3
fails specifically because of the 1-frame window (see §3.5 for what that
failure would look like).

### 2.4 Anti-cheat / Steam considerations (friends-only mod)

**SOURCED-WEB:**
- ScriptHookV "closes the game if you go into GTA Online" and "Story Mode
  only: never launch GTA Online with mods installed"
  (https://modsafe.app/gta-v-legacy/; also
  https://pyloaderv.readthedocs.io/en/latest/faq.html — "ScriptHookV itself
  refuses to run in GTA Online").
- BattlEye protects GTA Online (since Sep 2024); story-mode modding
  requires it off (`-nobattleye` / launcher toggle), which also keeps
  Online from starting (multiple sources, e.g.
  https://github.com/Petrrixx/universal-modder/blob/HEAD/skills/mod-any-game/references/engines/big-frameworks.md).
- Rockstar/Take-Two's 2017 position, as summarised in secondary sources, is
  that they generally would not take legal action against single-player PC
  mods (https://gamemodeshop.com/blog/gta-5-mods-online-ban-risk — secondary
  summary, not a primary Rockstar statement; treat as background, not a
  guarantee).

**Assessment (UNVERIFIED as legal advice — this is engineering risk, not
law):** a MinHook ASI is, mechanically, the same technique cheat menus use
(inline hooking of game functions). In story mode with BattlEye off and
Online never entered, the practical risk is the same as for ScriptHookV
itself: low and long-tolerated. The risk concentrates in *accidents* — a
user launching Online with the hook installed, or the hook loading in a
context where BattlEye is on. Mitigations if it were ever built: load only
when a shared mission is active (enable/disable hooks at runtime),
never ship it as an always-on component, and keep the existing
"remove mods before Online" installer hygiene. None of this changes the
feasibility ranking: the blocker is engineering cost and fragility, not
anti-cheat.

---

## 3. Detect-and-relocate after spawn (the SHVDN-only path)

### 3.1 The mechanism

The local mission script spawns an entity. Our script sees it on the next
`Tick` in the `World.GetAllPeds()` / `World.GetAllVehicles()` scan (the
same scan `EntityPool.DoSync()` already runs every tick — B §3), matches it
as a duplicate of a host-synced copy (B §2.2: same model, ≤3 m ped /
≤5 m vehicle, heading check, one-to-one), and moves it once with
`Entity.Position` / `Entity.Heading` setters (native `SET_ENTITY_COORDS`
family; the teleport pattern `Function.Call(Hash.SET_ENTITY_COORDS, ped, x,
y, z, …)` is the standard SHVDN idiom, **SOURCED-WEB** —
https://gta5.photography/manuals/teleporting). The moved entity is then
either left visible at its offset (the "duplicate car" the user asked for —
each player drives their own) or hidden per B, depending on the mode.

### 3.2 Latency: spawn → detection → move, in frames

**~1 frame in the good case, with two caveats.**

- **Detection is per-tick.** `DoSync()` runs every script tick and
  re-scans the pools each tick (B §3, VERIFIED in client code). SHVDN
  `Tick` fires every frame when `Interval = 0` (wiki: "Tick … called every
  few milliseconds specified via the `Interval` property"; the
  `ScriptInstance.cs` example uses `Interval = 3000` for a slow script and
  `Interval = 1000` for the main script — i.e. interval is ours to set).
  So a spawn is *visible* to our code on the next tick after the game's
  script thread created it: **1 frame, ~16.7 ms at 60 fps**, plus the
  native call itself.
- **Caveat 1 — thread/fibre ordering.** SHVDN runs scripts on a dedicated
  thread rather than the main game thread (SOURCED-WEB — SHVDN docs summary,
  https://docsearch.algolia.com/mcp/docs/repo/scripthookvdotnet/scripthookvdotnet:
  "SHVDN uses a dedicated thread rather than the main game thread to avoid
  conflicts with ScriptHookV's fiber"). Mission scripts run on the game's
  own script threads. The relative order of "mission script spawns entity"
  vs "our tick scans the pool" within a frame is therefore not guaranteed:
  worst case the entity is seen 1–2 frames after spawn, not 0–1.
  **NEEDS-WINDOWS-TEST** to measure (log spawn frame vs detection frame).
- **Caveat 2 — the remote twin arrives later.** Relocation needs to know
  *where the host's copy is* to offset *away* from it. The host's copy
  arrives over the network with the latency B §3 measured: host pickup
  (next tick) → send (≥30 ms throttle) → relay → `Receive` → next `DoSync`
  → `CreateCharacter()`; plus up to ~1 s for the first full sync carrying
  the model. So the *first* relocation of a given entity may wait for the
  remote twin to exist in the pool — but the local entity can be relocated
  relative to its *own spawn point* immediately (e.g. "move 5 m
  perpendicular to spawn heading") without waiting for the twin, and
  refined once the twin is known. The B §3 sweep (every ~0.5 s) already
  exists to absorb exactly this arrival lag.

**What 1 frame of overlap costs:** the RAGECOOP #35 failure (see §5.1) is
cars clipping into each other *and then exploding* — an explosion needs the
physics engine to resolve sustained interpenetration, not a single frame of
co-location at spawn before either car has velocity. Whether 1 frame is
safe is **UNVERIFIED** and is the single most important test in §3.5: if
1-frame overlap still explodes, only pre-spawn interception (§2) or
hide-only with collision disabled (B §2.3 step 3) can fix it, and the
ranking changes.

### 3.3 Does moving an entity break the mission script's tasks?

**Short answer: probably not for the common task types; unproven for
synchronised scenes and cutscenes. NEEDS-WINDOWS-TEST per task type.**

Reasoning from how tasks work (**UNVERIFIED** — no fetched source states
the interaction between `SET_ENTITY_COORDS` and the task tree; the
following is inference from task semantics + the teleport idiom's ubiquity):

- Tasks are addressed to *handles* and *coordinates*, not to a spawn
  point. `TASK_GO_STRAIGHT_TO_COORD(ped, x, y, z, …)` stores a destination
  coordinate; moving the ped changes its *start* point, and the pathfinder
  re-plans from the new position. `TASK_ENTER_VEHICLE` /
  `TASK_VEHICLE_DRIVE_TO_COORD` target a vehicle handle / a coordinate, so
  a moved vehicle is still the same handle and the ped still walks/drives
  to it — from a slightly different place. `TASK_VEHICLE_DRIVE_TO_COORD`
  likewise re-plans from the vehicle's new position.
- `SET_ENTITY_COORDS` is the standard teleport idiom in SHVDN tutorials
  and is routinely applied to tasked peds (including the player ped) without
  a `CLEAR_PED_TASKS` call (SOURCED-WEB —
  https://gta5.photography/manuals/teleporting). Nothing in the fetched
  material suggests the native clears the task tree. FiveM's carry
  implementation even *relies* on per-frame `SetEntityCoordsNoOffset`
  while an animation task plays on top (SOURCED-WEB —
  https://dev.to/tackk3/fifty-ways-to-fail-at-attaching-one-ped-to-another-6i).
- **Where it should break:** synchronised scenes and cutscenes, where
  peds are placed at exact offsets relative to a scene origin and animated
  in lockstep; moving one participant breaks the choreography. Also
  *trigger volumes*: if the mission script waits for "ped X is within 2 m
  of point P" and we moved ped X 5 m away, the wait lasts until the ped
  walks back (if its task drives it there) or forever (if it was placed
  there statically with no task). And *formation* spawns: a convoy whose
  spacing the script assumes may re-form (tasks re-plan) or may not (if
  spacing was spawn-only).
- **Vehicles with occupants:** moving the vehicle moves its occupants with
  it (they are physically in it). Moving a ped *out of* a vehicle it was
  tasked to enter, or moving a vehicle while a ped is mid-enter-task, is
  the riskiest sub-case: the enter task may re-path to the new position
  (fine) or time out (mission stall). **NEEDS-WINDOWS-TEST T-R2/T-R3.**

**Design consequence:** relocate **once, at spawn, by a small offset** —
do not pin the entity to an offset every tick (continuous pinning would
fight the task system every frame and is the thing most likely to break
tasks). After the one-time move, let the task system own the entity. If the
entity later drifts back onto the host's copy, the sweep may move it again
only if it is still within the duplicate radius *and* not currently
tasked in a way that would be disturbed — a per-mission judgement, see §3.4.

### 3.4 Blips and markers: do they follow a moved entity?

**Entity blips: yes. Coordinate blips: no. Both matter.**

**SOURCED-WEB** — blip-system documentation
(https://deepwiki.com/colgate666/SurvivalModsRemaster/4.4-map-marker-system):
"Entity-based blips (created with `ADD_BLIP_FOR_ENTITY`) automatically
follow their associated entities. When an entity moves, its blip updates
position automatically. When an entity is destroyed, the game removes its
blip." vs "Coordinate-based blips (`ADD_BLIP_FOR_COORD`): static position,
must be manually removed." And the FiveM native reference agrees on the
primitives: `ADD_BLIP_FOR_ENTITY(entity)` returns "red (default) blip
attached to entity"
(https://pyloaderv.readthedocs.io/en/latest/reference/natives/hud.html).

**Consequence for missions (UNVERIFIED for any specific mission — needs
the decompiled script):** a mission script typically creates *both* kinds:
entity blips on the target ped/vehicle (these follow the move, good) and
coordinate blips / route markers on the *destination* (these are unaffected
by moving the entity, good — the destination did not move) — but also
sometimes coordinate blips on the *entity's spawn position* as a "go here"
marker (these would now point at empty ground where the entity used to
be, bad). Which kind a given mission uses at a given stage can only be
read from its decompiled `.c` (Sainan repo) — that is a per-mission
tuning input, not a global answer. **NEEDS-WINDOWS-TEST:** for each tuned
mission, check the objective marker after relocation; if a coord blip is
left pointing at the old spawn, either move the blip (we cannot — it
belongs to the mission script, and `SET_BLIP_COORDS` on a blip we do not
own is fragile) or shrink the offset so the marker still reads as "here".

### 3.5 Per-mission tuning knobs

| Knob | Starting value / rule | Why it is per-mission |
|---|---|---|
| Offset distance | 5 m for vehicles (B's match radius), 3 m for peds; tune 3–10 m | Must clear the host copy's collision box (a truck needs more than a sedan) but stay inside the trigger/marker tolerance and on drivable ground. |
| Offset direction | Perpendicular to the spawn heading, on the side away from the host's copy once known; before the twin arrives, perpendicular to heading, deterministic per player index (P2 left, P3 right) | Longitudinal offsets put the copy in the path of a driving task; lateral offsets keep it alongside. Direction must avoid walls / water / drops — needs the mission's spawn-area geometry. |
| Which entities to move | Vehicles first (the #35 explosion case is vehicles); peds that are drivers/passengers move *with* their vehicle — never move a ped separately from a vehicle it is entering/inside | Moving a driver ped without its car strands the car; moving the car moves the ped. On-foot mission peds are the second priority. |
| Which entities to never move | The player ped; any vehicle the player is in/entering; any ped in a synchronised scene or cutscene (detect via `IS_ENTITY_PLAYING_ANIM` / cutscene-active state — heuristic, NEEDS-WINDOWS-TEST); entities whose spawn point *is* a trigger (e.g. a ped standing on a pressure plate) | B §2.5 exclusions apply here too, plus scene/cutscene exclusions. |
| Move timing | Once, on first detection as a duplicate; re-check only via the ~0.5 s sweep, and only if still within duplicate radius | One-time move respects tasks (§3.3); re-pinning fights them. |
| Ground / Z | Keep Z from the spawn (do not recompute ground Z — a recompute can drop a car through a bridge deck or onto a lower road) | Missions spawn on bridges, rooftops, interiors; `GET_GROUND_Z` is not spawn-Z. |
| Heading | Preserve spawn heading | Heading is part of the duplicate match (B §2.2) and of driving tasks; changing it rotates the car into traffic. |
| Velocity | Zero linear velocity on move (a spawned vehicle has ~0 velocity anyway); do not touch angular velocity | A moved vehicle inheriting a velocity vector drives off in the wrong direction. |

### 3.6 Windows tests for detect-and-relocate

| # | Test | What it settles |
|---|---|---|
| T-R1 | `armenian1` (Franklin and Lamar, Simeon dealership — the #35 repro): both players start the mission; non-host relocates its Simeon cars +5 m lateral on first detection. | The headline: does 1-frame overlap still explode? Do the cars stay drivable? |
| T-R2 | Same mission, relocate a ped mid-`TASK_ENTER_VEHICLE` (Lamar getting into a car). | Does the enter task re-path to the moved car or time out? |
| T-R3 | Relocate a ped mid-`TASK_GO_STRAIGHT_TO_COORD` / `TASK_VEHICLE_DRIVE_TO_COORD`. | Does the task re-plan from the new position? |
| T-R4 | Relocate during a cutscene / synchronised scene (any mission intro). | Confirms the never-move exclusion is needed, and whether detection must be suppressed while a cutscene is active. |
| T-R5 | After relocation, check objective blips/markers on the non-host. | Entity blip follows (§3.4, expected yes); any coord blip left at the old spawn? |
| T-R6 | Measure spawn-frame → detection-frame → move-frame with logging. | Confirms the ~1-frame latency claim (§3.2) and catches the thread-ordering worst case. |
| T-R7 | Relocated vehicle with a ped passenger inside; relocated ped that is a driver. | Occupant behaviour; confirms "move the vehicle, not the ped" (§3.5). |

---

## 4. Script modification: patch a mission script and load the patched copy

### 4.1 Is there a working .ysc compiler? — No

**Answer: no public .ysc compiler exists that takes decompiled `.c` back
to a loadable `.ysc`.** Extensive searching found decompilers only:

- **Sainan's GTA-V-Script-Decompiler**
  (https://github.com/Sainan/GTA-V-Script-Decompiler) — the standard
  decompiler; produces readable pseudo-C from decrypted `.ysc`. Used by
  every decompiled-scripts repo (e.g.
  https://github.com/Sainan/GTA-V-Decompiled-Scripts, build 2612;
  https://github.com/SourceModzZ/gta5-script-decompiler-patcher). **One-way.**
- **yubie-re / maybegreat48 fork**
  (https://github.com/yubie-re/GTA-V-Script-Decompiler) — "A program that
  can decompile script resource (ysc) files for the PC version of Grand
  Theft Auto V and Red Dead Redemption 2." **Decompiler only.**
- **YscDecomp (2026, .NET 10)**
  (https://git.l7y.media/slop/YscDecomp.git) — a newer decompiler targeting
  build 3889.0 scripts, with control-flow structuring; its own README calls
  it "a GTA V script (`.ysc`) decompiler that produces readable pseudo-C."
  **Decompiler only; no compile command in its CLI reference** (`dump`,
  `disasm`, `cfg`, `ir`, `decompile`, `batch`, `scan` — no `compile`).

No repository, tool page, or forum thread found in this research offers a
`.c` → `.ysc` compiler, a RAGE script assembler, or a round-trip
decompile-edit-recompile workflow for GTA V. Searches for `"ysc" compiler`,
"compile GTA V script", "recompiling decompiled scripts" returned only the
decompilers above and decompiled-script corpora. **If a compiler exists, it
is not public** — treat "recompile the mission script" as unavailable.

### 4.2 What *does* exist: binary patching

The closest real thing is **patching the compiled bytecode in place**,
not recompiling from source:

- **SourceModzZ's "gta5-script-decompiler-patcher"**
  (https://github.com/SourceModzZ/gta5-script-decompiler-patcher) — despite
  the name, its documented workflow is decompilation plus a one-byte `sfk`
  replacement (`0x0C` → `0x0A` in the `RSC7` header) so OpenIV can decrypt
  the scripts. No `.c` → `.ysc` compilation step is documented. The
  "patcher" in the title refers to this header patch / the decompiler
  fork, not to editing mission logic. **Do not cite it as a script compiler.**
- **The general technique (UNVERIFIED for any specific mission script, but
  standard RAGE modding practice):** a `.ysc` is bytecode with embedded
  float constants (spawn coordinates are `PUSHF` immediates in the bytecode).
  Find the constant's byte offset (via the decompiled `.c` + a disassembly),
  overwrite the 4-byte float in the `.ysc` file with the new coordinate,
  keep every length and offset identical, and the script still loads. This
  changes a *constant*, not logic — it cannot add a "co-op offset parameter"
  or a branch, because adding code shifts every subsequent offset and
  invalidates jumps, string tables and the native table. A "parameter"
  would have to be smuggled in via a script global the patched script
  reads — which requires finding a free global and a code path that reads
  it, i.e. writing bytecode by hand.
- **What binary patching can do:** change a fixed spawn coordinate by a
  fixed delta (e.g. all of `armenian1`'s Simeon-car spawns +5 m in X).
  That is a *static, per-player* patch — player 2's install gets a
  different `.ysc` from player 1's. It cannot be "offset by player index at
  runtime" because the patched script has no way to know which player it
  is (no new parameter exists). Per-mission, per-player `.ysc` variants
  would be needed, each hand-patched per build.

### 4.3 Load mechanism: can a patched .ysc be loaded at all?

**Yes, in principle, via OpenIV's `mods` folder — SOURCED-WEB.**
OpenIV.ASI "lets the game load modified archive copies from a `mods`
folder" with the original files unchanged; the documented workflow is to
copy the archive to a mirrored path under `mods` (e.g.
`mods/update/update.rpf`) and edit the copy
(https://geekchamp.com/how-gta-5-mods-work-and-why-some-need-script-hook-v-or-openiv/;
https://gtasixonline.com/blog/how-modding-works-in-gta-5-a-beginner-s-guide).
Mission scripts live in `update/update.rpf` /
`update/update2.rpf` → `x64/levels/gta5/script/script_rel.rpf`
(the extraction path every decompiler README cites, e.g.
https://raw.githubusercontent.com/Sainan/GTA-V-Decompiled-Scripts/master/README.md
via the Sainan repo docs). So a patched `armenian1.ysc` placed in the
mirrored `script_rel.rpf` inside `mods/` would be what the game loads —
**the game loads the script by name from the RPF; it does not distinguish
"original" from "patched" if the file parses.**

What SHVDN **cannot** do: load a loose custom `.ysc` as a mission script.
SHVDN loads .NET assemblies / `.cs` scripts from the `scripts/` folder;
`START_NEW_SCRIPT(name, …)` (A §1–2) loads a script *by name from the
game's RPFs* — there is no "load this .ysc file from disk" native or SHVDN
API. So the only load path for a patched script is the RPF replacement
above, which is an OpenIV/installer concern, not a StorySync code concern.
**NEEDS-WINDOWS-TEST:** confirm a byte-patched `.ysc` in `mods/` actually
loads on Legacy 3889 (RPF encryption / RSC header versioning is the usual
trip hazard — the `sfk` header byte flip in §4.2 exists precisely because
OpenIV needs the right header to decrypt).

### 4.4 Legality / practicality of distributing modified Rockstar scripts

- **Distributing a modified `armenian1.ysc` is distributing Rockstar's
  copyrighted game file with edits.** That is categorically different from
  distributing StorySync's own code (a SHVDN script + server) or a patch
  recipe. **UNVERIFIED as legal advice** — but the safe engineering shape
  is unambiguous: **do not ship patched `.ysc` files.** Ship, at most, a
  patcher (offsets + new float values) that each user runs against *their
  own* copy of the game files, the way the decompiler community ships
  tools rather than game files. Even that is a support burden (per-build
  offsets: every Rockstar patch can shift the bytecode and invalidate
  every offset).
- **Practicality:** per-mission (69 story missions, A §4b), per-build,
  hand-verified byte offsets, with no compiler to regenerate them, and a
  static per-player variant for each. For 13 mapped missions that is
  already ~13 scripts × 2 player variants × N spawn constants each, all
  re-done on every game patch. Compare §3: the same offset logic in C#,
  written once, works for every mission and every build SHVDN supports.
- **Verdict:** binary patching is a legitimate *last-resort* tool for one
  mission that cannot be fixed any other way (e.g. a spawn that must be
  exact and cannot be moved post-spawn). It is not a strategy for shared
  missions generally.

### 4.5 What FiveM does instead (the "replaced scripts" question)

FiveM does **not** replace Rockstar's `.ysc` story scripts. Its model is
documented as resources: Lua / JavaScript / C# code in `resources/` folders
with an `fxmanifest.lua`, started via `ensure` in `server.cfg`
(**SOURCED-WEB** — https://help.tempest.net/en/article/how-to-install-mods-on-your-fivem-server-a-comprehensive-guide-ozyev5/;
https://nexus-games.com/us/blog/how-to-add-script-fivem-server/). FiveM
servers write *new* missions in Lua; they do not load modified versions of
`armenian1.ysc`. There is no FiveM "story-mode co-op" resource that runs
Rockstar's campaign scripts cooperatively — FiveM's own docs and the
GameRant roundup treat FiveM as a custom-server platform whose NPCs "get
[players] closer to" a single-player experience, not as a campaign
(https://gamerant.com/best-gta-5-mods-coop/). **So there is no FiveM
precedent for patched-`.ysc` story co-op to copy.** The FiveM lesson for
StorySync is the opposite one: when the engine's scripts cannot be shared,
the working answer is to write your own mission logic on top — which is
what ghost mode (§5, A §6) already proposes in miniature.

---

## 5. Other co-op attempts — what they tried, where they got stuck

### 5.1 RAGECOOP — issues #35 and #88 (read directly)

**Issue #35 — "Mission Issues"**
(https://github.com/RAGECOOP/RAGECOOP-V/issues/35, opened 2022-08-22,
**VERIFIED** — page fetched 2026-12-01):

- **Report:** attempting the second mission at Simeon's Dealership with a
  friend (stable + nightly), "the cars inside the building would duplicate
  and clip into each other leading to some explosions and rendering the
  mission unable to be attempted."
- **Maintainer answer (Sardelka9515):** "Did you both start the mission?
  Only one player need to start the missions otherwise entities will be
  duplicated."
- **Follow-up (NickSuttonDicken):** "Neither of us were able to start the
  mission, as every time we got close it duplicated everything and the game
  told us the area was disrupted and to come back later" — i.e. the
  duplication happened on *approach*, before either player deliberately
  started it (the triggerer firing for both, or proximity spawning).
- **Proposed fixes in-thread (never landed):**
  - Katsute: make synced vehicles "ghost vehicles" as a toggleable option.
  - oldnapalm: "if it's a mission entity then we could disable collisions
    with nearby remote NPCs to avoid the explosions" (citing the SHVDN
    `Entity.cs` mission-entity check), and separately: a "mission resource
    that enables traffic for the 'host' … and disables for others …
    If possible it could also sync the cutscenes."
  - JandA-Forever (workaround that *worked*): "having the guest player be
    far enough away so when the host player got to Simeon the guest
    player's version of the cars would not load" — distance as a spawn
    suppressor. But: "the mission was still softlocked because later you
    drive to an area, get out of the car and jump a fence, then there is
    supposed to be an NPC that interacts with your partner but there is no
    one there so nothing happens."
- **Other reports in the same issue:** the Prologue character-swap kills
  the swapped-to character — "Mission Failed T. Died" on every attempt to
  skip; "Same problem. It happens not only when switching characters, but
  also during other tasks, that characters or NPCs die inexplicably."
- **Failure mode, summarised:** duplicate mission entities → physical
  overlap → explosions → mission unstartable; and even when duplication is
  dodged by distance, the mission soft-locks because the *non-host's* game
  is missing an NPC the script expects. **This is exactly the problem
  StorySync v3 is trying to solve, and #35 shows the two halves of it:
  duplication on the one side, absence on the other.** No fix was ever
  merged; the issue's standing answer remains "only one player starts."

**Issue #88 — "[BUGS] teammates story mission become enemy in other player"**
(https://github.com/RAGECOOP/RAGECOOP-V/issues/88, opened 2026-02-28,
**VERIFIED** — page fetched 2026-12-01):

- **Report (full text):** "Well, I noticed why Lamar, Ron, and others
  from the story mission are targeted by enemies (marked with red dots) in
  the eyes of other players, rather than as 'players' who are currently on
  a mission. A temporary solution is to keep your distance from the story
  characters, but that's still a bit annoying if players want to travel
  together, as it ends up making other players act as distractions for the
  NPCs. (At least it's still fun, no crashes, just a bit disruptive to the
  story if you mind.) can we/you fix it?"
- **Failure mode:** relationship groups are per-game. On the host, Lamar is
  a friendly mission NPC; on the non-host, the *synced copy* of Lamar (and
  the enemies targeting him) resolve against the non-host's own
  relationship table, where the mission NPCs read as hostiles — hence red
  dots and enemy AI engaging them. No maintainer reply is on the fetched
  page. **This is the failure mode *after* duplication is solved:** even
  with one canonical copy of each mission NPC, the non-host's game must be
  told that copy is friendly, or its local AI will treat mission allies as
  targets. StorySync v3 needs a relationship-group fix alongside any spawn
  fix (e.g. `SET_RELATIONSHIP_BETWEEN_GROUPS` /
  `SET_PED_RELATIONSHIP_GROUP_HASH` on synced mission peds — natives exist
  in the SHVDN enum per A/B's reflection method; the mapping to apply is
  NEEDS-WINDOWS-TEST). Issue #88 is unaddressed upstream, so it is ours to
  solve, not theirs to inherit.

**RAGECOOP's standing position (SOURCED-WEB):** its gta5-mods.com page
(https://www.gta5-mods.com/scripts/ragecoop-v) states it plainly: "If you
want to play story missions with a friend, only one player can start the
mission, otherwise the entities will be duplicated. The other player(s) can
use a 100% save game if they haven't completed the missions yet." And its
1.5.4.7 changelog notes the same class of fix at the sync layer: "Fixed
explosions when remote and local vehicles exist at same position"
(https://github.com/RAGECOOP/RAGECOOP-V/releases/tag/1.5.4.7) — i.e.
upstream's mitigation for overlap was at the *sync* layer, not at spawn.
CoOp:Anything rates RAGECOOP's story sync "Partly"
(https://coopanything.app/games/grand-theft-auto-v/).

### 5.2 GTACoop (Guad / oldnapalm fork)

- **What it is:** "GTA Coop is a multiplayer modification for Grand Theft
  Auto Five, that utilizes none of the online code from Rockstar"
  (**VERIFIED** — https://github.com/oldnapalm/GTACoop, README fetched
  2026-12-01). Original code © 2016 Guad (archived,
  https://github.com/Guad); maintained fork oldnapalm/GTACoop, 627 commits,
  63 stars, latest release v0.9.4.7 (17 Apr 2024,
  https://github.com/oldnapalm/GTACoOp/releases/tag/v0.9.4.7) — "Updated to
  ScriptHookVDotNet3 and LemonUI", "Improved aim coordinates / vehicle mods
  sync / ped props sync", voice chat.
- **Approach to missions:** the same as RAGECOOP's — SHVDN C# client,
  server relay, sync of players/vehicles/NPCs, "Share World With Players"
  setting; players "can complete missions with [their] friends" per its
  contemporary descriptions, with the same single-starter constraint
  implied by the architecture (each client runs its own game; nothing in
  the repo or its releases mentions mission-script joining, spawn
  interception, or script patching). Its wiki is the install/usage
  reference; no mission-sync design is published.
- **Failure mode / status:** effectively the same ceiling as RAGECOOP —
  free-roam sync works, story missions work only insofar as one player
  runs the mission and the other tags along in the synced world. The fork
  is alive but its last release is April 2024; no mission-duplication fix
  is in its changelog. **No spawn-interception or script-patch technique
  to borrow.**
- **TinyMP** (Soccermitchy, v0.3.2, based on GTACoop) is the same lineage
  with in-game hosting added ("allows several players to enter the same,
  otherwise regular, single player GTA 5 world… host their servers from
  within the game" — https://www.gtaboom.com/gta-5-gets-co-op-mode-with-small-mod-e1f1).
  It inherited GTACoop's mission behaviour and is defunct; no distinct
  mission approach.

### 5.3 TwoPlayerMod (local / split-screen)

- **What it is:** "spawns up to 3 controllable characters to play
  alongside the main player in story mode. Screen is shared"
  (**SOURCED-WEB** — https://www.gta5-mods.com/scripts/twoplayermod-net-beta,
  beta, last updated July 2017). Same machine, extra USB gamepads, one
  game, one mission instance.
- **Approach to missions:** sidesteps the problem entirely — there is only
  one game and one mission script, so there is nothing to duplicate or
  sync. Extra players are extra peds in the *same* instance.
- **Failure mode / status:** abandoned 2017 beta; known issues are input /
  camera / seat limitations, not mission sync. **Not a network co-op
  solution and not a technique to borrow** — but it is the existence proof
  that "one instance, multiple players inside it" is the shape that works,
  which is the argument for ghost mode (A §6) over parallel instances.

### 5.4 FiveM / RageMP / GTA Online (why they do not help)

- **FiveM:** custom-server platform (Cfx.re, acquired by Rockstar 2023).
  Servers run Lua/JS/C# resources; story scripts are not run. No
  story-mode co-op resource exists that replays Rockstar's campaign
  (§4.5). **Failure mode for our purpose:** it solves multiplayer by
  abandoning the campaign, which is the thing StorySync exists to play.
- **RageMP / GTA Online:** RageMP is roleplay-focused custom servers
  (same abandon-the-campaign shape); GTA Online is Rockstar's own
  multiplayer with its own missions, not the story campaign. Neither runs
  `armenian1` cooperatively.
- **PS5 jailbreak co-op (Nov 2026):** a split-screen local co-op built by
  patching loaded ELF files in RAM
  (https://psx-place.com/threads/built-coop-gta5-on-a-native-ps5-jailbreak-13-6-and-lower.51662/),
  "complete the prologue … before applying the elf files", R3×2 to spawn
  player 2. Same-machine, same-instance — the TwoPlayerMod shape on
  console. Not portable to PC / network play; noted for completeness only.

### 5.5 Summary table — prior attempts

| Attempt | Approach to missions | Failure mode / ceiling |
|---|---|---|
| RAGECOOP (#35, #88) | One player starts; others use a 100% save; sync the host's entities | Duplicated entities explode (#35); mission NPCs read as enemies on other clients (#88); soft-lock when the non-host's game lacks an expected NPC |
| GTACoop (oldnapalm fork) | Same shape: SHVDN sync, share-world, one starter implied | Same ceiling; no mission-duplication fix in any release; last release Apr 2024 |
| TinyMP | GTACoop fork + in-game hosting | Inherited GTACoop's ceiling; defunct |
| TwoPlayerMod | One machine, one instance, extra controllable peds | Works by not being networked; abandoned 2017 beta |
| FiveM / RageMP | Don't run story scripts; write new missions in Lua | No campaign co-op at all |
| PS5 jailbreak co-op | Same-machine split-screen via RAM patching | Console-only, local-only, prologue must be completed first |

**The pattern:** nobody has shipped "two games, one mission instance."
Every networked attempt converged on "one starter + tag along," and the
tag-along experience degrades exactly at the two points #35 and #88 name.
StorySync v3's ghost mode + hide-only + detect-and-relocate is an attempt
to push past that ceiling from inside the same architecture, not a new
architecture — which is why the ranked table in the verdict puts the
SHVDN-only relocate first: it is the smallest step past where everyone
else stopped.

---

## 6. What needs a Windows test (checklist, D-thread only)

Tests T-R1–T-R7 are in §3.6. Additional D-thread tests:

| # | Test | What it settles |
|---|---|---|
| T-D1 | Hook feasibility spike (only if T-R1 fails on the 1-frame window): a throwaway C++ ASI that MinHooks one native (`CREATE_VEHICLE`) and logs its `NativeContext` args, on Legacy 3889. | Whether handler resolution + arg parsing works at all on the target build, before any product code is written. Go/no-go for §2. |
| T-D2 | Binary-patch spike (only if a mission needs it): change one float constant in a copy of a mission `.ysc`, load via `mods/` mirrored `script_rel.rpf`, confirm the game loads it and the spawn moves. | Whether §4.2–4.3 works on 3889 at all. |
| T-D3 | Relationship-group check on a synced mission ped (follows #88): on the non-host, log the relationship / red-dot state of the host's Lamar/Ron copy, then apply `SET_RELATIONSHIP_BETWEEN_GROUPS` and re-check. | Whether #88's failure mode is fixable from SHVDN, and what the correct group mapping is. |
| T-D4 | Confirm `START_NEW_SCRIPT` + relocate interaction: non-host starts its own `armenian1` instance *and* relocates (not hides) its entities — does its local mission pass, and does the host see a second Lamar? | Whether "full integration" (local instance + relocated duplicates) is even coherent, or whether ghost mode remains the only coherent shape. This is the test the user's Nov 30 direction ("actually in it, not ghost mode") ultimately needs. |

---

## 7. Sources

- **SHVDN API / events:** https://github.com/scripthookvdotnet/scripthookvdotnet/wiki/Getting-Started
  (3 events: Tick, KeyUp, KeyDown); https://github.com/scripthookvdotnet/scripthookvdotnet/wiki/How-Tos
  (creation methods only); https://github.com/scripthookvdotnet/scripthookvdotnet/blob/main/examples/ScriptInstance.cs
  (Tick/KeyDown/Aborted only); https://docsearch.algolia.com/mcp/docs/repo/scripthookvdotnet/scripthookvdotnet
  (dedicated thread; `worldGetAll*` SDK functions).
- **ScriptHookV SDK exports:** https://deepwiki.com/ivanmeler/OpenVHook/6-sdk-reference
  (23 functions, no hook/handler export); https://deepwiki.com/itsjustcurtis/MenyooSP/2.2-scripthookv-api-integration
  (same import list for MenyooSP).
- **SHVDN Enhanced internal hooking:** https://github.com/Chiheb-Bacha/ScriptHookVDotNetEnhanced/releases
  (v1.1.0.0 changelog — Hooking.cs, internal use only); https://www.gta5-mods.com/tools/script-hook-v-net-enhanced
  (MinHook.x64.dll required; internal hooking system).
- **MinHook:** https://github.com/TsudaKageyu/minhook (BSD-2-Clause, v1.3.3);
  https://reverseengineering.wiki/index.php/Library:MinHook (API list, short-function caveat).
- **Native hooking precedent:** https://www.mpgh.net/forum/thread/1055033-developer-mode-v0-2-dev-t-shirts-sctv-creator-incl-source-for-hooking-/page/2
  (`hookNative` + MinHook, short-native note).
- **Menyoo MinHook submodule:** https://github.com/greygxds/MenyooSP/blob/HEAD/README.md
  (submodules incl. MinHook; VS2022 build).
- **gtav-allin1 MinHook removal:** https://code.creeger.com/adam/gtav-allin1/commits/commit/7dcaca9765d3bfb70d8f6e694b0ed68756c8a8d2?page=3
  (pattern-scan + MinHook file-redirect "failed on Enhanced Edition", replaced by native API).
- **Blips:** https://deepwiki.com/colgate666/SurvivalModsRemaster/4.4-map-marker-system
  (entity blips follow; coord blips static); https://pyloaderv.readthedocs.io/en/latest/reference/natives/hud.html
  (`ADD_BLIP_FOR_ENTITY`).
- **Teleport idiom / task behaviour:** https://gta5.photography/manuals/teleporting
  (`SET_ENTITY_COORDS` via `Function.Call`); https://dev.to/tackk3/fifty-ways-to-fail-at-attaching-one-ped-to-another-6i
  (per-frame `SetEntityCoordsNoOffset` under an animation task, FiveM).
- **Decompilers (no compiler):** https://github.com/Sainan/GTA-V-Script-Decompiler;
  https://github.com/yubie-re/GTA-V-Script-Decompiler; https://git.l7y.media/slop/YscDecomp.git
  (decompiler only, CLI has no compile command); https://github.com/SourceModzZ/gta5-script-decompiler-patcher
  (decompiler + header byte patch, no compilation); https://github.com/Sainan/GTA-V-Decompiled-Scripts
  (decompiled corpus).
- **OpenIV mods folder:** https://geekchamp.com/how-gta-5-mods-work-and-why-some-need-script-hook-v-or-openiv/;
  https://gtasixonline.com/blog/how-modding-works-in-gta-5-a-beginner-s-guide (mirrored `mods/` path, originals unchanged).
- **FiveM resources:** https://help.tempest.net/en/article/how-to-install-mods-on-your-fivem-server-a-comprehensive-guide-ozyev5/;
  https://nexus-games.com/us/blog/how-to-add-script-fivem-server/ (Lua/JS/C# resources, `fxmanifest.lua`, `ensure`).
- **RAGECOOP #35:** https://github.com/RAGECOOP/RAGECOOP-V/issues/35 (fetched 2026-12-01).
- **RAGECOOP #88:** https://github.com/RAGECOOP/RAGECOOP-V/issues/88 (fetched 2026-12-01).
- **RAGECOOP standing position / release:** https://www.gta5-mods.com/scripts/ragecoop-v
  ("only one player can start the mission"); https://github.com/RAGECOOP/RAGECOOP-V/releases/tag/1.5.4.7
  ("Fixed explosions when remote and local vehicles exist at same position"); https://coopanything.app/games/grand-theft-auto-v/
  (story "Partly").
- **GTACoop:** https://github.com/oldnapalm/GTACoop (README, 627 commits);
  https://github.com/oldnapalm/GTACoOp/releases/tag/v0.9.4.7 (v0.9.4.7, Apr 2024);
  https://github.com/Guad (original, archived).
- **TinyMP:** https://www.gtaboom.com/gta-5-gets-co-op-mode-with-small-mod-e1f1;
  https://libertycity.net/files/gta-5/multiplayer/sort-hitsD/page-2/ (TinyMP v0.3.2, based on GTACoop).
- **TwoPlayerMod:** https://www.gta5-mods.com/scripts/twoplayermod-net-beta
  (up to 3 controllable characters, shared screen, beta 2017).
- **FiveM / co-op roundup:** https://gamerant.com/best-gta-5-mods-coop/ (FiveM, RageMP, TwoPlayerMod, GtaCoOp).
- **PS5 local co-op:** https://psx-place.com/threads/built-coop-gta5-on-a-native-ps5-jailbreak-13-6-and-lower.51662/
- **Anti-cheat / patch cadence:** https://modsafe.app/gta-v-legacy/ (SHV closes game on Online; 11 Legacy patches, ~1 per 58 days);
  https://pyloaderv.readthedocs.io/en/latest/faq.html (SHV refuses Online; BattlEye);
  https://gamemodeshop.com/blog/gta-5-mods-online-ban-risk (2017 Rockstar/Take-Two SP-mod position, secondary summary).
- **Prior threads in this repo:** `research/A-mission-start.md`,
  `research/B-duplicate-suppression.md` (hashes, gate conditions, and
  reflection results cited as VERIFIED-HERE there are not re-derived here).

## Summary for the parent

- **Ranked approaches:** (1) detect-and-relocate after spawn — most
  promising, SHVDN-only, ~1-frame latency; (2) hide-only — the safe floor
  from thread B; (3) native .ASI MinHook interception — possible in
  principle, rabbit hole (new C++ component, per-build handler resolution,
  NativeContext parsing, blunt rules at hook time); (4) patch-and-recompile
  `.ysc` — not feasible as recompilation.
- **Single most promising spawn approach:** detect-and-relocate (§3) — move
  the duplicate once, on first detection, ~5 m lateral to its spawn
  heading, vehicles first, never during a cutscene/synchronised scene,
  preserve heading and Z, zero velocity. Its go/no-go test is T-R1 (does
  1-frame overlap at Simeon's still explode?).
- **Does a .ysc compiler exist? No.** Decompilers exist (Sainan's,
  yubie-re, YscDecomp); nothing public compiles `.c` back to `.ysc`. The
  only real patch route is binary patching of float constants in the
  original `.ysc`, loaded via OpenIV's `mods` folder, distributed as a
  patcher the user runs on their own copy — per-mission, per-build hand
  work, and a static per-player variant, not a runtime offset parameter.
- **Prior attempts:** all networked co-op mods converged on "only one
  player starts the mission." RAGECOOP #35 (duplicated Simeon cars explode;
  soft-lock from a missing NPC even when duplication is dodged) and #88
  (mission NPCs read as enemies on other clients — relationship groups are
  per-game) are the two failure modes past that ceiling, and #88 is still
  unaddressed upstream. GTACoop/TinyMP share the ceiling; TwoPlayerMod and
  the PS5 hack dodge it by being same-machine/one-instance; FiveM dodges it
  by abandoning the campaign.
