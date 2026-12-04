# StorySync v4 — Damage-trap hardening (design + exact patch text, NOT applied)

**Status: DESIGN ONLY. Nothing in this doc has been applied to any file.
DEFAULT OFF — gated behind EntityPool v3's first Windows build.**

Do not implement this until EntityPool v3 has built on Windows and passed
its first in-game test (shadow matching works, shadows un-hide on mission
end, no mission fails from hiding alone). The damage trap changes what a
shadowed entity can *suffer*, not just what it looks like; landing it on
top of an unverified v3 would make any v3 failure uninterpretable (was the
mission failure the shadow, or the trap?). One variable at a time.

## 1. The RDR2 invariant, and how it adapts to parallel instances

RDR2-coop's damage-trap invariant (`MirrorWorld.cs` header, deep-read
§1.5): **the area owner is the sole authority on damage and death.**
A mirror copy on a follower's game cannot die locally — max health 10,000
(`Peds.TrapHealth`), health loss vs the owner's health % is trapped and
relayed to the owner as a `Hit`, the owner decides who dies; a copy that
dies locally but not by the local player is resurrected in place; mission
allies are protected (guest hits on allies dropped, their copies
invincible/undamageable). NPC shots are cosmetic locally, real only at the
owner.

In our PARALLEL model there is no area owner and no Hit relay — both
players run the same mission script locally, and the host's copy is the
one that matters. The adapted invariant is:

> **A shadowed local copy must not be able to die locally and fail the
> local mission. The host's copy is the one that can die, and its fail
> propagates via the director (MissionFailed propagation).**

Concrete failure the trap prevents: in armenian1, the non-host's local
Lamar is shadowed (hidden, kept alive) while the host's Lamar is the
synced, visible one. A stray bullet / explosion / traffic hit on the
non-host's *hidden* Lamar today can still damage it — the local mission
script sees its own Lamar die and fails the non-host's instance, even
though the host's mission is fine and the player saw nothing. Same for a
shadowed mission vehicle: hidden Simeon car takes a stray hit, local
instance fails. The trap makes that impossible by construction.

What we deliberately do NOT port from RDR2: the health trap + Hit relay
(max health 10,000, damage trapped and sent to the owner, owner applies
it). In parallel instances there is no owner to relay to — the host's
copy takes real damage in the host's game already, and relaying the
non-host's stray hits to the host would double-count damage the host's
game already simulated. The parallel trap is therefore *local-only
invulnerability while shadowed*, not a relay. If a future design wants
cross-instance damage credit, that is a separate wire message, not this
patch.

## 2. The patch (exact text)

One choke point: `MissionGateV3.Shadow()` / `Unshadow()` in
`StorySync/Client/MissionGateV3.cs` (compiled into `RageCoop.Client.dll`
— see EntityPool-v3-PATCH-NOTE.md §1). Every shadowed entity enters
through `Shadow()` and leaves through `Unshadow()`; no EntityPool change
is needed for the trap itself. The patch adds a gate flag, extends the
shadow entry to remember prior state, and sets/restores invincibility +
damage proofs.

### 2a. Gate flag — add next to `DisableCollisionOnShadow` (MissionGateV3.cs ~L100)

```csharp
/// <summary>
/// Damage-trap (EntityPool-v4-DAMAGE-TRAP.md): while true, newly
/// shadowed mission peds/vehicles are made invincible + damage-proof
/// locally (Shadow()), and restored on un-shadow (Unshadow()).
/// DEFAULT OFF. Gated behind EntityPool v3's first Windows build:
/// do not flip until v3 shadow matching is verified in-game.
/// When OFF, Shadow()/Unshadow() behave exactly as v3.
/// </summary>
public static bool DamageTrapEnabled = false;
```

### 2b. Extend the shadow entry (MissionGateV3.cs ~L257)

```csharp
private struct ShadowEntry
{
    public int RemoteId;
    public bool IsPed;
    public bool CollisionWasDisabled;
    // v4 damage-trap: prior damage state, restored by Unshadow().
    // Recorded only when the trap was applied (DamageTrapApplied).
    public bool DamageTrapApplied;
    public bool WasInvincible;
    public bool WasBulletProof;
    public bool WasFireProof;
    public bool WasExplosionProof;
    public bool WasMeleeProof;
    public bool WasCollisionProof;
}
```

### 2c. Apply in Shadow() (MissionGateV3.cs ~L726)

Insert after the collision block, before `entity.IsVisible = false`:

```csharp
// v4 damage-trap: while shadowed, the local copy cannot die locally
// (see EntityPool-v4-DAMAGE-TRAP.md). Prior state is saved so
// Unshadow() restores exactly what was there — a mission ped that
// was already invincible stays invincible; one that was not goes
// back to vulnerable. Never throws (each setter is guarded).
bool damageTrapApplied = false;
bool wasInvincible = false;
bool wasBulletProof = false;
bool wasFireProof = false;
bool wasExplosionProof = false;
bool wasMeleeProof = false;
bool wasCollisionProof = false;
if (DamageTrapEnabled)
{
    try { wasInvincible = entity.IsInvincible; } catch (Exception) { }
    try { wasBulletProof = entity.IsBulletProof; } catch (Exception) { }
    try { wasFireProof = entity.IsFireProof; } catch (Exception) { }
    try { wasExplosionProof = entity.IsExplosionProof; } catch (Exception) { }
    try { wasMeleeProof = entity.IsMeleeProof; } catch (Exception) { }
    try { wasCollisionProof = entity.IsCollisionProof; } catch (Exception) { }
    try
    {
        // Natives (verified in SHVDN3 .188 by reflection, 2026-12-03):
        // SET_ENTITY_INVINCIBLE 0x3882114BDE571AD4,
        // SET_ENTITY_PROOFS 0xFAEE099C6F890BB8.
        // The SHVDN properties below wrap exactly those natives.
        entity.IsInvincible = true;
        entity.IsBulletProof = true;
        entity.IsFireProof = true;
        entity.IsExplosionProof = true;
        entity.IsMeleeProof = true;
        entity.IsCollisionProof = true;
        damageTrapApplied = true;
    }
    catch (Exception)
    {
        // Partial application: restore whatever was set, best effort,
        // and record the trap as NOT applied so Unshadow() does not
        // "restore" a state we never saved.
        try { entity.IsInvincible = wasInvincible; } catch (Exception) { }
        try { entity.IsBulletProof = wasBulletProof; } catch (Exception) { }
        try { entity.IsFireProof = wasFireProof; } catch (Exception) { }
        try { entity.IsExplosionProof = wasExplosionProof; } catch (Exception) { }
        try { entity.IsMeleeProof = wasMeleeProof; } catch (Exception) { }
        try { entity.IsCollisionProof = wasCollisionProof; } catch (Exception) { }
        damageTrapApplied = false;
    }
}
```

And in the `ShadowEntry` construction at the end of `Shadow()` (~L773),
add:

```csharp
entry.DamageTrapApplied = damageTrapApplied;
entry.WasInvincible = wasInvincible;
entry.WasBulletProof = wasBulletProof;
entry.WasFireProof = wasFireProof;
entry.WasExplosionProof = wasExplosionProof;
entry.WasMeleeProof = wasMeleeProof;
entry.WasCollisionProof = wasCollisionProof;
```

### 2d. Restore in Unshadow() (MissionGateV3.cs ~L779)

Insert after the `entity.IsVisible = true` block, before the
collision-restore block:

```csharp
// v4 damage-trap: restore the exact prior damage state, but only if
// this shadow applied the trap. (A shadow recorded while the trap
// was OFF restores nothing.)
if (hadEntry && entry.DamageTrapApplied)
{
    try { entity.IsInvincible = entry.WasInvincible; } catch (Exception) { }
    try { entity.IsBulletProof = entry.WasBulletProof; } catch (Exception) { }
    try { entity.IsFireProof = entry.WasFireProof; } catch (Exception) { }
    try { entity.IsExplosionProof = entry.WasExplosionProof; } catch (Exception) { }
    try { entity.IsMeleeProof = entry.WasMeleeProof; } catch (Exception) { }
    try { entity.IsCollisionProof = entry.WasCollisionProof; } catch (Exception) { }
}
```

Note: `Unshadow()` already removes the shadow entry first
(`_shadows.Remove(handle)`) and reads `hadEntry`/`entry` from the
removed entry — the restore above uses those locals, so no new lookup
is needed. `ClearShadows()` / `ClearShadowsFromWorld()` both funnel
through `Unshadow()`, so mission-end un-hiding restores damage state
automatically. No other call site needs a change.

## 3. Exact call sites (where shadowed entities enter / leave)

| Site | File | What happens there |
|---|---|---|
| `Shadow()` ~L726 | `StorySync/Client/MissionGateV3.cs` | Trap APPLIED (patch §2c). Single choke point for all new shadows. |
| `Unshadow()` ~L779 | `StorySync/Client/MissionGateV3.cs` | Trap RESTORED (patch §2d). Called by Sweep (remote gone / excluded), ClearShadows (mission end / host transfer / disconnect). |
| `TryShadowAtPickup()` ~L375 | `StorySync/Client/MissionGateV3.cs` | Calls `Shadow()` on match — no change needed; the trap rides along. |
| `Sweep()` ~L420 | `StorySync/Client/MissionGateV3.cs` | Re-validates shadows; un-shadows via `Unshadow()` — no change needed. |
| Ped pickup ~L550, vehicle pickup (EntityPool-v3-PATCH-NOTE.md §2b) | `RageCoop.Client/Sync/EntityPool.cs` | Calls `TryShadowAtPickup()` in shared mode — NO EntityPool change needed for the trap. Do not add one. |
| `SyncedPed` spawn (~L239–265) | `RageCoop.Client/Sync/Entities/Ped/SyncedPed.cs` | Precedent only: synced peds already use `IsInvincible` / `IsExplosionProof` properties (player peds + `IsInvincible` flag). Shadowed entities are NOT in the pool, so SyncedPed never touches them — the trap and SyncedPed's flags cannot fight. |

No server change. No new wire event. No change to `MissionGateV3.cs`
placement (still compiled into `RageCoop.Client.dll`, NOT into
`StorySync.Client.dll`).

## 4. Trade-off (state it plainly)

**While the trap is on, the non-host's instance can never fail via its
own shadowed Lamar / shadowed mission vehicle.** That is the point — but
it is also a real loss of local failure signal:

- If the host's Lamar dies (real fail), the non-host's instance does NOT
  fail on its own: its Lamar is invincible and hidden. The fail must
  arrive from the host via MissionFailed propagation (director /
  MissionEndedBroadcast with a fail outcome). If that propagation is
  broken or slow, the non-host keeps playing a mission the host has
  already failed — a confusing, possibly long-lived desync. The Windows
  test must verify fail propagation end-to-end WITH the trap on (see §5,
  test T-D4c).
- The trap also masks genuine local bugs: a shadow that should have been
  un-shadowed (remote gone, local copy now the only copy) stays
  invincible until the next sweep un-shadows it and restores state. The
  sweep runs ~0.5 s, so the window is short — but a sweep failure would
  leave an invincible ped behind. `Unshadow()` restores on every exit
  path, including `ClearShadowsFromWorld()` on disconnect; there is no
  exit path that skips restore except a crash, in which case the game
  process is gone anyway.
- Proofs are local-only: they change nothing on the host's game and
  nothing on the wire. The host's copy takes real damage in the host's
  game exactly as before.
- The trap does NOT protect the non-host's *unmatched* locals (visible,
  unsynced — `TryShadowAtPickup` NoMatch/Deferred) or pre-lock locals
  left syncing (DETACH-GAP). Those can still die locally and fail the
  local instance. That is a known hole, not an oversight: the trap
  applies where the shadow exists, and nowhere else.

## 5. Gating condition + Windows test plan

**Gating condition (all three must hold before flipping
`DamageTrapEnabled = true` on Windows):**

1. EntityPool v3 has its first Windows build, and shadow matching is
   verified in-game (matched locals hide, unmatched stay visible,
   shadows un-hide on mission end — EntityPool-v3-PATCH-NOTE.md §6).
2. The v3 grace period + rogue-delete split is verified (a rogue local
   mission still deletes; a shared mission never deletes).
3. MissionFailed propagation from host to non-host is verified WITHOUT
   the trap (non-host learns of a host fail promptly via
   MissionEndedBroadcast) — because the trap removes the non-host's
   local fail signal, the propagated signal must already work.

**Tests (T-D4 series, armenian1 first, then tonya1):**

- **T-D4a (trap holds):** trap ON, non-host in armenian1. Shoot / explode
  the spot where the shadowed Lamar stands (hidden). Local mission must
  NOT fail; Lamar's local copy must still exist afterwards (check via
  log / un-shadow on mission end — it un-hides alive).
- **T-D4b (restore):** trap ON, end the mission (pass). The un-shadowed
  Lamar must be damageable again afterwards (shoot it in free roam —
  it should take damage normally). Confirms `Unshadow()` restored the
  prior state rather than leaving it invincible.
- **T-D4c (fail still propagates):** trap ON, host fails armenian1
  (let Lamar die in the host's game). The non-host must learn of the
  fail via MissionEndedBroadcast and leave the mission — NOT keep
  playing an already-failed mission with an invincible hidden Lamar.
- **T-D4d (vehicle):** trap ON, tonya1. Damage the shadowed tow truck /
  target car area on the non-host; local instance must not fail.
- **T-D4e (off = v3):** trap OFF, repeat T-D4a — the local mission
  SHOULD be able to fail from the shadowed copy (documents the bug the
  trap fixes; if it does not fail, the trap may be unnecessary for that
  mission and the gate can stay off).

## 6. Natives verified (reflection, SHVDN3 .188, 2026-12-03)

| Native | Hash enum value | Present in .188? |
|---|---|---|
| `SET_ENTITY_INVINCIBLE` | `0x3882114BDE571AD4` | YES |
| `SET_ENTITY_PROOFS` | `0xFAEE099C6F890BB8` | YES |

The patch uses the SHVDN properties `Entity.IsInvincible`,
`IsBulletProof`, `IsFireProof`, `IsExplosionProof`, `IsMeleeProof`,
`IsCollisionProof` (all present on `GTA.Entity` in .188, verified by
reflection — they wrap `SET_ENTITY_INVINCIBLE` / `SET_ENTITY_PROOFS`),
so no raw `Function.Call` is needed. If a future Windows test shows a
property does not reach the native (e.g. proofs need the combined
`SET_ENTITY_PROOFS` call), replace the six property sets with one
`Function.Call(Hash.SET_ENTITY_PROOFS, entity.Handle, bulletProof,
fireProof, explosionProof, collisionProof, meleeProof, steamProof,
smokeProof, waterCannonProof)` for apply and the saved values for
restore — verify the argument order against the .188 native signature
before using it; do not guess it.

## 7. What is deliberately NOT in this patch

- No Hit relay (no damage is sent to the host; the host's copy takes
  real damage in its own game already).
- No health trap (no max-health 10,000, no resurrect-in-place) — the
  invincible+proofs trap is the whole mechanism; a health trap would
  only add a second, redundant layer.
- No trap for synced (visible, in-pool) entities: those are the host's
  copies on the non-host, driven by SyncedPed — their damage state is
  SyncedPed's business (`IsInvincible` flag, SyncedPed.cs:264-265).
- No change to the DETACH-GAP (pre-lock locals left syncing) — the trap
  does not cover them (§4).
- No companion-play interaction: the guest drives their own local copy
  of companion peds in the parallel model; the trap covers the shadowed
  copy, not the driven one.
