using Tapestry.Engine.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Quests;

/// <summary>
/// The parts of a quest a player touches directly: saying a giver's word, walking into
/// an offering room, answering an NPC, and typing a quest verb.
/// </summary>
public class QuestInteractions
{
    public const string NothingHappens = "Nothing happens.\r\n";

    private readonly QuestService _quests;
    private readonly QuestRegistry _registry;
    private readonly QuestChoiceRegistry _choices;
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly IRuleMessenger _messenger;

    public QuestInteractions(
        QuestService quests,
        QuestRegistry registry,
        QuestChoiceRegistry choices,
        World world,
        EventBus eventBus,
        IRuleMessenger messenger)
    {
        _quests = quests;
        _registry = registry;
        _choices = choices;
        _world = world;
        _eventBus = eventBus;
        _messenger = messenger;
    }

    public void Start()
    {
        _eventBus.Subscribe("player.say", OnPlayerSay);
        _eventBus.Subscribe("player.moved", OnPlayerMoved);
    }

    /// <summary>
    /// What a player must type or say, reduced to a comparable form: trimmed, lower case,
    /// single spaces, no punctuation at the end.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }
        var words = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    public static IEnumerable<string> CommandWords(QuestDefinition quest) =>
        quest.Stages.SelectMany(stage => stage.Objectives)
            .Where(o => o.Type == "act").Select(o => o.Verb)
            .Append(quest.Offer?.Verb)
            .Select(verb => Normalize(verb).Split(' ')[0])
            .Where(word => word.Length > 0);

    public IReadOnlyCollection<string> VerbWords()
    {
        return _registry.All().SelectMany(CommandWords).Distinct().ToList();
    }

    /// <summary>Said when an offer cannot land because the player holds too many quests.</summary>
    public const string LogFull = "Your quest log is full. QUESTS ABANDON one first.";

    public bool HandleSay(Entity player, string text)
    {
        var word = Normalize(text);
        var room = player.LocationRoomId != null ? _world.GetRoom(player.LocationRoomId) : null;
        if (word.Length == 0 || room == null)
        {
            return false;
        }

        // An answer to an NPC the player is already working with comes before any new offer.
        var answered = false;
        foreach (var (quest, objective) in CurrentObjectives(player, "respond"))
        {
            if (Normalize(objective.Say) != word || !IsPresent(room, objective.Npc))
            {
                continue;
            }
            answered |= Fire(player, quest, objective);
        }
        if (answered)
        {
            return true;
        }

        var handled = false;
        foreach (var quest in _registry.All().Where(q => q.Offer?.Say != null).ToList())
        {
            if (Normalize(quest.Offer!.Say) != word || !IsPresent(room, quest.Giver))
            {
                continue;
            }
            handled |= AnswerOffer(player, quest);
        }
        return handled;
    }

    public void HandleEnter(Entity player, string roomId)
    {
        foreach (var quest in _registry.All().Where(q => q.Offer?.Enter == roomId).ToList())
        {
            if (_quests.GetStatus(player, quest.Id) != QuestStatus.Open)
            {
                continue;
            }
            var result = _quests.TryAccept(player, quest.Id, out var refusal, tell: quest.Offer!.Tell);
            if (result == AcceptQuestResult.Refused)
            {
                Tell(player, refusal);
            }
            else if (result == AcceptQuestResult.CapReached)
            {
                Tell(player, LogFull);
            }
        }
    }

    /// <summary>Returns false when the typed text is no quest verb this player can use here.</summary>
    public bool HandleVerb(Entity player, string typed)
    {
        var verb = Normalize(typed);
        var handled = false;
        foreach (var (quest, objective) in CurrentObjectives(player, "act"))
        {
            if (Normalize(objective.Verb) != verb)
            {
                continue;
            }
            if (!string.IsNullOrEmpty(objective.Room) && objective.Room != player.LocationRoomId)
            {
                continue;
            }
            handled |= Fire(player, quest, objective);
        }
        return handled;
    }

    /// <summary>The command behind every act verb. Says so when there is nothing here to do it to.</summary>
    /// <summary>
    /// The handler behind a quest verb command. It takes the command word and its arguments
    /// as the router split them, so a verb typed inside a chain ("n;rub stone") still matches.
    /// </summary>
    public void RunVerbCommand(Guid entityId, string command, IReadOnlyList<string> arguments)
    {
        var player = _world.GetEntity(entityId);
        var typed = string.Join(" ", arguments.Prepend(command));
        if (player == null || player.Type != EntityTypes.Player || HandleVerb(player, typed)) { return; }
        var verb = Normalize(typed);
        var room = player.LocationRoomId == null ? null : _world.GetRoom(player.LocationRoomId);
        if (room != null && verb.Length > 0)
        {
            foreach (var quest in _registry.All())
            {
                if (quest.Offer?.Verb != null && Normalize(quest.Offer.Verb) == verb &&
                    IsPresent(room, quest.Giver) && AnswerOffer(player, quest)) { return; }
            }
        }
        if (!ExplainVerb(player, verb))
        {
            _messenger.Tell(entityId, NothingHappens);
        }
    }

    private bool ExplainVerb(Entity player, string verb)
    {
        // Only a matching, current action may explain a failed gate. Never reveal a later stage.
        foreach (var (_, objective) in CurrentObjectives(player, "act"))
        {
            if (objective.Feedback != null && objective.Room == player.LocationRoomId &&
                Normalize(objective.Verb) == verb && Tell(player, objective.Feedback.Blocked))
            {
                return true;
            }
        }
        foreach (var (quest, objective) in ActObjectives())
        {
            if (objective.Feedback == null || objective.Room != player.LocationRoomId ||
                Normalize(objective.Verb) != verb) { continue; }
            var line = _quests.GetStatus(player, quest.Id) switch
            {
                QuestStatus.Open => objective.Feedback.Before,
                QuestStatus.Done => objective.Feedback.After,
                _ => null
            };
            if (Tell(player, line)) { return true; }
        }
        return false;
    }

    private bool Fire(Entity player, QuestDefinition quest, QuestObjective objective)
    {
        var outcome = _quests.FireTrigger(player, quest.Id, objective.Id, out var refusal);
        if (outcome == TriggerOutcome.Refused)
        {
            Tell(player, refusal);
        }
        return outcome != TriggerOutcome.NoMatch;
    }

    private bool AnswerOffer(Entity player, QuestDefinition quest)
    {
        switch (_quests.GetStatus(player, quest.Id))
        {
            case QuestStatus.Open:
                var result = _quests.TryAccept(player, quest.Id, out var refusal, tell: quest.Offer!.Tell);
                if (result == AcceptQuestResult.Refused)
                {
                    Tell(player, refusal);
                }
                else if (result == AcceptQuestResult.CapReached)
                {
                    Tell(player, LogFull);
                }
                return true;

            case QuestStatus.Locked:
                return Tell(player, quest.Prereqs.Refuse);

            case QuestStatus.Closed:
                return Tell(player, quest.Choice != null ? _choices.Get(quest.Choice)?.Taken : null);

            case QuestStatus.Active:
                return Tell(player, CurrentHint(player, quest));

            case QuestStatus.Done:
                return Tell(player, quest.Offer!.After);

            default:
                return false;
        }
    }

    private string? CurrentHint(Entity player, QuestDefinition quest)
    {
        var active = _quests.GetState(player.Id)?.Active.FirstOrDefault(q => q.QuestId == quest.Id);
        var stage = active == null ? null : quest.Stages.ElementAtOrDefault(active.StageIndex);
        if (stage == null)
        {
            return null;
        }
        if (!string.IsNullOrWhiteSpace(stage.Hint))
        {
            return stage.Hint;
        }

        var next = stage.Objectives.FirstOrDefault(o =>
            active!.Objectives.Any(p => p.ObjectiveId == o.Id && !p.Complete) && !string.IsNullOrWhiteSpace(o.Description));
        return next?.Description ?? stage.Description;
    }

    private IEnumerable<(QuestDefinition Quest, QuestObjective Objective)> CurrentObjectives(Entity player, string type)
    {
        var state = _quests.GetState(player.Id);
        if (state == null)
        {
            return [];
        }

        var found = new List<(QuestDefinition, QuestObjective)>();
        foreach (var active in state.Active)
        {
            var quest = _registry.Get(active.QuestId);
            var stage = quest?.Stages.ElementAtOrDefault(active.StageIndex);
            if (quest == null || stage == null)
            {
                continue;
            }
            found.AddRange(stage.Objectives.Where(o => o.Type == type).Select(o => (quest, o)));
        }
        return found;
    }

    private IEnumerable<(QuestDefinition Quest, QuestObjective Objective)> ActObjectives()
    {
        return _registry.All().SelectMany(quest => quest.Stages
            .SelectMany(stage => stage.Objectives)
            .Where(objective => objective.Type == "act")
            .Select(objective => (quest, objective)));
    }

    private static bool IsPresent(Room room, string? templateId)
    {
        return !string.IsNullOrEmpty(templateId)
            && room.Entities.Any(e => e.GetProperty<string>(CommonProperties.TemplateId) == templateId);
    }

    private bool Tell(Entity player, object? lines)
    {
        var text = BuiltinRules.TellText(lines);
        if (text == null)
        {
            return false;
        }
        _messenger.Tell(player.Id, text);
        return true;
    }

    private void OnPlayerSay(GameEvent evt)
    {
        var player = PlayerFrom(evt);
        if (player != null && evt.Data.TryGetValue("text", out var text) && text is string spoken)
        {
            HandleSay(player, spoken);
        }
    }

    private void OnPlayerMoved(GameEvent evt)
    {
        var player = PlayerFrom(evt);
        if (player != null && evt.Data.TryGetValue("new_room_id", out var roomId) && roomId is string newRoomId)
        {
            HandleEnter(player, newRoomId);
        }
    }

    // Engine events carry the player as the source. Script events carry it in the data.
    private Entity? PlayerFrom(GameEvent evt)
    {
        var id = evt.SourceEntityId;
        if (id == null && evt.Data.TryGetValue("playerId", out var raw) && Guid.TryParse(raw?.ToString(), out var parsed))
        {
            id = parsed;
        }
        var entity = id == null ? null : _world.GetEntity(id.Value);
        // Mobs move and speak through the same events. Quests are for players.
        return entity?.Type == EntityTypes.Player ? entity : null;
    }
}
