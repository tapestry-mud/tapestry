---
capability: quests
last-updated: 2026-12-23
---

# Quests

## Overview

The quest system spans `src/Tapestry.Engine/Quests/`,
`src/Tapestry.Scripting/Modules/`, `src/Tapestry.Scripting/PackLoader.cs`
(quest YAML loading), and `src/Tapestry.Server/Modules/`
(`QuestStartupModule`, `QuestScriptCoverageVerifier`). It provides a
stage-and-objective model
for player quests, event-driven objective tracking, reward dispatch on
completion, per-player YAML persistence, and a JS scripting surface for pack
authors. The engine carries no hardcoded quest content; all quest definitions
are loaded from pack `quests/` directories at startup.

Out of scope here: GMCP quest-marker delivery (see gmcp.md), pack
registration seal/conflict resolution (see registries-and-seal.md),
character save layout (see persistence.md).

---

## Behavior

### Definition Model

- A `QuestDefinition` has: `id`, `name`, `type` (default `"side"`),
  optional `giver` (NPC template ID), `repeatable` (default false),
  `abandonable` (default true), `secret` (default false), optional `script`
  path, `prereqs`, a list of `stages`, and a `rewards` block.
  (src/Tapestry.Engine/Quests/QuestDefinition.cs)

- A `QuestStage` has an `id`, `description`, optional `hint`, and a list of
  `QuestObjective` entries. (src/Tapestry.Engine/Quests/QuestStage.cs)

- A `QuestObjective` has: `id`, `type`, `target`, optional `npc`, `count`
  (default 1), and `description`.
  (src/Tapestry.Engine/Quests/QuestObjective.cs)

- `QuestPrereqs` supports: `min_level` (int), `class` (string),
  `quests_completed` (list), `quests_not_completed` (list).
  (src/Tapestry.Engine/Quests/QuestPrereqs.cs)

- `QuestReward` supports: `xp` (int), `gold` (int), `items` (list of
  template IDs), `abilities` (list of ability IDs), `class_unlock` (string),
  `race_unlock` (string). (src/Tapestry.Engine/Quests/QuestReward.cs)

### Registration

- In production, quest YAML files are loaded by `PackLoader` via the `quests:`
  glob in each pack manifest. `PackLoader.LoadQuests` iterates the matched
  files, deserializes each as a `QuestDefinition` via `YamlContentLoader`,
  sets `PackDirectory` to the pack root, then registers the definition via
  `QuestRegistry.Register`. Malformed files log a warning and are skipped;
  they do not abort pack loading. (PackLoader.cs:246)

- Objectives that have no explicit `id` in YAML are auto-assigned an ID of
  `{stage.id}-{obj.type}-{index}`. (QuestRegistry.cs:47)

- `QuestRegistry.Register(quest)` is the runtime/test entry point for
  adding quests programmatically; it also runs the auto-ID pass.
  (QuestRegistry.cs:39)

- Each loaded `QuestDefinition` has its `PackDirectory` set to the pack
  root so the coverage verifier can resolve relative `script:` paths.
  (QuestRegistry.cs:28; commit 0f428ec)

### Accept / Lifecycle

- `QuestService.AcceptQuest(player, questId)` is the single entry point for
  granting a quest. It returns an `AcceptQuestResult` enum:
  `Accepted`, `AlreadyActive`, `AlreadyCompleted`, `PrereqNotMet`,
  `CapReached`, or `NotFound`. (QuestService.cs:50)

- Prereq evaluation order: min level, then class, then quests_completed, then
  quests_not_completed. Level is read from the `"main"` key of the entity's
  level map; missing level is treated as 1. (QuestService.cs:323)

- The active-quest cap (`QuestConfig.ActiveCap`) applies only to abandonable
  quests. Non-abandonable quests always bypass the cap.
  (QuestService.cs:75; QuestServiceTests.cs:AcceptQuest_NonAbandonable_BypassesCap)

- On accept, `StageIndex` is set to 0 and objective states are initialized
  with `Current = 0`, `Required = obj.Count`.
  (QuestService.cs:91; QuestServiceTests.cs:AcceptQuest_InitializesObjectiveStates)

- A `quest.started` event is published on every successful accept. The event
  includes a `bannerText` field unless the quest is `secret`, the call was
  `silent: true`, or the script's `onGranted` hook returned true.
  (QuestService.cs:106;
  QuestServiceTests.cs:AcceptQuest_BannerText_UsesPanelRenderer_WhenNotSecret,
  AcceptQuest_NoBannerText_InEvent_WhenSilent,
  AcceptQuest_NoBannerText_InEvent_WhenQuestIsSecret,
  AcceptQuest_NoBannerText_InEvent_WhenScriptOnGrantedReturnsTrue)

- State is persisted immediately after every successful accept.
  (QuestService.cs:134; QuestServiceTests.cs:AcceptQuest_SavesQuestState)

- The banner is a panel rendered by `PanelRenderer`, as wide as the player's
  output up to 80 columns. It shows the quest name, type, current stage
  description, per-objective progress counters, and tracking footer. A title
  too long to share a row with the type wraps as text instead of overflowing.
  (QuestService.cs:971;
  QuestServiceTests.cs:AcceptQuest_BannerText_UsesPanelRenderer_WhenNotSecret)

### Objective Advancement

- `QuestService.AdvanceObjective(playerId, questId, objectiveId, amount)`
  clamps `Current` to `Required` and calls the `onObjectiveAdvanced` script
  hook and publishes `quest.objective.advanced`.
  Already-complete objectives are silently skipped. (QuestService.cs:139)

- When all objectives in the current stage are complete and a next stage
  exists, `AdvanceStage` replaces objective states, fires the
  `onStageAdvanced` script hook, and publishes `quest.stage.advanced`.
  (QuestService.cs:267; QuestServiceTests.cs:AdvanceObjective_AdvancesStage_WhenAllObjectivesInStageMet)

- When the last stage completes, `CompleteQuest` is called: the active entry
  is removed, the quest ID is added to the `Completed` set, rewards are
  dispatched, the `onCompleted` hook fires, `quest.completed` is published,
  and state is persisted.
  (QuestService.cs:292; QuestServiceTests.cs:AdvanceObjective_CompletesQuest_WhenAllObjectivesMet)

- `QuestHandler` renders stage-advanced and quest-completed announcements
  through `PanelRenderer`. Stage panels include the stage description;
  completion panels include XP, gold, and class-unlock rewards when present.
  (QuestHandler.cs;
  QuestHandlerTests.cs:StageAdvanced_NotificationUsesPanelRenderer,
  QuestHandlerTests.cs:Completed_NotificationUsesPanelRenderer)

- `AdvanceMatchingObjectives(playerId, objectiveType, predicate)` fans out
  across all active quests in the current stage, advancing any objective
  whose `Type` matches and whose definition passes the predicate.
  (QuestService.cs:196)

### Objective Types and Watcher

- `QuestObjectiveWatcher` subscribes to four events at startup:
  - `mob.killed` -- advances `kill` objectives matching `templateId`.
    (QuestObjectiveWatcher.cs:37)
  - `entity.item.picked_up` -- advances `collect` objectives matching
    `templateId`; also triggers `quest_grant` item property.
    (QuestObjectiveWatcher.cs:44)
  - `entity.item.given` -- advances `deliver` objectives matching both
    `Target` (item template) and `Npc` (receiver template).
    (QuestObjectiveWatcher.cs:78)
  - `player.moved` -- advances `visit` objectives matching `new_room_id`;
    also triggers `quest_grant` room property. (QuestObjectiveWatcher.cs:88)

- Items carrying a `quest_grant` property value auto-grant the named quest
  when the player picks them up. Rooms carrying a `quest_grant` property
  auto-grant the named quest on entry. (QuestObjectiveWatcher.cs:51, 95;
  commit 295ee0e)

- Items may carry a `quest_advance` event data value in format
  `{packId}:{questId}:{objectiveId}`, triggering a direct single-increment
  advance on pickup. (QuestObjectiveWatcher.cs:61)

### Abandon

- `AbandonQuest(playerId, questId)` silently does nothing if the quest
  definition has `Abandonable = false` or is not found.
  (QuestService.cs:233; QuestServiceTests.cs:AbandonQuest_Ignored_WhenNotAbandonable)

- On successful abandon, the active entry is removed, `quest.abandoned` is
  published, and state is persisted. (QuestService.cs:247)

### Reward Dispatch

- `QuestRewardDispatcher.Dispatch` applies rewards in this order: xp, gold,
  abilities, class_unlock, race_unlock, items.
  (QuestRewardDispatcher.cs:29)

- XP is granted via `IQuestProgressionService.GrantExperience` on the
  `"main"` track with source `"quest"`. (QuestRewardDispatcher.cs:33)

- Gold is added via `IQuestCurrencyService.AddGold` with reason
  `"quest_reward"`. (QuestRewardDispatcher.cs:38)

- Each ability is taught via `IQuestProficiencyService.Learn` at initial
  proficiency 1. (QuestRewardDispatcher.cs:43)

- `class_unlock` and `race_unlock` set `"class"` and `"race"` properties
  directly on the player entity. (QuestRewardDispatcher.cs:47)

- Item rewards are created via `IQuestItemRegistry.CreateItem` and silently
  placed in inventory. Null items (unknown templates) are skipped.
  (QuestRewardDispatcher.cs:57)

- Rewards require the player entity to be in `_playerCache`. `_playerCache` is
  populated in `AcceptQuest` (QuestService.cs:89) but is never repopulated on
  player login. After a server restart, `CompleteQuest` skips reward dispatch
  (the player entity is absent from the cache) while still publishing
  `quest.completed` -- rewards are permanently lost for non-repeatable quests
  completed post-restart. The player name fallback also causes save files to
  land at `players/{guid}/quests.yaml` rather than the correct path.
  (QuestService.cs:297)

### Persistence

- Quest state is persisted to
  `{savePath}/players/{playerName_lowercase}/quests.yaml`.
  (QuestPersistenceService.cs:113; commit 642fe96)

- On `player.login`, the persistence service loads the file and sets the
  in-memory `QuestStateRepository` entry. Login detection requires a
  `playerName` field in the event data. (QuestPersistenceService.cs:54)

- On load, orphan removal strips active and completed entries whose quest IDs
  are no longer in the registry. Orphan removal is skipped if the registry
  is empty, to avoid wiping all quests before packs have loaded.
  (QuestPersistenceService.cs:98)

- YAML is serialized/deserialized with underscored naming conventions.
  `QuestObjectiveState.Complete` is `[YamlIgnore]` and is always derived
  from `Current >= Required`. (QuestObjectiveState.cs:14)

### Quest Marker Service

- `QuestMarkerService.HasQuestMarker(playerId, templateId)` returns true if
  the template matches any active non-secret quest's giver, a current-stage
  `deliver` objective's `Npc`, or a current-stage `collect` objective's
  `Target`. (QuestMarkerService.cs:20)

- Kill objective targets are intentionally excluded from markers to avoid
  marking every hostile mob in the area.
  (QuestMarkerService.cs:67 comment)

- `GetQuestMarkersForRoom` returns a list of `QuestMarker(entityId,
  templateId, questId)` records for room entities that are quest targets.
  (QuestMarkerService.cs:33)

### Script Coverage Verifier

- `QuestScriptCoverageVerifier.Verify()` runs at boot (before
  `QuestPersistenceService.Start()` and `QuestObjectiveWatcher.Start()`).
  (QuestStartupModule.cs:35)

- For every quest with a `script:` field and a non-null `PackDirectory`,
  the verifier resolves the absolute path and checks: (a) the file exists on
  disk and (b) it was executed by the pack's `scripts:` glob
  (`JintRuntime.HasExecutedFile`). (QuestScriptCoverageVerifier.cs:37)

- A strict pack (the default) throws `InvalidOperationException` on any
  failure, halting boot. A `validation: lenient` pack emits a warning log
  instead. (QuestScriptCoverageVerifier.cs:64)

- Both missing-file and unglobbed-but-present cases are treated identically
  as hard errors for strict packs. (QuestScriptCoverageVerifier.cs:52)

### Pack JS API (`tapestry.quests`)

- `quests.offer(entityId, questId, options?)` -- calls `AcceptQuest`; the
  `options.silent` boolean suppresses the banner.
  (QuestModule.cs:36)

- `quests.isActive(entityId, questId)` -- returns boolean.
  (QuestModule.cs:66)

- `quests.isCompleted(entityId, questId)` -- returns boolean.
  (QuestModule.cs:76)

- `quests.getState(entityId)` -- returns an object with an `active` array.
  Each entry includes `questId`, `name`, `type`, `stageIndex`, `stageCount`,
  `stageDescription`, and an `objectives` array with per-objective
  `objectiveId`, `description`, `current`, `required`, `complete`.
  (QuestModule.cs:86)

- `quests.abandon(entityId, questId)` -- calls `AbandonQuest`.
  (QuestModule.cs:130)

- `quests.getHint(entityId, questId)` -- returns the current stage's `hint`
  string, or null. (QuestModule.cs:140)

- `quests.getActiveHints(entityId)` -- returns an array of hint strings for
  all active quests that have a hint on the current stage.
  (QuestModule.cs:159)

- `quests.hasQuestMarker(entityId, templateId)` -- delegates to
  `QuestMarkerService`. (QuestModule.cs:186)

- `quests.registerScript(questId, hooksObj)` -- registers lifecycle hooks
  (`onGranted`, `onObjectiveAdvanced`, `onCompleted`, `onStageAdvanced`)
  under the registration-policy seal. A duplicate without `override: true`
  is a boot error on strict packs. (QuestModule.cs:202)

- `quests.getStatus(entityId, questId)` -- returns `unknown`, `locked`,
  `open`, `active`, `done` or `closed`. (QuestModule.cs:208)

- `quests.getChoice(entityId, choiceId)` -- returns every option of a
  pick-one choice as `{ id, name, giver, say, status }`. (QuestModule.cs:215)

- `quests.registerCheck(name, handler, options?)` and
  `quests.registerEffect(name, handler, options?)` -- add a word quest files
  can use in `if:` blocks, or in `on_accept`, `do:` and rewards. The handler
  receives the entity id, the YAML argument and the pack namespace. A
  duplicate name without `override: true` throws. (QuestModule.cs:237,
  QuestModule.cs:260)

- `quests.registerObjectiveType` was removed on 2026-12-22. It never did
  anything. New objective kinds are `check` objectives over a registered
  check.

### Quest Line Extensions (2026-12-22, not yet folded into this spec)

The sections above describe the quest system before the quest-line work on
the `feat/quest-line` branch. That work added, in summary:

- Quest files are parsed strictly and may be `kind: quest`, `kind: choice`
  or `kind: line`. Ids inside a quest file are relative to the pack.
  (src/Tapestry.Engine/Quests/QuestFileLoader.cs)
- A shared vocabulary of checks and effects.
  (src/Tapestry.Engine/Rules/BuiltinRules.cs)
- Offers by spoken word or by entering a room, `on_accept` grants, pick-one
  choices, and main-line chapters offered in order.
  (src/Tapestry.Engine/Quests/QuestInteractions.cs,
  src/Tapestry.Engine/Quests/QuestService.cs)
- Objective types `respond`, `act`, `check`, `use` and `drill`.
  (src/Tapestry.Engine/Quests/QuestObjectiveWatcher.cs)
- A boot validator that lists every broken reference and stops a strict
  pack from booting. (src/Tapestry.Engine/Quests/QuestValidator.cs)
- Kill credit. A `kill` objective takes `credit: shared` (the default) or
  `credit: personal`. The engine announces a kill twice: `combat.kill`
  first, `mob.killed` last. In between, the pack that owns combat publishes
  `combat.kill.credit` with `playerId`, `victimId` and `templateId`, once
  per player who took part, before it pays experience. Shared objectives
  advance for every player named. Personal ones advance only for the
  killer. A pack's word is final for that kill. A credit that carries no
  `playerId` is the pack saying its rules left nobody eligible, and then
  nobody is credited. If no pack speaks at all, the killer alone is
  credited. A credit counts only between the two announcements: one sent
  for a mob the engine has not announced as killed is ignored. The engine
  holds no group rule.
  (src/Tapestry.Engine/Quests/QuestService.cs,
  src/Tapestry.Engine/Quests/QuestObjectiveWatcher.cs)
- Item provenance. Each item instance carries one saved `provenance`
  property: `source_kind` (`mob`, `shop`, `grant`, `world`, `script`),
  `source_id`, `source_instance` (the one mob it entered the world on),
  `first_looter` (character id) and `first_looted_at` (UTC). Engine code
  stamps it wherever an instance is created and when a player first picks
  the item up or takes it from a container. It follows the instance through
  trades, drops, containers and the save file.
  (src/Tapestry.Engine/Items/ItemProvenance.cs,
  src/Tapestry.Engine/Inventory/InventoryManager.cs)
- Objective type `loot`, with `target` (an item) and optional `from` (a
  mob). It advances on `entity.item.looted`, which the inventory publishes
  once in an item's life: the first player to take it out of the container
  it went into straight from the mob it entered the world on. It is
  published before `entity.item.picked_up` for the same take, so a stage
  that the pickup opens cannot count that take as a loot. `collect`
  counts what is held, so an item can be handed over. `loot` cannot be
  repeated by trading, dropping, or putting the item back.
  (src/Tapestry.Engine/Quests/QuestObjectiveWatcher.cs)
- Quest words are interactions, not commands (2026-12-23, branch
  `feat/contextual-interactions`; see command-dispatch.md). An `act`
  objective names exactly one of `room`, `npc` or `item`, and either a
  `verb` or a `command`. A `command` is an existing one that counts when it
  succeeds on that thing. An offer may be made by `verb` or `command`, done
  to `offer.item` or else to the giver. Both take `pace` (`free`, `battle`,
  `calm`) and `hint` (`active`, `never`). `feedback` lines (`before`,
  `blocked`, `after`) are what the act says when it would do nothing. The
  loader records each one through the seal as kind `interaction`; no quest
  word is registered as a command. Each is listed with its quest's id and
  name and a role: `offer`, `objective`, or `recovery`. An act is a recovery
  when it is complete, its stage is still current, it has an `if`, and that
  `if` passes again: what it gave was lost. A complete act with no `if` is a
  plain repeat and is not listed.
  (src/Tapestry.Engine/Quests/QuestInteractions.cs,
  src/Tapestry.Scripting/PackLoader.cs,
  src/Tapestry.Engine/Quests/QuestValidator.cs)
- Spoken keywords (2026-12-23, branch `feat/quest-keywords`). A `respond`
  objective and an `offer` each take `keywords`, a list, beside or instead
  of `say`. `say` is unchanged: an exact phrase that must be the whole
  sentence, for passwords and commitments. A keyword is heard anywhere in
  the sentence.

  ```yaml
  - id: boat
    type: respond
    npc: miller
    keywords: [boat, ferry, last crossing]
    description: Ask the miller about the boat.
  ```

  Matching. The sentence and each keyword are cut into words the same way:
  lower case runs of letters and digits, with everything else only a
  separator. A keyword is heard when its words appear together, in order,
  as whole words. So `boat` is heard in "I need a boat.", "BOAT PLEASE!"
  and "the boat's ready?", and not in "boathouse" or "boats". There is no
  stemming: list the plural if it should count. A keyword of several words
  follows the same rule: `last crossing` is heard in "When is the last
  crossing?" and not in "the crossing was last week".

  One sentence is heard by at most one thing, `say` included. They are
  asked in this order, and the first that fires, is refused, or has a line
  to say ends it:
  1. a current `respond` objective whose `say` is the sentence;
  2. an offer whose `say` is the sentence;
  3. a current `respond` objective with a keyword in the sentence;
  4. an offer with a keyword in the sentence.

  The four steps run twice. The first time only what would move a quest on
  is asked: an objective not yet done, or done with an `if` that passes
  again (what it gave was lost), and an offer the player can take. The
  second time only what would say a line again is asked: an objective
  already done with no `if`, and an offer that is locked, active, done or
  closed by a choice. So a finished answer never stands in front of
  something the player still owes, whatever the step.

  Within a step the longest keyword heard wins. Then, for objectives, one
  never done comes before one done and lost, then the quest taken first,
  then the order written in the stage. For offers, quest id order. An
  objective whose `if` does not pass is not asked at all.

  Nothing else about a spoken trigger changes. Only NPCs in the speaker's
  room are asked, only objectives in the current stage of an active quest,
  and `if`, `do`, prereqs, choices and the quest cap apply as they do for
  `say`. Mobs speaking are ignored.

  Boot checks. A strict pack does not boot when: `keywords` is set on an
  objective that is not a `respond`; the list is empty; an entry has no
  words, is not plain printable 7-bit ASCII, or repeats another in the
  list; an offer has `keywords` and no giver; two objectives in one stage
  hear the same keyword, or the same `say`, from the same NPC; two offers
  from one giver share a keyword. `keywords` written as one word and not a
  list does not parse. Two quests that answer the same NPC on the same
  keyword, or the same `say`, is a warning, unless they are options of one
  choice or chapters of one line and so are never held together. A keyword
  that is some other trigger's exact `say` is allowed, because the exact
  one is asked first. A `respond` needs `npc` and at least one of
  `say` and `keywords`. `tapestry.quests.getChoice` still reports only
  `say`.
  (src/Tapestry.Engine/Quests/QuestInteractions.cs,
  src/Tapestry.Engine/Quests/QuestValidator.cs)

---

## Rejected and Reverted

- **Legacy `script:` executor** -- the `QuestStartupModule` previously ran
  a dedicated script loader driven by each quest's `script:` field. This was
  replaced: the single `scripts:` glob in the pack manifest is now the only
  quest-script executor. The `script:` field is retained solely as a
  coverage-verification hint. (src/Tapestry.Server/Modules/QuestStartupModule.cs:26 comment;
  commit f0d8f14 "Unify quest script execution into PackLoader (#109)")

---

## Change Log
