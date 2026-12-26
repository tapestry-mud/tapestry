---
capability: persistence
last-updated: 2026-12-25
---

# Persistence

## Overview

Tapestry persists two independent scopes: accounts and player characters. Both are
serialized to YAML and written to a configurable on-disk directory tree. The engine
assembly defines interfaces and DTOs; the server assembly supplies the file-backed
implementations. Runtime mob state (current HP, position, inventory acquired during
play) is not persisted across restarts. Authored rooms and areas do persist via
side-car YAML (WorldAuthoringModule.cs:412-428, 489-495), and connection records
persist via FsModule -- see area-authoring.md.

All persistence is opt-in: only entities in sessions with phase `Playing` or `LinkDead`
are included in autosave and shutdown saves. Entities in phase `Creating` are excluded.
(src/Tapestry.Engine/Persistence/PlayerPersistenceService.cs:54,
tests/Tapestry.Engine.Tests/Persistence/PlayerPersistencePhaseFilterTests.cs)

---

## Behavior

### Account model

- `AccountSaveData` stores: GUID `Id`, normalized lowercase `Email`, BCrypt
  `PasswordHash`, `Characters` list (character names), `CreatedAt`, `EmailVerified`,
  and `VerifiedAt`. Password is NOT stored in player saves -- it lives only in the
  account record. (src/Tapestry.Engine/Persistence/AccountSaveData.cs:1)

- `AccountService` hashes passwords with BCrypt on `CreateAccount` and verifies with
  `BCrypt.Verify` on `Authenticate` and `AuthenticateById`. Emails are trimmed and
  lowercased before storage and lookup.
  (src/Tapestry.Engine/Persistence/AccountService.cs:16-42)

- `AccountService` maintains an in-memory `_entityToAccount` dictionary mapping online
  entity GUIDs to account GUIDs during a session; characters are tracked per-account via
  `AddCharacterToAccount` / `RemoveCharacterFromAccount` (case-insensitive dedup).
  (src/Tapestry.Engine/Persistence/AccountService.cs:60-118)

- Minimum password length defaults to 6 characters, configurable via
  `persistence.password_min_length` in `server.yaml`. (src/Tapestry.Data/ServerConfig.cs:179)

### Player save structure

`PlayerSaveData` is a versioned DTO (Version = 1 at time of writing) that captures:

- Identity: `Id` (GUID string), `AccountId` (GUID string), `Name`, `Type` (default
  "player"), `Location` (room ID string). (src/Tapestry.Engine/Persistence/PlayerSaveData.cs:6-19)

- Tags and Roles: persisted as flat string lists; tags and roles are restored as-is.
  Admin role is stored in `Roles`, not `Tags` -- a save with "admin" in `Tags` but
  no `Roles` field will NOT grant the admin role on load.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:53-61,
  tests/Tapestry.Engine.Tests/Persistence/PlayerSerializerTests.cs:236)

- Stats: split into `Base` (Strength, Intelligence, Wisdom, Dexterity, Constitution,
  Luck, MaxHp, MaxResource, MaxMovement), `Vitals` (current Hp, Resource, Movement),
  and `Modifiers` (list of Source/Stat/Value triples). Modifiers are restored before
  vitals so clamping works correctly.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:142-171,327-351)

- Properties: the full dynamic property bag, filtered through `PropertyRegistry`.
  Only registered non-transient keys are written, using direct type-preserving value
  serialization. Transient properties are silently dropped. An unregistered (unknown)
  key is dropped and logs one structured warning naming the key and the owning entity
  (type + id + name) - so `player.yaml` holds only registered values as a structural
  guarantee, not a convention, and a script setting an unregistered property surfaces
  in logs instead of persisting forever. The old tagged-dict envelope
  `{type: "bool", value: true}` is no longer written; the load side still reads any
  legacy envelope left on an old save and self-heals it to bare on the next save.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:171-207)

- Equipment: saved as a `Dictionary<string, string>` mapping slot name to item GUID.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:211-219)

- Inventory: top-level contents are stored as an ordered list of GUIDs; nested items
  (containers and their contents) are stored in a flat `Items` list with an optional
  `Container` GUID field to recreate the hierarchy on load.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:40-42, 69-126)

- An item instance holds its own values. The save is the only record of what
  one item is, and a load fills nothing in from the item's template: `template_id`
  on an instance says where it came from and is not read on load. An item is
  rebuilt from its saved `Properties` and its two sections alone.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:73-99)

- Items carry: `Id`, `Name`, `Type`, `Container`, `Tags`, `Keywords`, a
  `Properties` map of plain registered values, and two optional sections for
  the structured things an item holds. `EffectData` (`effect_data` in the file)
  is what the item's effect is authored to do, every key as the instance holds
  it; the engine reads no meaning into the keys. `Modifiers` is the item's stat
  bonuses as `stat` and `value`. Both properties are registered transient, which
  keeps them out of `Properties`; the sections are where they are saved. A
  section is left out of the file when the item has none.
  (src/Tapestry.Engine/Persistence/PlayerSaveData.cs:56-83,
  src/Tapestry.Engine/Persistence/PlayerSerializer.cs:221-285)

- On load, `effect_data` is set back on the item as a string-keyed map. Its
  plain values (numbers, true or false) come back from the file as text, which
  is also how content loads them. Each saved modifier is rebuilt with the source
  `equipment:<item id>`, so taking the item off removes exactly its own bonus;
  an empty entry, or a `stat` that is not the name of a `StatType` member, is
  skipped. An item saved without a section (any save from 0.2.2 or earlier)
  loads without that value.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:286-322)

### PropertyRegistry pattern

- The `PropertyRegistry` is the single source of truth for which properties can be
  persisted, what types they hold, and whether they are transient.
  (src/Tapestry.Engine/Persistence/PropertyRegistry.cs:24)

- Engine properties are registered with `RegisterEngineProperty` using a bare snake_case
  name (must match `^[a-z][a-z0-9_]*$`, no hyphens).
  (src/Tapestry.Engine/Persistence/PropertyRegistry.cs:31-53)

- Pack properties are registered with `RegisterPackProperty`; the full key stored in
  the registry is `{pack}:{name}` (lowercase). Packs cannot shadow engine property
  names. (src/Tapestry.Engine/Persistence/PropertyRegistry.cs:55-82)

- A property registered with `transient: true` is excluded from the saved `Properties`
  map. Transient examples: `source_pack`, tell targets, follow/group membership, rest state.
  Two transient item properties are saved another way: `effect_data` and `modifiers` each
  have a section of their own on the saved item.
  (src/Tapestry.Engine/CommonProperties.cs:34-46,
  src/Tapestry.Engine/Persistence/PlayerSerializer.cs:182)

- The serializer resolves pack-qualified keys without a pack context via
  `TryResolveByName`. A bare name that resolves to exactly one registered property
  persists bare; a name that resolves to none - unregistered, or ambiguous across two
  packs - is treated as unknown and dropped with a warning (no envelope is written).
  (src/Tapestry.Engine/Persistence/PropertyRegistry.cs:128-177)

- Supported `PropertyValueType` values: String, Int, Double, Bool, Long, MapInt
  (`Dictionary<string,int>`), MapString (`Dictionary<string,string>`), ListString
  (`List<string>`). (src/Tapestry.Engine/Persistence/PropertyValueType.cs:1)

- `PropertyRegistryEntry` carries `Observable` (bool, default false) and `ChangeTopic`
  (nullable string), but the read path for observability is a separate case-insensitive
  `_observableTopics` map, not the entry itself. `PropertyRegistry.RegisterObservable(key,
  topic)` marks any key observable on a topic -- engine-registered, pack-registered, or a
  bare key with no registry entry at all, since the map is independent of the type registry.
  `TryGetObservableTopic(key, out topic)` is the read side, consulted by
  `EntityStatusBroadcaster.OnPropertyChanged`, which `Entity.SetProperty` invokes only when
  a write actually changes the value. `RegisterEngineProperty(...,
  observable: true, changeTopic: "...")` is a convenience path that also calls
  `RegisterObservable` and throws if `observable` is true with no `changeTopic`.
  (src/Tapestry.Engine/Persistence/PropertyRegistry.cs:31-64,100-108,
  PropertyRegistryEntry.cs:14-15)

- `CommonProperties.Register` declares `sustenance` (a pack-owned key from
  `@tapestry/survival` that the kernel already reads by name for `Char.Status`) and
  `alignment` observable on the `status` topic. This is what lets a property write on
  either key reach the GMCP client via `entity.status.changed` -- see events.md and
  gmcp.md. (src/Tapestry.Engine/CommonProperties.cs:52-56)

- Map properties (`MapInt`, `MapString`) round-trip correctly through the serializer.
  (tests/Tapestry.Engine.Tests/Persistence/MapPropertyTests.cs:88)

### Property key migrations (read-old-write-new)

- `PlayerSerializer` keeps a static list of (old key, new key) pairs and rewrites a
  legacy persisted property key to its current name as the property bag materializes
  on load. This is separate from `SaveMigrations` (whole-save version bumps, below):
  it runs per-property on every load, independent of save version, so a rename lands
  without needing a version bump or a corrective migration entry.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:PropertyKeyMigrations,
  DeserializeProperties)

- If a save carries both the old and new key for the same property, the old entry is
  dropped and the new key's value is kept. Once a migrated save is re-saved, only the
  new key is written -- the old key does not round-trip back in.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:MigratePropertyKey)

- Current pairs: `wimpy_threshold` -> `wimpy_pct` (combat's wimpy/flee-threshold
  unification; see combat-resolution.md); and the ROM negation trio `notell` ->
  `no_tell`, `nochannels` -> `no_channels`, `noemote` -> `no_emote` (vocabulary
  consolidation Decision 1 -- the content-side property/command renames land
  separately in the `@tapestry/core` pack). `no_follow` was already snake_case and
  needed no entry. Extend the list for future renames -- no other code change is
  required.
  (src/Tapestry.Engine/Persistence/PlayerSerializer.cs:PropertyKeyMigrations,
  tests/Tapestry.Engine.Tests/Persistence/PlayerSerializerTests.cs:FromSaveData_MigratesLegacyWimpyThresholdKeyToWimpyPct,
  FromSaveData_MigratesLegacyNotellKeyToNoTell, FromSaveData_MigratesLegacyNochannelsKeyToNoChannels,
  FromSaveData_MigratesLegacyNoemoteKeyToNoEmote, RoundTrip_ReSavingAfterLoad_WritesOnlyMigratedNegationKeys)

### File-backed store layout

Both stores are configured from `server.yaml` `persistence.save_path` (default
`./data/saves`). Relative paths are resolved against the config file's directory.
(src/Tapestry.Data/ServerConfig.cs:175, src/Tapestry.Server/Persistence/FilePlayerStore.cs:18-26)

**Player files:**
- Per-character directory: `<save_path>/players/<name_lowercase>/`
- Primary save file: `<dir>/player.yaml` (YAML, underscored naming convention)
- Quest sidecar: `<dir>/quests.yaml` -- written by `QuestPersistenceService` separately
- `GetSupplementalFileTypes` enumerates other `.yaml` files in the player directory
  (any file not named `player.yaml`), so packs can add their own sidecar files.
  (src/Tapestry.Server/Persistence/FilePlayerStore.cs:114-132,
  tests/Tapestry.Engine.Tests/Persistence/FilePlayerStoreDirectoryTests.cs:76)

- Writes use an atomic tmp-then-rename pattern: data goes to `player.yaml.tmp`, the
  existing file is moved to `player.yaml.bak`, then the tmp is moved to `player.yaml`,
  then the bak is deleted. (src/Tapestry.Server/Persistence/FilePlayerStore.cs:79-101)

- Player name is lowercased for directory and file path construction. Path traversal
  attempts (e.g. `../etc/passwd`) throw `ArgumentException`.
  (src/Tapestry.Server/Persistence/FilePlayerStore.cs:134-153,
  tests/Tapestry.Engine.Tests/Persistence/FilePlayerStoreHashGuardTests.cs:33)

**Account files:**
- Per-account directory: `<save_path>/accounts/<guid>/`
- Account file: `<dir>/account.yaml`
- Email index: `<save_path>/accounts/index.yaml` -- maps lowercased email to account
  GUID. Loaded at startup into an in-memory dictionary; updated synchronously on every
  `SaveAsync`. Writes use a tmp-then-overwrite pattern (no bak step).
  (src/Tapestry.Server/Persistence/FileAccountStore.cs:49-92)

### Quest persistence

Quest state is written to `<save_path>/players/<name>/quests.yaml` by
`QuestPersistenceService`. It is loaded on `player.login` event and orphaned quest
entries (quests not in the registry) are stripped before restore.
(src/Tapestry.Engine/Quests/QuestPersistenceService.cs:52-113)

### Flow-scoped working memory (not persisted)

- Flow working memory (wizard answers, intermediate step state gathered while a
  `FlowInstance` is running) lives in `IFlowScratch`, held on the `FlowInstance` for
  the lifetime of the flow. It is in-process memory only and is NEVER serialized --
  there is no code path from `IFlowScratch` to `PlayerSerializer` or to any disk
  write. A disconnect mid-flow loses whatever the player had answered so far; this
  is by design, not an oversight.
  (src/Tapestry.Engine/Flow/IFlowScratch.cs:1-17, src/Tapestry.Engine/Flow/FlowInstance.cs:15-16,30)

- No flow shipped today needs to survive a disconnect (this is a deliberate YAGNI --
  the mechanism below is documented, not built). If a future flow ever does, the
  pattern is a dedicated sidecar file (e.g. `flows.yaml`) in the player folder,
  alongside `player.yaml` and `quests.yaml` -- see "File-backed store layout" above.
  The lifecycle would be explicit: written while the flow is suspended, deleted on
  completion or abandonment.

- Rows written back into `player.yaml` are NOT an acceptable substitute for the
  sidecar above. `player.yaml` is the PropertyRegistry-gated character save, not a
  scratch pad -- unregistered keys written there are dropped (with a logged warning)
  by the serializer (see "PropertyRegistry pattern" above), and even a registered key would
  wrongly promote transient wizard state into permanent character data.

### Save triggers

- **Manual save**: the `save` command (priority 100, pack "core") calls
  `PlayerPersistenceService.SavePlayer` for the issuing session.
  (src/Tapestry.Server/Modules/PersistenceModule.cs:52-62)

- **Autosave**: a tick handler named `"autosave"` fires every
  `persistence.autosave_interval` ticks (default 300). It snapshots all eligible
  sessions synchronously, then flushes to disk asynchronously via `Task.Run`.
  (src/Tapestry.Server/Modules/TickHandlerModule.cs:161-171,
  src/Tapestry.Data/ServerConfig.cs:178)

- **Shutdown save**: `GameLoopService.StopAsync` calls `SaveAllPlayers` before
  notifying connected players and stopping the game loop.
  (src/Tapestry.Server/GameLoopService.cs:351)

- **New character save**: `FlowPersistenceAdapter.SaveNewPlayer` is called from the
  character creation flow on the connection input thread using
  `GetAwaiter().GetResult()`. (src/Tapestry.Server/Persistence/FlowPersistenceAdapter.cs:21-26)

- Only sessions in phase `Playing` or `LinkDead` are included in `SaveAllPlayers` and
  `SnapshotAllPlayers`. Phase `Creating` sessions are skipped.
  (src/Tapestry.Engine/Persistence/PlayerPersistenceService.cs:54-55)

### Migration support

`SaveMigrations.CurrentVersion` is 1. The migration dictionary is empty -- no
migrations have been defined yet. `FilePlayerStore.LoadAsync` logs an informational
message when it reads a save at a version below current but takes no corrective action
(migration is expected to be applied via the dictionary when populated).
(src/Tapestry.Server/Persistence/SaveMigrations.cs:1,
src/Tapestry.Server/Persistence/FilePlayerStore.cs:63-68)

### Seed players

- The admin seed (from `server.yaml` `admin` section) is created in
  `PlayerInitModule.Configure`, which runs before the registration seal.
  (src/Tapestry.Server/Modules/PlayerInitModule.cs:49-105)
- The seed password may be supplied out-of-band via the `TAPESTRY_ADMIN_PASSWORD`
  environment variable, which overrides the `admin.Password` config value when
  set and non-empty. When the seed falls back to a plaintext config password, a
  one-time warning is logged nudging operators toward the env var. The seed only
  runs when no save exists for the admin handle, so the password matters only on
  a fresh data store. (src/Tapestry.Server/Modules/PlayerInitModule.cs:62-70)

- Pack-declared seed players (from `players.yaml` in each pack directory) are created
  in `PlayerInitModule.LoadSeedPlayers`, called after `RegistrationPolicy.Resolve()`.
  If a save already exists for a seed player's name it is skipped.
  (src/Tapestry.Server/Modules/PlayerInitModule.cs:114-205)

### Scripting

The `DataModule` JS API (`data.loadYaml`) provides pack scripts read-only access to
YAML files within their own pack directory. It does not write to any persistent store
and has no connection to `PlayerSerializer` or `PropertyRegistry`.
(src/Tapestry.Scripting/Modules/DataModule.cs:22-52)

### Pack file persistence

Packs can write persistent files via `fs.writeYaml` and `fs.deleteFile`
(FsModule.cs:31-50). These writes go directly to the pack content directory on disk
and survive restarts. This is used by the authoring system (area side-cars, connection
records) but is available to any pack.

### SpawnManager persistent flag

The `persistent` flag on a mob spawn rule (SpawnManager) is a respawn-cap behavior:
it prevents the mob from respawning once it has been killed. It is not a disk-
persistence mechanism and has no connection to the save/load system described above.

---

## Rejected and Reverted

- None on record.

---

## Change Log

- 2026-12-25 [item-instances-hold-their-values](changes/2026-12-25-item-instances-hold-their-values.md) - a saved item writes `effect_data` and `modifiers` in sections of their own and a load reads them back; nothing is restored from the template (replaces the 0.2.2 template restore)
- 2026-12-25 [items-keep-template-values-through-save](changes/2026-12-25-items-keep-template-values-through-save.md) - items loaded from a player save get their stat modifiers and transient template properties (effect_data) back from their template
- 2026-07-22 [player-save-hygiene](changes/2026-07-22-player-save-hygiene.md) - serializer drops unregistered keys with a per-key warning instead of enveloping them; distributed_from registered as a keeper so it survives; flow scratch is a separate never-persisted store; sidecar-file principle recorded for resumable flows
- 2026-07-04 [entity-state-mutation-broadcast](changes/2026-07-04-entity-state-mutation-broadcast.md) - PropertyRegistry gains an independent observable-topic map (RegisterObservable/TryGetObservableTopic) with changeTopic validation; sustenance and alignment marked observable on the status topic
- 2026-07-03 [vocabulary-consolidation](changes/2026-07-03-vocabulary-consolidation.md) - player serializer read-old-write-new key map upgrades wimpy_threshold and the ROM negation trio on load
- 2026-06-13 [auth-surface-hardening](changes/2026-06-13-auth-surface-hardening.md)
