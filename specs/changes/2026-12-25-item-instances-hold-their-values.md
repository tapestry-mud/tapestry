---
release: 0.2.3
specs: [persistence.md, items-and-containers.md, equipment-and-modifiers.md]
---

# Item Instances Hold Their Values in the Save

## Why

A healing draught carried through a logout healed nothing: `effect_data` is not a plain property,
so no save wrote it. An item's stat modifiers were lost the same way. Engine 0.2.2 fixed the
symptom by putting both back from the item's template on load.

That fix had the rule backwards. Once an item exists it is its own thing. The save is the only
record of what that one item is, and a template edited later must not reach back into items
players already carry. `template_id` on an instance says where it came from. It is not a source
of truth.

## What

A saved item gets two sections of its own beside `properties`:

```yaml
- id: 4f016e78-...
  name: a draught of red cherries
  properties:
    effect_id: core:instant-heal
    charges: 1
  effect_data:
    heal_hp: "25"
- id: 9c2b...
  name: a poacher's belt
  properties:
    slot: waist
  modifiers:
  - stat: MaxHp
    value: 12
```

- `effect_data` is written as the instance holds it, every key. The engine reads no meaning into
  the keys; the pack that applies the effect does. `heal_hp_percent: 50` would be saved and
  handed to scripts with no engine change.
- `modifiers` is the instance's stat bonuses as `stat` and `value`. On load each is rebuilt with
  the source `equipment:<item id>`, so taking the item off removes exactly its own bonus.
- An item with neither writes neither section.
- `properties` is unchanged: plain registered values only. The two properties stay registered
  transient, which now means "not in the properties bag", not "not saved".

The template restore from 0.2.2 is removed: `ItemTemplate.RestoreUnsaved` and the `ItemRegistry`
argument on `PlayerSerializer` are gone. Nothing on the load path looks at a template.

## Notes

- A save written by 0.2.2 or earlier has no sections. Its items load exactly as saved: a draught
  with its effect and no amount, a sword with no modifiers. Nothing fills the gap. Saves are
  disposable at this stage, so there is no migration.
- Plain values in `effect_data` come back from the file as text (`"25"`, `"true"`), which is
  also how content loads them, so a content-made item is unchanged by a reload. Core passes
  amounts through `Number()`. A value a script set on a live item as a number or a boolean is
  text after a reload; `"false"` is truthy in a script, so compare it as text.
- `effect_data` a script sets with `tapestry.world.setProperty` arrives as a JS object, not the
  plain map content makes. The engine's own readers (consuming the item, identify) only read the
  plain map, so on the live item they see nothing. The save writes it and the load rebuilds it
  as the plain map, so after a reload they do. That live gap is older than this change and no
  pack sets `effect_data` from a script today.
- A pack must not re-equip items or re-apply modifiers after a load. The older spec text advised
  that, from when modifiers were lost; doing it now would grant the bonus twice.
- Only a hand-edited save can hold an empty modifier entry or a `stat` that names no stat. Both
  are skipped on load.
- A worn item's bonus is still saved in the wearer's stats as before. The item's own `modifiers`
  section is what lets it show the bonus on EXAMINE and grant it again when taken off and put
  back on.
- Only player saves are covered. That is the only place the engine rebuilds an item from a save.
