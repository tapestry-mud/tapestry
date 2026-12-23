using Tapestry.Engine.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Interactions;

/// <summary>
/// Works out which interactions a player can reach, which one their words mean, and runs it.
/// For any one input, at most one interaction runs.
/// </summary>
public sealed class InteractionService
{
    public const string NotHere = "You can't do that here.\r\n";
    public const string NotWhileFighting = "You can't do that while you are fighting.\r\n";

    /// <summary>The same line a battle-pace command gets while a swell is open.</summary>
    public const string SwellOpen = "The world has slowed. Read the swell.\r\n";

    // Reach, nearest first. It is the first thing that orders two matches.
    private const int Held = 0;
    private const int OnTheFloor = 1;
    private const int Standing = 2;
    private const int TheRoom = 3;

    private readonly InteractionRegistry _registry;
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly IRuleMessenger _messenger;
    private readonly VisibilityFilter? _visibility;
    private readonly Func<Guid, bool>? _inSwell;
    private readonly Func<Guid, bool>? _inCombat;

    public InteractionService(
        InteractionRegistry registry,
        World world,
        EventBus eventBus,
        IRuleMessenger messenger,
        VisibilityFilter? visibility = null,
        Func<Guid, bool>? inSwell = null,
        Func<Guid, bool>? inCombat = null)
    {
        _registry = registry;
        _world = world;
        _eventBus = eventBus;
        _messenger = messenger;
        _visibility = visibility;
        _inSwell = inSwell;
        _inCombat = inCombat;
    }

    public void Start()
    {
        _eventBus.Subscribe("command.succeeded", OnCommandSucceeded);
    }

    /// <summary>
    /// One player's one input, matched against what is in reach. The router asks it questions
    /// in order, and each interaction is checked at most once.
    /// </summary>
    public sealed class Attempt
    {
        internal Attempt(Entity player, IReadOnlyList<InteractionMatch> matches)
        {
            Player = player;
            Matches = matches;
            Checks = new InteractionCheck?[matches.Count];
        }

        internal Entity Player { get; }
        internal IReadOnlyList<InteractionMatch> Matches { get; }
        internal InteractionCheck?[] Checks { get; }
    }

    /// <summary>Null when nothing in reach fits the words, which is the usual case.</summary>
    public Attempt? Begin(Guid playerId, string command, IReadOnlyList<string> arguments)
    {
        if (_registry.IsEmpty)
        {
            return null;
        }
        var player = _world.GetEntity(playerId);
        if (player == null || player.Type != EntityTypes.Player)
        {
            return null;
        }
        var matches = Find(player, arguments.Prepend(command).ToList());
        return matches.Count == 0 ? null : new Attempt(player, matches);
    }

    /// <summary>
    /// Runs the first match that applies, among those typed with the verb in full or among
    /// those typed with it abbreviated. True when the input has been dealt with, which
    /// includes being refused for its pace.
    /// </summary>
    public bool TryRun(Attempt attempt, bool exactVerb)
    {
        // Something not yet done goes before something done again, so two quests that want
        // the same act are each paid in turn and neither starves.
        foreach (var repeat in new[] { false, true })
        {
            for (var i = 0; i < attempt.Matches.Count; i++)
            {
                var match = attempt.Matches[i];
                if (match.ExactVerb != exactVerb)
                {
                    continue;
                }
                var check = CheckOf(attempt, i);
                if (!check.Applies || check.Repeat != repeat)
                {
                    continue;
                }
                Perform(attempt.Player, match, paced: true);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// What to say when no interaction ran and no command took the input. True when
    /// something was said, so the router does not say "Huh?".
    /// </summary>
    public bool TellFallback(Guid playerId, Attempt? attempt, string command, IReadOnlyList<string>? arguments = null)
    {
        if (attempt != null)
        {
            for (var i = 0; i < attempt.Matches.Count; i++)
            {
                var explain = CheckOf(attempt, i).Explain;
                if (!string.IsNullOrWhiteSpace(explain))
                {
                    _messenger.Tell(playerId, explain);
                    return true;
                }
            }
        }

        var word = InteractionRegistry.Words(command).FirstOrDefault();
        var player = _world.GetEntity(playerId);
        if (word == null || player?.Type != EntityTypes.Player || !_registry.KnowsVerb(word))
        {
            return false;
        }

        // The verb alone, standing at something it works on: it needs a noun. Said only for
        // what the player could be told about anyway, so it gives away no puzzle.
        var alone = arguments == null || arguments.Count == 0;
        var needsNoun = alone && InReach(player).Any(c =>
            c.Interaction.NounFromTarget && !c.Interaction.Hidden && c.Interaction.Words[0] == word
            && c.Interaction.Check(player, c.Target).Useful);
        _messenger.Tell(playerId, needsNoun ? char.ToUpperInvariant(word[0]) + word[1..] + " what?\r\n" : NotHere);
        return true;
    }

    /// <summary>
    /// Every verb interaction in reach that the typed words fit, in the one fixed order:
    /// verb typed in full before abbreviated, then nearest (held, on the floor, an NPC, the
    /// room), then higher priority, then earlier registered.
    /// </summary>
    public IReadOnlyList<InteractionMatch> Find(Entity player, IReadOnlyList<string> typed)
    {
        var words = InteractionRegistry.Words(string.Join(' ', typed));
        if (words.Length == 0 || !_registry.AnyVerbStartsWith(words[0]))
        {
            return [];
        }

        var matches = new List<InteractionMatch>();
        foreach (var group in InReach(player).Where(c => c.Interaction.Words.Length > 0).GroupBy(c => c.Interaction))
        {
            var interaction = group.Key;
            if (!IsAbbreviationOf(words[0], interaction.Words[0]))
            {
                continue;
            }
            var exact = words[0] == interaction.Words[0];
            var found = interaction.NounFromTarget
                ? ByKeyword(player, group, words)
                : ByPhrase(group, words, interaction);
            if (found != null)
            {
                matches.Add(new InteractionMatch(interaction, found.Value.Target, exact, found.Value.Reach));
            }
        }

        return Ordered(matches);
    }

    /// <summary>False when no pack declared any interaction, so there is nothing to list anywhere.</summary>
    public bool HasAny => !_registry.IsEmpty;

    /// <summary>What this player could usefully do here, for clients and for text. Hidden ones are never in it.</summary>
    public IReadOnlyList<InteractionListing> ListFor(Entity player)
    {
        if (_registry.IsEmpty || player.Type != EntityTypes.Player)
        {
            return [];
        }

        var listed = new List<InteractionListing>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var inReach = InReach(player)
            .Where(c => !c.Interaction.Hidden)
            .OrderBy(c => c.Reach)
            .ThenByDescending(c => c.Interaction.Priority)
            .ThenBy(c => c.Interaction.Order);
        foreach (var (interaction, target, _) in inReach)
        {
            var text = Display(interaction, target);
            if (seen.Contains(text))
            {
                continue;
            }
            var check = interaction.Check(player, target);
            if (!check.Useful)
            {
                continue;
            }
            seen.Add(text);
            var role = interaction.QuestId == null
                ? null
                : check.Recovery ? InteractionListing.RoleRecovery : interaction.QuestRole;
            listed.Add(new InteractionListing(
                text,
                target?.Name,
                interaction.Place.ToString().ToLowerInvariant(),
                interaction.QuestId,
                role,
                interaction.QuestId == null ? null : interaction.QuestName));
        }
        return listed;
    }

    private static string Display(Interaction interaction, Entity? target)
    {
        if (interaction.Command != null)
        {
            var command = interaction.Command.ToLowerInvariant();
            return target == null ? command : command + " " + KeywordOf(target);
        }
        return interaction.NounFromTarget && target != null
            ? interaction.Words[0] + " " + KeywordOf(target)
            : string.Join(' ', interaction.Words);
    }

    // The word a player would most naturally type for a thing: a keyword that is also in its name.
    private static string KeywordOf(Entity entity)
    {
        var nameWords = entity.Name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var keyword = entity.Keywords.OrderBy(k => k, StringComparer.Ordinal)
                .FirstOrDefault(k => nameWords.Contains(k.ToLowerInvariant()))
            ?? entity.Keywords.OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault()
            ?? nameWords.LastOrDefault()
            ?? entity.Name;
        return keyword.ToLowerInvariant();
    }

    private static (Entity? Target, int Reach)? ByPhrase(
        IEnumerable<(Interaction Interaction, Entity? Target, int Reach)> inReach, string[] words, Interaction interaction)
    {
        if (words.Length != interaction.Words.Length)
        {
            return null;
        }
        for (var i = 1; i < words.Length; i++)
        {
            if (!IsAbbreviationOf(words[i], interaction.Words[i]))
            {
                return null;
            }
        }
        var nearest = inReach.OrderBy(c => c.Reach).First();
        return (nearest.Target, nearest.Reach);
    }

    private (Entity? Target, int Reach)? ByKeyword(
        Entity player, IEnumerable<(Interaction Interaction, Entity? Target, int Reach)> inReach, string[] words)
    {
        if (words.Length < 2)
        {
            return null;
        }
        var nouns = words[1..];
        int? ordinal = null;
        var dot = nouns[0].IndexOf('.');
        if (dot > 0 && int.TryParse(nouns[0][..dot], out var n) && n >= 1)
        {
            ordinal = n;
            nouns[0] = nouns[0][(dot + 1)..];
        }

        bool Named(Entity entity) => nouns.All(noun => noun.Length > 0 && ArgResolver.MatchesInput(entity, noun));

        // With no number the player means the nearest thing of that name this works on.
        if (ordinal == null)
        {
            var nearest = inReach.Where(c => c.Target != null && Named(c.Target)).OrderBy(c => c.Reach).Take(1).ToList();
            return nearest.Count == 0 ? null : (nearest[0].Target, nearest[0].Reach);
        }

        // With a number, 2.STONE is the same stone every command would pick: counted among
        // everything of that name, what is held first, then what is in the room.
        var counted = player.Contents.Where(Named).Skip(ordinal.Value - 1).FirstOrDefault()
            ?? Seen(player).Where(Named).Skip(ordinal.Value - 1).FirstOrDefault();
        var hit = inReach.Where(c => counted != null && ReferenceEquals(c.Target, counted)).Take(1).ToList();
        return hit.Count == 0 ? null : (hit[0].Target, hit[0].Reach);
    }

    private IEnumerable<Entity> Seen(Entity player)
    {
        var room = player.LocationRoomId == null ? null : _world.GetRoom(player.LocationRoomId);
        if (room == null)
        {
            return [];
        }
        return room.Entities.Where(e => _visibility == null || _visibility.CanSee(player, e)).ToList();
    }

    private static bool IsAbbreviationOf(string typed, string word)
    {
        return typed.Length > 0 && word.StartsWith(typed, StringComparison.Ordinal);
    }

    private static List<InteractionMatch> Ordered(IEnumerable<InteractionMatch> matches)
    {
        return matches
            .OrderByDescending(m => m.ExactVerb)
            .ThenBy(m => m.Reach)
            .ThenByDescending(m => m.Interaction.Priority)
            .ThenBy(m => m.Interaction.Order)
            .ToList();
    }

    /// <summary>Every interaction attached to something this player can reach, with that thing.</summary>
    private IEnumerable<(Interaction Interaction, Entity? Target, int Reach)> InReach(Entity player)
    {
        var room = player.LocationRoomId == null ? null : _world.GetRoom(player.LocationRoomId);
        if (room == null)
        {
            yield break;
        }

        foreach (var held in player.Contents.ToList())
        {
            foreach (var interaction in At(InteractionPlace.Item, held))
            {
                yield return (interaction, held, Held);
            }
        }

        foreach (var entity in room.Entities.ToList())
        {
            if (entity.Id == player.Id || entity.Type == EntityTypes.Player)
            {
                continue;
            }
            if (_visibility != null && !_visibility.CanSee(player, entity))
            {
                continue;
            }
            var isNpc = entity.Type == EntityTypes.Npc;
            foreach (var interaction in At(isNpc ? InteractionPlace.Npc : InteractionPlace.Item, entity))
            {
                yield return (interaction, entity, isNpc ? Standing : OnTheFloor);
            }
        }

        foreach (var interaction in _registry.At(InteractionPlace.Room, room.Id))
        {
            yield return (interaction, null, TheRoom);
        }
    }

    private IReadOnlyList<Interaction> At(InteractionPlace place, Entity entity)
    {
        var template = entity.GetProperty<string>(CommonProperties.TemplateId);
        return string.IsNullOrEmpty(template) ? [] : _registry.At(place, template);
    }

    private static InteractionCheck CheckOf(Attempt attempt, int index)
    {
        var match = attempt.Matches[index];
        return attempt.Checks[index] ??= match.Interaction.Check(attempt.Player, match.Target);
    }

    private void Perform(Entity player, InteractionMatch match, bool paced)
    {
        var interaction = match.Interaction;
        if (paced && interaction.Pace == InteractionPace.Battle && _inSwell != null && _inSwell(player.Id))
        {
            _messenger.Tell(player.Id, SwellOpen);
            return;
        }
        if (paced && interaction.Pace == InteractionPace.Calm && _inCombat != null && _inCombat(player.Id))
        {
            _messenger.Tell(player.Id, NotWhileFighting);
            return;
        }

        interaction.Run(player, match.Target);
        _eventBus.Publish(new GameEvent
        {
            Type = "interaction.performed",
            SourceEntityId = player.Id,
            TargetEntityId = match.Target?.Id,
            RoomId = player.LocationRoomId,
            Data = { ["name"] = interaction.Name, ["owner"] = interaction.Owner },
        });
    }

    // An existing command just worked. If an interaction here is watching that command, on
    // this thing, the first one that applies counts it. The command has already run on its
    // own terms, so its pace was its own.
    private void OnCommandSucceeded(GameEvent evt)
    {
        if (_registry.IsEmpty || evt.SourceEntityId == null)
        {
            return;
        }
        var player = _world.GetEntity(evt.SourceEntityId.Value);
        if (player == null || player.Type != EntityTypes.Player
            || evt.Data.GetValueOrDefault("command") is not string command)
        {
            return;
        }

        var targets = new HashSet<Guid>();
        if (evt.Data.GetValueOrDefault("targets") is IEnumerable<string> ids)
        {
            foreach (var id in ids)
            {
                if (Guid.TryParse(id, out var parsed))
                {
                    targets.Add(parsed);
                }
            }
        }

        var watching = InReach(player)
            .Where(c => string.Equals(c.Interaction.Command, command, StringComparison.OrdinalIgnoreCase))
            .Where(c => c.Target == null || targets.Contains(c.Target.Id))
            .Select(c => new InteractionMatch(c.Interaction, c.Target, true, c.Reach));
        var ordered = Ordered(watching);
        var checks = ordered.Select(m => m.Interaction.Check(player, m.Target)).ToList();
        foreach (var repeat in new[] { false, true })
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                if (checks[i].Applies && checks[i].Repeat == repeat)
                {
                    Perform(player, ordered[i], paced: false);
                    return;
                }
            }
        }
    }
}
