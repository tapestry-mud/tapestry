---
release: 0.2.2
specs: [persistence.md, items-and-containers.md]
---

# Items Keep Their Template Values Through a Save

## Why

A healing draught bought, carried through a logout and then drunk healed nothing, and identify
could not say how much it would have healed. Its `effect_id` was in the save. Its `effect_data`
was not: the property is transient, and a save writes no transient property. The item was rebuilt
on load from the saved properties alone, so the amount was gone for good.

An item's stat modifiers were lost the same way. A worn sword kept giving its bonus, because the
wearer's stats are saved with the bonus in them. But the sword itself no longer carried its
modifiers, so EXAMINE and COMPARE showed none, and taking it off and putting it back on gave no
bonus at all.

Both were found reviewing the item inspection work, by a reviewer reading a real save file. Both
are older than that work.

## What

On load, each item that names a `template_id` gets back from its template what the save never
writes: the template's stat modifiers, and every template property the registry marks transient
(`effect_data` today). `PlayerSerializer.FromSaveData` does this through
`ItemTemplate.RestoreUnsaved`, right after the saved properties are applied.

Nothing the item already carries is replaced. A saved property always wins over the template.

## Notes

- Replaced in 0.2.3 by [item-instances-hold-their-values](2026-12-25-item-instances-hold-their-values.md).
  The values are now saved on the instance and nothing is restored from the template.

- An item with no `template_id`, or one whose template is no longer registered, loads exactly as
  it was saved. This is the same as before.
- The save format does not change. Nothing new is written.
- The modifiers come back as the template lists them. If a script gave one item modifiers that
  differ from its template, the template's come back after a load. Before this change that item
  came back with none.
- Only player saves are covered. This is the only place the engine rebuilds an item from a save.
- `PlayerSerializer` takes the `ItemRegistry` as an optional third constructor argument. Built
  without it, the serializer loads items as saved.
