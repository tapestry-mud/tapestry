---
release: unreleased
specs: [abilities.md]
---

# Abilities Say Whether They Are Hostile; Spells Are Cast

## Why

"Is using this on someone else an attack?" was answered three ways. The typed-command bridge
started a fight for any target that was not the actor. Resolution guessed from the ability's
shape (every skill, and any spell with `damage_dice` and no effect block). The core pack's CAST
kept a list of two spell names that were safe. A world pack's own healing spell started a fight,
and a spell that reads an item (identify) would have attacked a guard when typed at one.

Every active ability also became its own top-level command, spells included, so the command list
grew with the spellbook.

## What

**`hostile` on an ability.** `tapestry.abilities.register` reads an optional `hostile: true | false`.
`AbilityDefinition.IsHostile` is the one answer every caller reads. The pack's word wins. A pack
that says nothing gets the old guess, so abilities authored before the field behave as they did.
`getDefinition` hands `hostile` to scripts, which is how CAST reads it.

**The bridge starts a fight only for a hostile ability.** A skill its pack marks `hostile: false`
is queued at its target and leaves the peace alone.

**A spell gets no command of its own.** `AbilityCommandBridge.WireAll` skips category `spell`
unless the author set `command_name`. Spells are used through the pack's CAST command. Skills keep
their bare words, and stay hidden from a player with no proficiency in them, as before.

## Notes

- A creature that fights with a spell must now issue `cast <spell>` in its `battle_commands`, and
  the pack's CAST command must accept the mob role. Core's does. No shipped content issued a bare
  spell name.
- Resolution no longer has its own classifier. Target validity, the needs-a-fight rule and the
  retarget to the primary combat target all read `IsHostile`.
