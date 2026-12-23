using Tapestry.Engine.Items;
using Tapestry.Shared;

namespace Tapestry.Engine.Quests;

public class QuestObjectiveWatcher
{
    private readonly QuestService _questService;
    private readonly QuestStateRepository _stateRepo;
    private readonly EventBus _eventBus;
    private readonly World _world;
    private readonly ItemRegistry? _items;

    public QuestObjectiveWatcher(
        QuestService questService,
        QuestStateRepository stateRepo,
        EventBus eventBus,
        World world,
        ItemRegistry? items = null)
    {
        _questService = questService;
        _stateRepo = stateRepo;
        _eventBus = eventBus;
        _world = world;
        _items = items;
    }

    public void Start()
    {
        // A kill is announced twice by the engine: combat.kill first, mob.killed last. The
        // pack that owns combat pays for the kill in between, and names who took part by
        // publishing combat.kill.credit once per player. Hearing combat.kill ahead of every
        // pack is how the killer is known by the time those arrive.
        _eventBus.Subscribe("combat.kill", OnKillStruck, priority: 1000);
        _eventBus.Subscribe("combat.kill.credit", OnKillCredit);
        _eventBus.Subscribe("mob.killed", OnMobKilled);
        _eventBus.Subscribe("entity.item.picked_up", OnItemPickedUp);
        _eventBus.Subscribe("entity.item.looted", OnItemLooted);
        _eventBus.Subscribe("entity.item.given", OnItemGiven);
        _eventBus.Subscribe("player.moved", OnPlayerMoved);
        _eventBus.Subscribe("ability.used", OnAbilityUsed);
        _eventBus.Subscribe("combat.drill.finished", OnDrillFinished);
        _eventBus.Subscribe("player.login", OnPlayerLogin);
        // A new character is promoted in place by the creation flow and never logs in.
        _eventBus.Subscribe("character.created", OnPlayerLogin);

        // Check objectives read the world, so they are looked at again whenever the world
        // changes for one player. Nothing here runs on a timer.
        foreach (var change in StateChanges)
        {
            _eventBus.Subscribe(change, OnStateChanged);
        }
    }

    private static readonly string[] StateChanges =
    [
        "progression.level.up",
        "entity.item.picked_up",
        "entity.item.given",
        "entity.item.dropped",
        "ability.used",
        "combat.drill.finished",
        "player.moved",
    ];

    private void OnStateChanged(GameEvent evt)
    {
        var player = evt.SourceEntityId == null ? null : _world.GetEntity(evt.SourceEntityId.Value);
        if (player == null || player.Type != EntityTypes.Player)
        {
            return;
        }

        // A chapter that was locked at login may have just come open.
        _questService.AdvanceLines(player);
        if (_stateRepo.Get(player.Id)?.Active.Count > 0)
        {
            _questService.ReevaluateChecks(player);
        }
    }

    // Runs after quest persistence has restored the player's saved quests.
    private void OnPlayerLogin(GameEvent evt)
    {
        var player = evt.SourceEntityId == null ? null : _world.GetEntity(evt.SourceEntityId.Value);
        if (player == null)
        {
            return;
        }
        _questService.AdvanceLines(player);
        _questService.ReevaluateChecks(player);
    }

    private void OnAbilityUsed(GameEvent evt)
    {
        if (evt.SourceEntityId == null) { return; }
        if (!evt.Data.TryGetValue("abilityId", out var id) || id is not string abilityId) { return; }

        var targetTemplateId = evt.TargetEntityId == null
            ? null
            : _world.GetEntity(evt.TargetEntityId.Value)?.GetProperty<string>(CommonProperties.TemplateId);
        AdvanceMatchingObjectives(
            evt.SourceEntityId.Value,
            "use",
            obj => obj.Ability == abilityId && (string.IsNullOrEmpty(obj.On) || obj.On == targetTemplateId));
    }

    private void OnDrillFinished(GameEvent evt)
    {
        if (evt.SourceEntityId == null) { return; }
        if (!evt.Data.TryGetValue("success", out var success) || success is not true) { return; }
        if (!evt.Data.TryGetValue("templateId", out var id) || id is not string templateId) { return; }

        AdvanceMatchingObjectives(evt.SourceEntityId.Value, "drill", obj => obj.Npc == templateId);
    }

    private void OnMobKilled(GameEvent evt)
    {
        // A pack that owns combat may already have named everyone who took part.
        // An announcement that names no victim cannot have been spoken for.
        _questService.CloseKill(
            evt.TargetEntityId ?? Guid.NewGuid(),
            evt.Data.GetValueOrDefault("templateId") as string,
            evt.SourceEntityId);
    }

    private void OnKillStruck(GameEvent evt)
    {
        if (evt.SourceEntityId.HasValue && evt.TargetEntityId.HasValue)
        {
            _questService.NoteKiller(evt.TargetEntityId.Value, evt.SourceEntityId.Value);
        }
    }

    // Published by a script, so the ids arrive as text in the data.
    private void OnKillCredit(GameEvent evt)
    {
        if (!Guid.TryParse(evt.Data.GetValueOrDefault("victimId")?.ToString(), out var victimId)) { return; }
        if (evt.Data.GetValueOrDefault("templateId")?.ToString() is not { Length: > 0 } mobTemplate) { return; }

        // A credit with no player is the pack saying its rules left nobody eligible.
        if (Guid.TryParse(evt.Data.GetValueOrDefault("playerId")?.ToString(), out var playerId))
        {
            _questService.CreditKill(victimId, mobTemplate, playerId);
        }
        else
        {
            _questService.SpeakForKill(victimId);
        }
    }

    // The inventory publishes this once in an item's life, so there is nothing to count
    // twice here: no trade, drop, or trip back into a corpse produces another one.
    private void OnItemLooted(GameEvent evt)
    {
        if (evt.SourceEntityId == null) { return; }
        if (!evt.Data.TryGetValue("templateId", out var templateId) || templateId is not string itemTemplate) { return; }
        var from = evt.Data.TryGetValue("from", out var mob) ? mob as string : null;

        AdvanceMatchingObjectives(
            evt.SourceEntityId.Value,
            "loot",
            obj => obj.Target == itemTemplate && (string.IsNullOrEmpty(obj.From) || obj.From == from));
    }

    private void OnItemPickedUp(GameEvent evt)
    {
        if (evt.SourceEntityId == null) { return; }
        if (!evt.Data.TryGetValue("templateId", out var templateId) || templateId is not string itemTemplate) { return; }

        // Collect counts what the player is holding, not how many times they picked it up,
        // so dropping an item and taking it again earns nothing.
        var holder = _world.GetEntity(evt.SourceEntityId.Value);
        var held = holder == null
            ? 0
            : holder.Contents.Concat(holder.Equipment.Values)
                .Count(item => item.GetProperty<string>(CommonProperties.TemplateId) == itemTemplate);
        // The pickup itself always counts for one, even if the item is already gone again.
        held = Math.Max(held, 1);
        _questService.AdvanceMatchingObjectives(evt.SourceEntityId.Value, "collect", obj => obj.Target == itemTemplate, _ => held);

        var template = _items?.GetTemplate(itemTemplate);
        if (template != null && template.Properties.TryGetValue("quest_grant", out var grantVal) && grantVal is string questGrant && !string.IsNullOrEmpty(questGrant))
        {
            var playerEntity = _world.GetEntity(evt.SourceEntityId.Value);
            if (playerEntity != null)
            {
                _questService.AcceptQuest(playerEntity, questGrant);
            }
        }

        if (evt.Data.TryGetValue("quest_advance", out var advanceObj))
        {
            var advance = advanceObj?.ToString();
            if (!string.IsNullOrEmpty(advance))
            {
                var parts = advance.Split(':', 3);
                if (parts.Length >= 3)
                {
                    var questId = parts[0] + ":" + parts[1];
                    var objectiveId = parts[2];
                    _questService.AdvanceObjective(evt.SourceEntityId.Value, questId, objectiveId, 1);
                }
            }
        }
    }

    private void OnItemGiven(GameEvent evt)
    {
        if (evt.SourceEntityId == null || evt.TargetEntityId == null) { return; }
        if (!evt.Data.TryGetValue("templateId", out var t) || t is not string itemTemplate) { return; }
        var receiverTemplateId = _world.GetEntity(evt.TargetEntityId.Value)?.GetProperty<string>(CommonProperties.TemplateId);
        AdvanceMatchingObjectives(
            evt.SourceEntityId.Value,
            "deliver",
            obj => obj.Target == itemTemplate && obj.Npc == receiverTemplateId);
    }

    private void OnPlayerMoved(GameEvent evt)
    {
        if (evt.SourceEntityId == null) { return; }
        if (!evt.Data.TryGetValue("new_room_id", out var roomId) || roomId is not string newRoomId) { return; }

        AdvanceMatchingObjectives(evt.SourceEntityId.Value, "visit", obj => obj.Target == newRoomId);

        var room = _world.GetRoom(newRoomId);
        var questGrant = room?.GetProperty<string>("quest_grant");
        if (!string.IsNullOrEmpty(questGrant))
        {
            var playerEntity = _world.GetEntity(evt.SourceEntityId.Value);
            if (playerEntity != null)
            {
                _questService.AcceptQuest(playerEntity, questGrant);
            }
        }
    }

    private void AdvanceMatchingObjectives(
        Guid playerId,
        string objectiveType,
        Func<QuestObjective, bool> objectiveMatches)
    {
        _questService.AdvanceMatchingObjectives(playerId, objectiveType, objectiveMatches);
    }
}
