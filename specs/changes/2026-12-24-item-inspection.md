---
release: 0.2.2
specs: [items-and-containers.md]
---

# Item Inspection: Weapon Damage, Compare, Identify

## Why

A player could not see what a weapon does, could not set two items side by side, and a world had
no way to hold something back about an item until the player earns the knowledge.

## What

`ItemInspector` is the one reader of an item's numbers for players. It reports a weapon's dice,
range, average and authored damage type through the getters combat uses, compares two items stat
by stat without ranking them, lists what is worn in an item's slot, and gathers what ordinary
looking leaves out (charges, how the item is used, its effect and the numbers authored for it in
`effect_data`, hit bonus, attack speed, armor by damage type, and the item's authored `identify`
lines).

`tapestry.inventory` gains `inspectItem`, `wornInSlotOf`, `compareItems` and `identifyItem`, and
`examineItem` gains a `damage` block. `held` is a new argument type: something the actor carries
or wears. `identify` is a new engine-registered ListString item property.

An ability may now be aimed at an item. The death check after an ability leaves items and
containers alone, since a thing has no hit points to lose.

## Notes

- The engine has no proc mechanic. A proc chance on an item is authored `identify` text.
