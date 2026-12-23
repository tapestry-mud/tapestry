---
capability: command-dispatch
last-updated: 2026-06-21
---

# Command Dispatch

## Overview

The engine routes player and mob input through a single-token verb dispatch system. Packs
register commands via the JavaScript seal at boot time; the command registry resolves
the verb to a handler and invokes it.

## Behavior

- **Single-token router:** The engine routes on the first whitespace-delimited token only.
  A command registered as `look` matches `look`, `look north`, and `look at corpse` alike.
  Packs implement their own sub-dispatch for verb-noun patterns (e.g. `edit` routes to an
  edit registry).
  (src/Tapestry.Engine/CommandRouter.cs:26-64)

- **Actor-type roles vs privilege roles:** `player` and `mob` are actor-type descriptors,
  not privilege grants. They identify what kind of entity may invoke a command but never
  gate dispatch. Only named privilege roles (admin, builder, ...) gate access. A command
  with `roles: ["player", "mob"]` is available to any entity type without a privilege check.
  (src/Tapestry.Engine/CommandRouter.cs:45-61)

- **Registration carries behavior only:** Commands are registered declaratively at
  seal-load time via `tapestry.commands.register({ name, handler, roles, args, ... })`.
  A `CommandRegistration` holds keyword, handler, aliases, priority, roles, arg
  definitions, gmcp config, and visibility predicate. It no longer holds human-facing
  text: `description` and `category` were removed from the registration and dropped from
  the `Register()` signature. That text now lives in the command's help topic (see
  help-system.md). The `admin: true` shorthand is equivalent to `roles: ["admin"]` plus an
  admin privilege gate; specifying both `admin: true` and explicit `visibleTo` logs a
  warning and `admin: true` wins.
  (src/Tapestry.Engine/CommandRegistry.cs:6-24; src/Tapestry.Engine/CommandRegistry.cs:37-47; src/Tapestry.Scripting/Modules/CommandsModule.cs:122-290)

- **Command catalog accessors:** `tapestry.commands.listForPlayer(entityId)` returns the
  commands visible to a player as `{ keyword, category, description, aliases }` rows, with
  `aliases` surfaced from the registration so a catalog filter can match on them.
  `tapestry.commands.categories()` returns the visible declared category vocabulary as
  `[{ id, label }]` in declared order (hidden categories excluded). Both are read-only
  projections over already-registered data, consumed by the pack-side command catalog render.
  (src/Tapestry.Scripting/Modules/CommandsModule.cs:68-77; src/Tapestry.Scripting/Modules/CommandsModule.cs:275-313)

- **Override system:** A same-name command from two packs is a strict boot error unless one
  pack declares `{ override: true }` and has a declared dependency edge on the owning pack.
  Pack-level overrides let content packs safely extend engine-pack commands.
  (src/Tapestry.Engine/Registration/RegistrationPolicy.cs:122-180)

- **Arg resolution:** Commands may declare typed arg definitions (`args: { item: { type:
  "inventory", required: true } }`). The engine resolves them before invoking the handler;
  if resolution fails the handler is not called and the player receives an error. Custom arg
  types are registered via `tapestry.args.registerType`. The built-in `text` type is greedy
  (consumes the rest of the input line).
  (src/Tapestry.Scripting/Modules/ArgsModule.cs:28-102; src/Tapestry.Engine/ArgResolver.cs:70-146)

- **Input parsing:** The engine expands semicolons (command chaining), numeric repeats, and
  single-character non-alphanumeric aliases before dispatch. `ParseInput` is the single
  parse seam used by both the game loop's input drain and the admin `executeAs` path.
  (src/Tapestry.Engine/CommandRouter.cs:109-139; src/Tapestry.Engine/CommandInputParser.cs:9-52)

- **executeAs seam:** Admin commands may call `executeAs(actor, commandString)` to invoke a
  command in another actor's context using ROM-force semantics. The engine re-routes the
  command through `ParseInput` + `CommandRouter.Route` as if the target entity issued it
  directly: privilege checks re-gate as the target (forcing a non-admin into an admin command
  yields the target's "Huh?"), and output goes to the target's session. The invoking admin's
  privilege is not carried into the dispatched command. Session-backed players only; use
  `tapestry.mobs.command` for mob dispatch.
  (src/Tapestry.Scripting/Modules/AdminModule.cs:111-133)

- **ActorContext:** `ActorContext` is an immutable, init-only class (not a record) that
  captures the acting entity's id, name, current room, source type, raw input, resolved
  command token, and raw args for the duration of one command handler invocation. It is
  constructed by `CommandRouter` (`Route`/`RouteForMob`) from the parsed `CommandContext`
  and passed into each command handler. On the `executeAs` path
  the context is built for the target entity, so all handler code that reads the context
  operates as if the target issued the command.
  (src/Tapestry.Engine/ActorContext.cs:1-12; src/Tapestry.Engine/CommandRouter.cs:141-154)

- **GMCP auto-publish:** After every non-mob player command, the engine publishes a
  `communication.message` event on a GMCP channel (`feedback` by default, overridable per
  command). Disable per-command with `gmcp: false`.
  (src/Tapestry.Scripting/Modules/CommandsModule.cs:429-438)

### Combat tempo (pace)

- A command carries a `Pace` (`Free` | `Battle`, default `Free`).
  `commands.register` reads `pace: 'free' | 'battle'` off the JS object and
  rejects any other value. (src/Tapestry.Engine/Pace.cs:8;
  src/Tapestry.Engine/CommandRegistry.cs:26;
  src/Tapestry.Scripting/Modules/CommandsModule.cs:134)

- A `Battle`-pace command is intercepted by the swell clock only while a swell is
  active for the actor; at baseline (and in any non-swell fight) it dispatches
  through its handler normally, so ordinary DPS is unchanged.
  (src/Tapestry.Engine/CommandRouter.cs:66)

- During an active swell the router classifies the command three ways: a counter
  verb commits the beat, any other combat action is blocked with a nudge
  ("The world has slowed. Read the swell."), and a free verb falls through and
  fires immediately. The block is a classification branch, not a blanket
  drop-all-input. (src/Tapestry.Engine/CommandRouter.cs:72;
  src/Tapestry.Engine/CommandRouter.cs:92)

### Contextual interactions (2026-12-23, not yet folded into this spec)

Built on the `feat/contextual-interactions` branch. An interaction is something a player
can do only where it exists. It is not a command: it adds nothing to the command registry,
the command list or help, and two packs may use the same verb without colliding.

- **What one is.** A verb (`pick apples`, `rub`) or a watched command, attached to exactly
  one room, NPC template or item template, with an owner pack, a check, an effect, a pace
  and an optional `hint: never`. Interactions are recorded through the seal under the kind
  `interaction`, with a name that carries the owner.
  (src/Tapestry.Engine/Interactions/Interaction.cs;
  src/Tapestry.Engine/Interactions/InteractionRegistry.cs)
- **Reach.** A player reaches, nearest first: an item they hold, an item on the floor, an
  NPC in the room, the room itself. Things the player cannot see are out of reach.
  (src/Tapestry.Engine/Interactions/InteractionService.cs)
- **Matching.** A verb of several words, and any verb on a room, is matched word for word
  with the same number of words. A one-word verb on an NPC or an item takes its noun from
  that thing's own keywords and name, and needs a noun. With no number the noun means the
  nearest thing of that name the verb works on. With a number (`2.stone`) it is counted
  the way the `visible` argument type counts: among everything of that name, held things
  first, then the room, so LOOK 2.STONE and RUB 2.STONE are the same stone. Each typed
  word may be an abbreviation of the word it stands for, as with commands.
  (src/Tapestry.Engine/Interactions/InteractionService.cs)
- **One input, one effect.** Matches are ordered: verb typed in full before abbreviated,
  then nearest reach, then higher priority, then earlier registered. The first one whose
  check applies runs, and no other. A match that would only repeat something already done
  yields to one that would do something new. A recovery (done once, and it would give back
  something lost) is a repeat for this order, but it is listed.
  (src/Tapestry.Engine/Interactions/InteractionService.cs)
- **Where it sits in dispatch.** In order: an interaction with its verb typed in full, a
  command typed as its own keyword or alias (that the actor may use), an abbreviated
  interaction, then a command by prefix as before. With no interaction in reach the router
  behaves exactly as it did. Mobs never use interactions.
  (src/Tapestry.Engine/CommandRouter.cs)
- **When nothing applies.** The command runs, if there is one. If there is none, or the
  actor lacks its privilege role: an interaction in reach that had a line for this player
  says it; otherwise a word that is some interaction's verb somewhere gets
  "You can't do that here." and is not logged as bad input; otherwise "Huh?" as before.
  A one-word verb typed with no noun, at a thing it would work on and may be listed for,
  gets "Rub what?" instead.
  (src/Tapestry.Engine/CommandRouter.cs;
  src/Tapestry.Engine/Interactions/InteractionService.cs)
- **Pace.** `free` (the default) always runs. `battle` is held while a swell is open for
  the actor, with the same line a battle command gets. `calm` is refused while the actor
  is fighting. A refusal consumes the input; it does not fall through to a command.
  (src/Tapestry.Engine/Interactions/InteractionService.cs)
- **Counting an existing command.** A command registered with `reportsSuccess: true` whose
  handler returns exactly `true` publishes `command.succeeded` with `command` (the
  canonical keyword) and `targets` (the ids its arguments resolved to). An interaction
  declared with `command:` instead of `verb:` runs on that event when its thing is among
  the targets, or when it is attached to the room the actor is in. Permissions, pace and
  validation are the command's own, because the command itself ran.
  (src/Tapestry.Scripting/Modules/CommandsModule.cs;
  src/Tapestry.Engine/Interactions/InteractionService.cs)
- **After one runs** the engine publishes `interaction.performed` (source the player,
  target the thing, data `name` and `owner`).
  (src/Tapestry.Engine/Interactions/InteractionService.cs)
- **Boot checks** (after the seal, for interactions from any source): a verb whose first
  word is the exact keyword or alias of a privilege-gated command is a boot error. Sharing
  a first word with an ordinary command is allowed and logged once. A watched command must
  exist, must be named by its keyword and not an alias, and must report success. A script
  interaction must be attached to a room, NPC or item that exists (a quest's places are
  checked with the quest). A lenient pack gets warnings instead.
  (src/Tapestry.Engine/Quests/QuestValidator.cs)
- **Discovery.** `InteractionService.ListFor(player)` gives what would do something new
  for that player here, and any recovery, never a hidden one and never a plain repeat. It
  feeds GMCP `Room.Actions` and the script call `tapestry.interactions.listFor`.
  `hint: never` removes an interaction from every listing. A listing for something a quest
  declared also carries `questId`, `questName` and `questRole`: `offer`, `objective`, or
  `recovery` while it is one. Anything else is listed with no quest fields.
  (src/Tapestry.Engine/Interactions/InteractionService.cs;
  src/Tapestry.Server/Gmcp/Handlers/RoomActionsHandler.cs)

## Rejected and Reverted

- None on record.

## Change Log

- 2026-06-21 [boss-combat-slice-1](changes/2026-06-21-boss-combat-slice-1.md) - the `pace` (free/battle) command axis and the swell-clock dispatch branch that intercepts battle commands only during an active swell
- 2026-06-18 [command-catalog-display](changes/2026-06-18-command-catalog-display.md)
- 2026-06-17 [command-help-registry](changes/2026-06-17-command-help-registry.md)
