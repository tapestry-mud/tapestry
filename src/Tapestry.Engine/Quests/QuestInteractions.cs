using Tapestry.Engine.Interactions;
using Tapestry.Engine.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Quests;

/// <summary>
/// The parts of a quest a player touches directly: saying a giver's word, walking into
/// an offering room, answering an NPC, and doing something in a place. That last kind is
/// handed to the interaction layer: a quest's verbs are never commands.
/// </summary>
public class QuestInteractions
{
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

    /// <summary>
    /// What was said, cut into words: lower case runs of letters and digits. Everything else
    /// only separates them, so "boat's" is "boat" and "s", and "boathouse" is one word.
    /// </summary>
    public static string[] SpokenWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inWord = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (inWord && start < 0)
            {
                start = i;
            }
            else if (!inWord && start >= 0)
            {
                words.Add(text[start..i].ToLowerInvariant());
                start = -1;
            }
        }
        return words.ToArray();
    }

    /// <summary>A keyword as it is compared: its words, single spaced. Empty when it has none.</summary>
    public static string KeywordPhrase(string? keyword) => string.Join(' ', SpokenWords(keyword));

    /// <summary>Each different keyword in a list, as it is compared. Entries with no words are left out.</summary>
    public static IReadOnlyList<string> KeywordPhrases(IEnumerable<string>? keywords) =>
        (keywords ?? []).Select(KeywordPhrase).Where(phrase => phrase.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// How many words the longest keyword heard in the sentence has, or 0 when none is heard.
    /// A keyword is heard when its words appear together, in order, as whole words.
    /// </summary>
    public static int Heard(IReadOnlyList<string> spoken, IEnumerable<string>? keywords)
    {
        var longest = 0;
        foreach (var keyword in keywords ?? [])
        {
            var phrase = SpokenWords(keyword);
            if (phrase.Length > longest && Holds(spoken, phrase))
            {
                longest = phrase.Length;
            }
        }
        return longest;
    }

    private static bool Holds(IReadOnlyList<string> spoken, string[] phrase)
    {
        for (var at = 0; at + phrase.Length <= spoken.Count; at++)
        {
            var same = true;
            for (var i = 0; i < phrase.Length && same; i++)
            {
                same = spoken[at + i] == phrase[i];
            }
            if (same)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Everything this quest lets a player do in a place: its act objectives, and an offer
    /// made by a verb or by a watched command. A badly formed one is skipped here and
    /// reported by the boot check.
    /// </summary>
    public IEnumerable<Interaction> InteractionsOf(QuestDefinition quest)
    {
        var owner = quest.PackNamespace ?? quest.PackName ?? "";
        // Two objectives with one id would be two registrations with one name, which the seal
        // refuses without naming the quest. The boot check names it; here the first one stands.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stage in quest.Stages)
        {
            foreach (var objective in stage.Objectives.Where(o => o.Type == "act"))
            {
                var place = PlaceOf(objective.Room, objective.Npc, objective.Item);
                if (place == null || !ExactlyOne(objective.Verb, objective.Command) || HasNoWords(objective.Verb)
                    || !names.Add($"{owner}/quest:{quest.Id}/{stage.Id}/{objective.Id}"))
                {
                    continue;
                }
                yield return new Interaction
                {
                    Source = QuestSource,
                    Name = $"{owner}/quest:{quest.Id}/{stage.Id}/{objective.Id}",
                    Owner = owner,
                    SourceFile = quest.SourceFile ?? "",
                    Lenient = quest.Lenient,
                    Verb = Blank(objective.Verb),
                    Command = Blank(objective.Command),
                    Place = place.Value.Place,
                    PlaceId = place.Value.Id,
                    Pace = PaceOf(objective.Pace),
                    Hidden = objective.Hint == HintNever,
                    QuestId = quest.Id,
                    QuestName = quest.Name,
                    QuestRole = InteractionListing.RoleObjective,
                    Check = (player, _) => CheckAct(player, quest, objective),
                    Run = (player, _) => Fire(player, quest, objective),
                };
            }
        }

        if (quest.Offer is { } offer && ExactlyOne(offer.Verb, offer.Command) && !HasNoWords(offer.Verb))
        {
            var place = !string.IsNullOrEmpty(offer.Item)
                ? (InteractionPlace.Item, offer.Item)
                : !string.IsNullOrEmpty(quest.Giver) ? (InteractionPlace.Npc, quest.Giver) : ((InteractionPlace, string)?)null;
            if (place != null)
            {
                yield return new Interaction
                {
                    Source = QuestSource,
                    Name = $"{owner}/quest:{quest.Id}/offer",
                    Owner = owner,
                    SourceFile = quest.SourceFile ?? "",
                    Lenient = quest.Lenient,
                    Verb = Blank(offer.Verb),
                    Command = Blank(offer.Command),
                    Place = place.Value.Item1,
                    PlaceId = place.Value.Item2,
                    Pace = PaceOf(offer.Pace),
                    Hidden = offer.Hint == HintNever,
                    QuestId = quest.Id,
                    QuestName = quest.Name,
                    QuestRole = InteractionListing.RoleOffer,
                    Check = (player, _) => CheckOffer(player, quest),
                    Run = (player, _) => Accept(player, quest),
                };
            }
        }
    }

    public const string QuestSource = "quest";

    /// <summary>A verb was written, but nothing is left of it once punctuation is gone.</summary>
    public static bool HasNoWords(string? verb) =>
        !string.IsNullOrWhiteSpace(verb) && InteractionRegistry.Words(verb).Length == 0;

    public const string HintActive = "active";
    public const string HintNever = "never";

    public static readonly IReadOnlySet<string> Paces = new HashSet<string> { "free", "battle", "calm" };
    public static readonly IReadOnlySet<string> Hints = new HashSet<string> { HintActive, HintNever };

    private static InteractionPace PaceOf(string? pace) => pace switch
    {
        "battle" => InteractionPace.Battle,
        "calm" => InteractionPace.Calm,
        _ => InteractionPace.Free,
    };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static bool ExactlyOne(string? a, string? b) => string.IsNullOrWhiteSpace(a) != string.IsNullOrWhiteSpace(b);

    /// <summary>The one room, NPC or item an act names, or null when it names none or several.</summary>
    public static (InteractionPlace Place, string Id)? PlaceOf(string? room, string? npc, string? item)
    {
        var named = new (InteractionPlace Place, string? Id)[]
        {
            (InteractionPlace.Room, room), (InteractionPlace.Npc, npc), (InteractionPlace.Item, item),
        }.Where(p => !string.IsNullOrEmpty(p.Id)).ToList();
        return named.Count == 1 ? (named[0].Place, named[0].Id!) : null;
    }

    // An act applies while it is in the player's current stage and its condition passes.
    // Otherwise it may still have a line: why not now, how to start, or that it is over.
    private InteractionCheck CheckAct(Entity player, QuestDefinition quest, QuestObjective objective)
    {
        switch (_quests.ReadyToTrigger(player, quest.Id, objective.Id))
        {
            case TriggerReadiness.Ready:
                return InteractionCheck.Live;
            case TriggerReadiness.ReadyAgain:
                return InteractionCheck.Again;
            case TriggerReadiness.ReadyToRecover:
                return InteractionCheck.Recover;
            case TriggerReadiness.Blocked:
                return InteractionCheck.Say(BuiltinRules.TellText(objective.Feedback?.Blocked));
        }

        // Only this quest's own state may speak. A later stage is never given away.
        return _quests.GetStatus(player, quest.Id) switch
        {
            QuestStatus.Open => InteractionCheck.Say(BuiltinRules.TellText(objective.Feedback?.Before)),
            QuestStatus.Done => InteractionCheck.Say(BuiltinRules.TellText(objective.Feedback?.After)),
            _ => InteractionCheck.None,
        };
    }

    private InteractionCheck CheckOffer(Entity player, QuestDefinition quest)
    {
        object? line = _quests.GetStatus(player, quest.Id) switch
        {
            QuestStatus.Open => null,
            QuestStatus.Locked => quest.Prereqs.Refuse,
            QuestStatus.Closed => quest.Choice != null ? _choices.Get(quest.Choice)?.Taken : null,
            QuestStatus.Active => CurrentHint(player, quest),
            QuestStatus.Done => quest.Offer!.After,
            _ => null,
        };
        return _quests.GetStatus(player, quest.Id) == QuestStatus.Open
            ? InteractionCheck.Live
            : InteractionCheck.Say(BuiltinRules.TellText(line));
    }

    private void Accept(Entity player, QuestDefinition quest)
    {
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

    /// <summary>Said when an offer cannot land because the player holds too many quests.</summary>
    public const string LogFull = "Your quest log is full. QUESTS ABANDON one first.";

    /// <summary>
    /// One sentence is heard by at most one thing. Whatever would move a quest on is asked
    /// before whatever would only say a line again. Within each, an exact phrase (say) is
    /// asked before any keyword, and an answer to an NPC the player is already working with
    /// before a new offer. Only NPCs in the room are asked, and only the player's current
    /// objectives.
    /// </summary>
    public bool HandleSay(Entity player, string text)
    {
        var room = player.LocationRoomId != null ? _world.GetRoom(player.LocationRoomId) : null;
        var phrase = Normalize(text);
        var spoken = SpokenWords(text);
        if (room == null || (phrase.Length == 0 && spoken.Length == 0))
        {
            return false;
        }

        var answers = CurrentObjectives(player, "respond").Where(a => IsPresent(room, a.Objective.Npc)).ToList();
        var offers = _registry.All().Where(q => q.Offer != null && IsPresent(room, q.Giver))
            .OrderBy(q => q.Id, StringComparer.Ordinal).ToList();

        foreach (var advancing in new[] { true, false })
        {
            if (AnswerOne(player, answers, advancing, objective => IsPhrase(objective.Say, phrase) ? 1 : 0)
                || OfferOne(player, offers, advancing, offer => IsPhrase(offer.Say, phrase) ? 1 : 0)
                || AnswerOne(player, answers, advancing, objective => Heard(spoken, objective.Keywords))
                || OfferOne(player, offers, advancing, offer => Heard(spoken, offer.Keywords)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsPhrase(string? declared, string phrase) =>
        phrase.Length > 0 && !string.IsNullOrWhiteSpace(declared) && Normalize(declared) == phrase;

    // Among the answers that hear the sentence: the longest match, then one never given before
    // one given and lost, then the quest taken first and the order written in its stage.
    // An answer already given and still held is not advancing: it only says its line again.
    private bool AnswerOne(Entity player, List<(QuestDefinition Quest, QuestObjective Objective)> answers, bool advancing, Func<QuestObjective, int> weigh)
    {
        var heard = answers
            .Select(answer => (Answer: answer, Weight: weigh(answer.Objective)))
            .Where(candidate => candidate.Weight > 0)
            .Select(candidate => (candidate.Answer, candidate.Weight,
                Ready: _quests.ReadyToTrigger(player, candidate.Answer.Quest.Id, candidate.Answer.Objective.Id)))
            .Where(candidate => advancing
                ? candidate.Ready is TriggerReadiness.Ready or TriggerReadiness.ReadyToRecover
                : candidate.Ready == TriggerReadiness.ReadyAgain)
            .OrderByDescending(candidate => candidate.Weight)
            .ThenBy(candidate => candidate.Ready == TriggerReadiness.Ready ? 0 : 1)
            .ToList();

        foreach (var (answer, _, _) in heard)
        {
            if (Fire(player, answer.Quest, answer.Objective))
            {
                return true;
            }
        }
        return false;
    }

    // Among the offers that hear the sentence: the longest match, then by quest id. An offer
    // that is not open is not advancing: it only has a line to say.
    private bool OfferOne(Entity player, List<QuestDefinition> offers, bool advancing, Func<QuestOffer, int> weigh)
    {
        var heard = offers
            .Select(quest => (Quest: quest, Weight: weigh(quest.Offer!)))
            .Where(candidate => candidate.Weight > 0
                && (_quests.GetStatus(player, candidate.Quest.Id) == QuestStatus.Open) == advancing)
            .OrderByDescending(candidate => candidate.Weight)
            .ToList();

        foreach (var (quest, _) in heard)
        {
            if (AnswerOffer(player, quest))
            {
                return true;
            }
        }
        return false;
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
                Accept(player, quest);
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
