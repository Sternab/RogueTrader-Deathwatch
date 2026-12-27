# Deathwatch - Design Notes

Technical notes for players and fellow modders. Written to answer the questions a curious modder
would ask before (or instead of) reading the source.

## Design principles

- **Data-first.** The mod includes 194 blueprints and nine registered blueprint patches.
  [PATCHES.md](Assets/Modifications/DeathwatchMod/Blueprints/PATCHES.md) lists the changes to vanilla data.
- **Scope.** The custom character uses the Deathwatch race. Terminator Honours also checks
  eligible Astartes, including Ulfar and qualifying Renegade Astartes. Equipping the suit
  activates its dedicated rig. Removing it restores the Marine's regular appearance.
- **All-or-nothing loading.** If a game update breaks a patch target, the mod unpatches itself and logs
  "game version incompatible" instead of half-working.

## Terminator equipment and movement

The game loads the prebuilt rig from `TerminatorPrototype/terminator-native.bundle`.
The hero, progression, hand restrictions and one-time equipment grants are handled by the
gameplay scripts. The runtime manifest maps the Chapter suits and the equipment blueprints.
Keep these identifiers stable when updating the mod so existing saves retain their items.

Charge uses a temporary 2×2 footprint for path and target checks before combat. Ordinary
exploration keeps its one-tile blocker. The animation selector checks the active ability
as well as the movement agent because the game can pick a clip before it sets the charge flag.

Rogue Trader uses the locomotion layer's speed for navigation as well as animation.
The Terminator has separate exploration and combat layers. In exploration, a short walk
uses 2 m/s, an ordinary run reaches 7 m/s and a sprint reaches 9 m/s. The run and sprint
ease in and brake over the final three metres of path. Playback follows the movement
agent's speed through turns. Keep the exploration wrapper separate from the combat
wrapper because Charge tests the identity of that wrapper.

## "Isn't the chapter pauldron just a fake shoulder pad rendered over the real one?"

No, and this was verified against the decompiled engine, not vibes. Rogue Trader's character system
composes a unit from EquipmentEntities (EEs) in two passes, both driven by the EE `Layer` field:

1. **Geometry:** one mesh per body-part slot. The highest-Layer part evicts lower ones from the slot
   (`Character.UpdateCharacter`), and everything is combined into a single SkinnedMeshRenderer
   (`Character.BuildMesh`). Our Layer-201 pauldron EE replaces the armour's Layer-200 spaulder in the
   slot. One spaulder is ever drawn. There is no stacking and no z-fighting.
2. **Texture:** each body-part type owns a fixed rectangle of the character's runtime texture atlas, and
   textures composite into it in Layer order (`CharacterAtlas.Build`). This is the same machinery that
   bakes a scar or tattoo over skin. Our pauldron EEs additionally set `ShowLowerMaterials: 0`, so the
   base spaulder's texture is not even included in the bake.

This is a first-class vanilla authoring pattern, not a mod trick: the game ships ~149 scar EEs at
Layer 3 (Ulfar's own face scar among them), tattoo and implant-port EEs, and, as the direct precedent,
`EE_CosmeticDirt1_M_SM`: an Owlcat-authored Layer-300 EE that composites a texture over the space marine
armour's own regions, including the exact Spaulders slot this mod uses. Dozens of vanilla EEs sit at
exactly Layer 201.

The alternative ("proper" per-chapter clones of the complete armour EE) would require physically
re-shipping all 14 meshes and 42 textures of the armour inside the mod, per chapter, for zero visual
difference. That would be a far worse outcome for everyone.

## Compatibility

**What this mod changes for everyone (marine or not):**

- Adds 11 portraits and four voices (DW Space Marine, DW Apothecary, Ulfar, Terminator) to standard character
  creation. By design: they are usable by human characters too.
- Patches 5 vanilla blueprints as data (CharGenRoot, the Sanctioned Psyker chargen selection, one
  Chapter 3 dialogue cue, the Space Marine immunity feature's display text, Ulfar's voice name).
  Patch-style mods compose: another mod patching the same blueprints is fine in any load order. A mod
  that fully replaces one of these blueprints will suppress this mod's edits to it (most visibly, the
  DW portraits and voices vanish); load order cannot fix that.
- The psyker chargen selection's prerequisite composition becomes **Or**. Modders adding their own
  prerequisites to `SanctionedPsyker_Selection` should account for this.
- Everything else (dynamic size, weapon scaling, the force-sword allowance) applies only to this
  mod's marine. Vanilla Ulfar/Uralon and other mods' Space Marines are untouched,
  including the vanilla rule that keeps force swords off Astartes.

**Save dependence:**

- Any save containing a Custom Space Marine, including a marine mercenary hired into an otherwise
  vanilla campaign, permanently requires this mod. Uninstalling breaks that save.
- Saves without a marine are unaffected and safe to uninstall from.

**Game updates:** if a patch changes character-creation internals, the mod disables itself cleanly at
load and logs `[Init][ERR] ... Deathwatch disabled itself` rather than half-working.

**Keybinds:** none. The mod binds no hotkeys.

## For modders reading the source

- `Scripts/DeathwatchModMain.cs` is the hub (entry point, shared state, the `Chapters[]` table, the
  centralised marine-identity tests). Patch classes live in concern files under `Chargen/`, `Visuals/`
  and `Gameplay/`, named `TargetType_Method[_Purpose]_Patch` so you can grep by the method being
  patched.
- `Blueprints/PATCHES.md` documents every `.jbp_patch` (targets, operations, maintenance invariants).
- Logging: every mod line is on the `Deathwatch` log channel with an `[Area]` subsystem tag (the channel
  already supplies the mod name, so messages do not repeat it); errors log at Error severity via
  `LogError` with the exception attached. Search `GameLogFull.txt` for `Deathwatch`.
