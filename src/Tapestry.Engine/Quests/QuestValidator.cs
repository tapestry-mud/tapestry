using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Classes;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Progression;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Quests;

/// <summary>What the rest of the world holds, as far as a quest file can point at it.</summary>
public interface IQuestReferenceCatalog
{
    bool MobExists(string id);
    bool ItemExists(string id);
    bool RoomExists(string id);
    bool AbilityExists(string id);
    bool ClassExists(string id);
    bool TrackExists(string name);

    /// <summary>The encounter preset a mob names, or null when it names none.</summary>
    string? MobEncounter(string id);
}

public sealed class EngineQuestReferenceCatalog : IQuestReferenceCatalog
{
    private readonly SpawnManager _mobs;
    private readonly ItemRegistry _items;
    private readonly World _world;
    private readonly AbilityRegistry _abilities;
    private readonly ClassRegistry _classes;
    private readonly ProgressionManager _progression;

    public EngineQuestReferenceCatalog(SpawnManager mobs, ItemRegistry items, World world, AbilityRegistry abilities, ClassRegistry classes, ProgressionManager progression)
    {
        _progression = progression;
        _mobs = mobs;
        _items = items;
        _world = world;
        _abilities = abilities;
        _classes = classes;
    }

    public bool MobExists(string id) => _mobs.GetTemplate(id) != null;
    public bool ItemExists(string id) => _items.HasTemplate(id);
    public bool RoomExists(string id) => _world.GetRoom(id) != null;
    public bool AbilityExists(string id) => _abilities.Has(id);
    public bool ClassExists(string id) => _classes.Has(id);
    public bool TrackExists(string name) => _progression.GetTrackDefinition(name) != null;

    public string? MobEncounter(string id)
    {
        var template = _mobs.GetTemplate(id);
        return template != null && template.Properties.TryGetValue(EncounterRules.Property, out var value) ? value?.ToString() : null;
    }
}

/// <summary>
/// The loud boot. Runs after every pack has loaded and the registries are sealed, and
/// refuses to start a strict pack whose quests point at something that is not there.
/// A quest is load-bearing exactly when something references it; nobody marks that by hand.
/// </summary>
public sealed class QuestValidator
{
    public static readonly IReadOnlySet<string> ObjectiveTypes = new HashSet<string>
    {
        "kill", "collect", "loot", "deliver", "visit", "milestone", "respond", "act", "check", "drill", "use",
    };

    private readonly QuestRegistry _quests;
    private readonly QuestChoiceRegistry _choices;
    private readonly QuestLineRegistry _lines;
    private readonly RuleEngine _rules;
    private readonly IQuestReferenceCatalog _catalog;
    private readonly QuestBootProblems _problems;
    private readonly ILogger<QuestValidator> _logger;
    private readonly List<string> _warnings = new();
    private readonly InteractionRegistry? _interactions;
    private readonly CommandRegistry? _commands;

    public QuestValidator(
        QuestRegistry quests,
        QuestChoiceRegistry choices,
        QuestLineRegistry lines,
        RuleEngine rules,
        IQuestReferenceCatalog catalog,
        QuestBootProblems problems,
        ILogger<QuestValidator>? logger = null,
        InteractionRegistry? interactions = null,
        CommandRegistry? commands = null)
    {
        _interactions = interactions;
        _commands = commands;
        _quests = quests;
        _choices = choices;
        _lines = lines;
        _rules = rules;
        _catalog = catalog;
        _problems = problems;
        _logger = logger ?? NullLogger<QuestValidator>.Instance;
    }

    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Collects every problem, logs the lenient ones, and stops the boot on the rest.</summary>
    public void Validate()
    {
        Collect();

        foreach (var warning in _warnings)
        {
            _logger.LogWarning("{Warning}", warning);
        }

        string Line(QuestBootProblem problem) => $"  [{problem.Pack}] {problem.File}: {problem.Message}";

        foreach (var problem in _problems.All.Where(p => p.Lenient))
        {
            _logger.LogWarning("Quest content problem (lenient pack):{Problem}", Line(problem));
        }

        var fatal = _problems.All.Where(p => !p.Lenient).ToList();
        if (fatal.Count > 0)
        {
            throw new InvalidOperationException(
                $"Quest content has {fatal.Count} problem(s). Fix them, or set validation: lenient in the pack manifest to boot anyway.\n"
                + string.Join("\n", fatal.Select(Line)));
        }
    }

    public void Collect()
    {
        foreach (var quest in _quests.All())
        {
            CheckQuest(quest);
        }
        CheckOfferWords();
        CheckAnswerWords();
        CheckChoices();
        CheckLines();
        CheckCycles();
        CheckInteractions();
    }

    // Every interaction, whoever declared it, against the commands that are really there.
    // This runs after the seal, so both registries are complete.
    private void CheckInteractions()
    {
        if (_interactions == null || _commands == null)
        {
            return;
        }

        foreach (var interaction in _interactions.All)
        {
            void Problem(string message) =>
                _problems.Add(interaction.Owner, interaction.Lenient, interaction.SourceFile, $"interaction '{interaction.Name}' {message}");

            if (interaction.Source != QuestInteractions.QuestSource)
            {
                var (kind, exists) = interaction.Place switch
                {
                    InteractionPlace.Room => ("room", _catalog.RoomExists(interaction.PlaceId)),
                    InteractionPlace.Npc => ("NPC", _catalog.MobExists(interaction.PlaceId)),
                    _ => ("item", _catalog.ItemExists(interaction.PlaceId)),
                };
                if (!exists)
                {
                    Problem($"is attached to {kind} '{interaction.PlaceId}', which does not exist");
                }
            }

            if (interaction.Command != null)
            {
                var watched = ExactCommand(interaction.Command);
                if (watched == null)
                {
                    Problem($"watches '{interaction.Command}', but there is no such command");
                }
                else if (!watched.Keyword.Equals(interaction.Command, StringComparison.OrdinalIgnoreCase))
                {
                    // The event carries the command's own word, so an alias would never match.
                    Problem($"watches '{interaction.Command}', which is an alias. Name the command itself: '{watched.Keyword}'");
                }
                else if (!watched.ReportsSuccess)
                {
                    Problem($"watches '{interaction.Command}', which does not report success, so it can never count");
                }
                continue;
            }

            if (interaction.Words.Length == 0)
            {
                continue;
            }
            var word = interaction.Words[0];
            var shadowed = ExactCommand(word);
            if (shadowed == null)
            {
                continue;
            }
            if (shadowed.Roles.Any(role => role is not ("player" or "mob")))
            {
                Problem($"starts with '{word}', which is the privileged command '{shadowed.Keyword}'. An interaction may not sit in front of a privileged command");
            }
            else
            {
                _warnings.Add($"[{interaction.Owner}] {interaction.SourceFile}: interaction '{string.Join(' ', interaction.Words)}' shares its first word with the command '{shadowed.Keyword}'. Where it applies, the interaction wins.");
            }
        }
    }

    // A command by its own word or alias. A prefix is not the command's word.
    private CommandRegistration? ExactCommand(string word)
    {
        var found = _commands!.Resolve(word);
        var exact = found != null && (found.Keyword.Equals(word, StringComparison.OrdinalIgnoreCase)
            || found.Aliases.Contains(word, StringComparer.OrdinalIgnoreCase));
        return exact ? found : null;
    }

    private void CheckQuest(QuestDefinition quest)
    {
        void Problem(string message) =>
            _problems.Add(quest.PackName ?? "(unknown pack)", quest.Lenient, quest.SourceFile, $"quest '{quest.Id}' {message}");

        void Warn(string message) =>
            _warnings.Add($"[{quest.PackName}] {quest.SourceFile}: quest '{quest.Id}' {message}");

        // Effects worth farming. An errand item handed out again is how a lost one is replaced.
        static bool Pays(string effect) => effect is "xp" or "gold" or "learn" or "class" or "race";

        void Need(bool exists, string what, string? id, string where)
        {
            if (!string.IsNullOrEmpty(id) && !exists)
            {
                Problem($"{where} names {what} '{id}', which does not exist");
            }
        }

        void OneOf(string? value, IReadOnlySet<string> allowed, string where)
        {
            if (value != null && !allowed.Contains(value))
            {
                Problem($"{where} is '{value}', and must be one of: {string.Join(", ", allowed.OrderBy(a => a, StringComparer.Ordinal))}");
            }
        }

        void Checks(IReadOnlyDictionary<string, object?>? block, string where)
        {
            foreach (var problem in _rules.ValidateChecks(block))
            {
                Problem($"{where}: {problem}");
            }
            References(_rules.CheckReferences(block), where);
        }

        void Effects(IEnumerable<IReadOnlyDictionary<string, object?>>? list, string where)
        {
            var effects = list?.ToList();
            foreach (var problem in _rules.ValidateEffects(effects))
            {
                Problem($"{where}: {problem}");
            }
            References(_rules.EffectReferences(effects), where);
            foreach (var step in effects ?? [])
            {
                if (step.TryGetValue("tell", out var text))
                {
                    Text(text, where + " tell");
                }
            }
        }

        void References(IEnumerable<RuleReference> references, string where)
        {
            foreach (var reference in references)
            {
                var full = RuleIds.Qualify(reference.Id, quest.PackNamespace);
                switch (reference.Kind)
                {
                    case "item":
                        Need(_catalog.ItemExists(full), "item", full, where);
                        break;
                    case "ability":
                        Need(_catalog.AbilityExists(reference.Id), "ability", reference.Id, where);
                        break;
                    case "class":
                        Need(_catalog.ClassExists(reference.Id), "class", reference.Id, where);
                        break;
                    case "quest":
                        Need(_quests.Get(full) != null, "quest", full, where);
                        break;
                    case "choice":
                        Need(_choices.Get(full) != null, "choice", full, where);
                        break;
                    case "track":
                        Need(_catalog.TrackExists(reference.Id), "progression track", reference.Id, where);
                        break;
                }
            }
        }

        void Text(object? value, string where)
        {
            var text = BuiltinRules.TellText(value);
            if (text != null && text.Any(c => c > 126 || (c < 32 && c != '\r' && c != '\n')))
            {
                Problem($"{where} must be plain 7-bit ASCII");
            }
        }

        // A keyword a player cannot type, or one with no words in it, would never be heard.
        void Keywords(IReadOnlyList<string>? keywords, string where)
        {
            if (keywords == null)
            {
                return;
            }
            if (keywords.Count == 0)
            {
                Problem($"{where} is empty. List a word, or leave it out");
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var keyword in keywords)
            {
                var phrase = QuestInteractions.KeywordPhrase(keyword);
                if (phrase.Length == 0)
                {
                    Problem($"{where} has an entry with no words in it");
                }
                else if (keyword.Any(c => c > 126 || c < 32))
                {
                    Problem($"{where} entry '{keyword}' must be plain 7-bit ASCII");
                }
                else if (!seen.Add(phrase))
                {
                    Problem($"{where} lists '{phrase}' twice");
                }
            }
        }

        Need(_catalog.MobExists(quest.Giver ?? ""), "NPC", quest.Giver, "giver");
        Need(_choices.Get(quest.Choice ?? "") != null, "choice", quest.Choice, "choice");

        if (quest.Offer != null)
        {
            if (!string.IsNullOrWhiteSpace(quest.Offer.Say) && string.IsNullOrEmpty(quest.Giver))
            {
                Problem("has offer.say but no giver to say it to");
            }
            var byKeyword = quest.Offer.Keywords != null;
            if (byKeyword && string.IsNullOrEmpty(quest.Giver))
            {
                Problem("has offer.keywords but no giver to say them to");
            }
            Keywords(quest.Offer.Keywords, "offer.keywords");
            var byVerb = !string.IsNullOrWhiteSpace(quest.Offer.Verb);
            var byCommand = !string.IsNullOrWhiteSpace(quest.Offer.Command);
            if (byVerb && byCommand)
            {
                Problem("has both offer.verb and offer.command, and an offer is one or the other");
            }
            if (QuestInteractions.HasNoWords(quest.Offer.Verb))
            {
                Problem("has an offer.verb with no words in it");
            }
            if ((byVerb || byCommand) && string.IsNullOrWhiteSpace(quest.Giver) && string.IsNullOrEmpty(quest.Offer.Item))
            {
                Problem("has an offer by verb or command, but neither a giver or an item to do it to");
            }
            if (string.IsNullOrWhiteSpace(quest.Offer.Say) && string.IsNullOrEmpty(quest.Offer.Enter) && !byVerb && !byCommand && !byKeyword)
            {
                Problem("has an offer without say, keywords, verb, command or enter, so nothing can start it");
            }
            Need(_catalog.ItemExists(quest.Offer.Item ?? ""), "item", quest.Offer.Item, "offer.item");
            OneOf(quest.Offer.Pace, QuestInteractions.Paces, "offer.pace");
            OneOf(quest.Offer.Hint, QuestInteractions.Hints, "offer.hint");
            Need(_catalog.RoomExists(quest.Offer.Enter ?? ""), "room", quest.Offer.Enter, "offer.enter");
            Text(quest.Offer.Tell, "offer.tell");
            Text(quest.Offer.After, "offer.after");
        }

        Need(_catalog.ClassExists(quest.Prereqs.Class ?? ""), "class", quest.Prereqs.Class, "prereqs.class");
        foreach (var required in quest.Prereqs.QuestsCompleted.Concat(quest.Prereqs.QuestsNotCompleted))
        {
            Need(_quests.Get(required) != null, "quest", required, "prereqs");
        }
        foreach (var track in quest.Prereqs.Level.Keys)
        {
            Need(_catalog.TrackExists(track), "progression track", track, "prereqs.level");
        }
        if (quest.Prereqs.MinLevel > 0)
        {
            // min_level is a bare number: it reads the default track.
            References(_rules.CheckReferences(new Dictionary<string, object?> { ["level"] = quest.Prereqs.MinLevel }), "prereqs.min_level");
        }
        Checks(quest.Prereqs.If, "prereqs.if");
        Text(quest.Prereqs.Refuse, "prereqs.refuse");

        Effects(quest.OnAccept, "on_accept");
        Effects(quest.Rewards.ToEffects(), "rewards");

        var canBeRetaken = quest.Abandonable && string.IsNullOrEmpty(quest.Choice) && !_lines.IsChapter(quest.Id);
        var farmable = quest.OnAccept.SelectMany(step => step.Keys).Where(Pays).Distinct().ToList();
        if (canBeRetaken && farmable.Count > 0)
        {
            Warn($"on_accept grants {string.Join(", ", farmable)}, and the quest can be abandoned and taken again. Set abandonable: false, or move the grant to rewards.");
        }

        foreach (var stage in quest.Stages)
        {
            Text(stage.Tell, $"stage '{stage.Id}' tell");
            // An objective written without an id is given one at registration, so only repeats can clash.
            foreach (var repeated in stage.Objectives.GroupBy(o => o.Id).Where(g => g.Count() > 1))
            {
                Problem($"stage '{stage.Id}' has more than one objective '{repeated.Key}'");
            }
            foreach (var objective in stage.Objectives)
            {
                var where = $"objective '{objective.Id}'";
                if (!ObjectiveTypes.Contains(objective.Type))
                {
                    Problem($"{where} has unknown type '{objective.Type}'");
                    continue;
                }

                void Requires(bool present, string field)
                {
                    if (!present)
                    {
                        Problem($"{where} is a {objective.Type} objective and needs {field}");
                    }
                }

                switch (objective.Type)
                {
                    case "kill":
                        Requires(!string.IsNullOrEmpty(objective.Target), "target");
                        Need(_catalog.MobExists(objective.Target), "NPC", objective.Target, where);
                        break;
                    case "collect":
                        Requires(!string.IsNullOrEmpty(objective.Target), "target");
                        Need(_catalog.ItemExists(objective.Target), "item", objective.Target, where);
                        break;
                    case "loot":
                        Requires(!string.IsNullOrEmpty(objective.Target), "target");
                        Need(_catalog.ItemExists(objective.Target), "item", objective.Target, where);
                        if (!string.IsNullOrEmpty(objective.From))
                        {
                            Need(_catalog.MobExists(objective.From), "NPC", objective.From, where);
                        }
                        break;
                    case "deliver":
                        Requires(!string.IsNullOrEmpty(objective.Target) && !string.IsNullOrEmpty(objective.Npc), "target and npc");
                        Need(_catalog.ItemExists(objective.Target), "item", objective.Target, where);
                        break;
                    case "visit":
                        Requires(!string.IsNullOrEmpty(objective.Target), "target");
                        Need(_catalog.RoomExists(objective.Target), "room", objective.Target, where);
                        break;
                    case "milestone":
                        if (objective.Count != 1)
                        {
                            Problem($"{where} is a milestone with count {objective.Count}. A milestone happens once.");
                        }
                        break;
                    case "respond":
                        Requires((!string.IsNullOrWhiteSpace(objective.Say) || objective.Keywords != null) && !string.IsNullOrEmpty(objective.Npc),
                            "say or keywords, and npc");
                        Keywords(objective.Keywords, where + " keywords");
                        break;
                    case "act":
                        if (string.IsNullOrWhiteSpace(objective.Verb) == string.IsNullOrWhiteSpace(objective.Command))
                        {
                            Problem($"{where} is an act and needs a verb or a command, and not both");
                        }
                        if (QuestInteractions.HasNoWords(objective.Verb))
                        {
                            Problem($"{where} has a verb with no words in it");
                        }
                        if (QuestInteractions.PlaceOf(objective.Room, objective.Npc, objective.Item) == null)
                        {
                            Problem($"{where} is an act and needs exactly one of room, npc or item");
                        }
                        // Its room and its NPC are checked with every objective's, further down.
                        Need(_catalog.ItemExists(objective.Item ?? ""), "item", objective.Item, where);
                        OneOf(objective.Pace, QuestInteractions.Paces, where + " pace");
                        OneOf(objective.Hint, QuestInteractions.Hints, where + " hint");
                        break;
                    case "check":
                        Requires(objective.If != null && objective.If.Count > 0, "if");
                        break;
                    case "use":
                        Requires(!string.IsNullOrEmpty(objective.Ability), "ability");
                        Need(_catalog.AbilityExists(objective.Ability ?? ""), "ability", objective.Ability, where);
                        if (!string.IsNullOrEmpty(objective.On) && _catalog.MobExists(objective.On)
                            && !EncounterRules.ForPreset(_catalog.MobEncounter(objective.On)).TargetableByAbilities)
                        {
                            Problem($"{where} aims an ability at NPC '{objective.On}', which does not accept abilities, so it can never be done");
                        }
                        break;
                    case "drill":
                        Requires(!string.IsNullOrEmpty(objective.Npc), "npc");
                        if (!string.IsNullOrEmpty(objective.Npc) && _catalog.MobExists(objective.Npc)
                            && EncounterRules.ForPreset(_catalog.MobEncounter(objective.Npc)).Continuous)
                        {
                            Problem($"{where} is a drill, but NPC '{objective.Npc}' is not a drill partner. Give it encounter: drill.");
                        }
                        break;
                }

                if (objective.Feedback is { } feedback)
                {
                    if (objective.Type != "act")
                    {
                        Problem($"{where} sets feedback, which only an act has");
                    }
                    Text(feedback.Before, where + " feedback.before");
                    Text(feedback.Blocked, where + " feedback.blocked");
                    Text(feedback.After, where + " feedback.after");
                }
                if (objective.Type != "act")
                {
                    foreach (var (field, value) in new[] { ("item", objective.Item), ("command", objective.Command), ("pace", objective.Pace), ("hint", objective.Hint) })
                    {
                        if (value != null)
                        {
                            Problem($"{where} sets {field}, which only an act has");
                        }
                    }
                }
                if (objective.Keywords != null && objective.Type != "respond")
                {
                    Problem($"{where} sets keywords, which only a respond has");
                }
                if (objective.From != null && objective.Type != "loot")
                {
                    Problem($"{where} sets from, which only a loot objective has");
                }

                if (objective.Credit != null)
                {
                    if (objective.Type != "kill")
                    {
                        Problem($"{where} sets credit, which only a kill objective has");
                    }
                    else if (objective.Credit is not (QuestObjective.CreditShared or QuestObjective.CreditPersonal))
                    {
                        Problem($"{where} has credit '{objective.Credit}'. Use '{QuestObjective.CreditShared}' or '{QuestObjective.CreditPersonal}'.");
                    }
                }

                if (objective.Type is "respond" or "act" && (objective.If == null || objective.If.Count == 0)
                    && objective.Do.SelectMany(step => step.Keys).Any(name => name != "tell"))
                {
                    Warn($"{where} has a do with no if. The player can repeat it for as long as the stage lasts.");
                }

                Need(_catalog.MobExists(objective.Npc ?? ""), "NPC", objective.Npc, where);
                Need(_catalog.MobExists(objective.On ?? ""), "NPC", objective.On, where);
                Need(_catalog.RoomExists(objective.Room ?? ""), "room", objective.Room, where);
                Checks(objective.If, where + " if");
                Effects(objective.Do, where + " do");
            }
        }
    }

    private void CheckOfferWords()
    {
        var offers = _quests.All()
            .Where(q => !string.IsNullOrWhiteSpace(q.Offer?.Say) && !string.IsNullOrEmpty(q.Giver))
            .GroupBy(q => (q.Giver, Word: QuestInteractions.Normalize(q.Offer!.Say)));

        foreach (var group in offers.Where(g => g.Count() > 1))
        {
            var first = group.First();
            _problems.Add(first.PackName ?? "(unknown pack)", group.All(q => q.Lenient), first.SourceFile,
                $"quests {string.Join(" and ", group.Select(q => $"'{q.Id}'"))} are both offered by '{group.Key.Giver}' on the word '{group.Key.Word}'");
        }

        var heard =
            from quest in _quests.All()
            where quest.Offer != null && !string.IsNullOrEmpty(quest.Giver)
            from phrase in QuestInteractions.KeywordPhrases(quest.Offer!.Keywords)
            group quest by (quest.Giver, Phrase: phrase);

        foreach (var group in heard.Where(g => g.Count() > 1))
        {
            var first = group.First();
            _problems.Add(first.PackName ?? "(unknown pack)", group.All(q => q.Lenient), first.SourceFile,
                $"quests {string.Join(" and ", group.Select(q => $"'{q.Id}'"))} are both offered by '{group.Key.Giver}' on the keyword '{group.Key.Phrase}'");
        }
    }

    // One sentence advances one answer. Two answers in one stage that hear the same thing
    // from the same NPC cannot be told apart, so that is a problem. Two quests doing it can
    // be, by which was taken first, so that is only worth knowing about, and only when a
    // player could hold both at once.
    private void CheckAnswerWords()
    {
        static IEnumerable<(string Kind, string Phrase)> Heard(QuestObjective objective)
        {
            var word = QuestInteractions.Normalize(objective.Say);
            if (word.Length > 0)
            {
                yield return ("word", word);
            }
            foreach (var phrase in QuestInteractions.KeywordPhrases(objective.Keywords))
            {
                yield return ("keyword", phrase);
            }
        }

        var lineOf = new Dictionary<string, string>();
        foreach (var line in _lines.All())
        {
            foreach (var chapter in line.Chapters)
            {
                lineOf.TryAdd(chapter, line.Id);
            }
        }

        // Options of one choice are never held together, and neither are chapters of one line.
        string HeldWith(QuestDefinition quest) =>
            !string.IsNullOrEmpty(quest.Choice) ? "choice:" + quest.Choice
            : lineOf.TryGetValue(quest.Id, out var line) ? "line:" + line
            : "quest:" + quest.Id;

        var heard =
            from quest in _quests.All()
            from stage in quest.Stages
            from objective in stage.Objectives
            where objective.Type == "respond" && !string.IsNullOrEmpty(objective.Npc)
            from trigger in Heard(objective)
            group (Quest: quest, Stage: stage, Objective: objective) by (objective.Npc, trigger.Kind, trigger.Phrase);

        foreach (var group in heard)
        {
            foreach (var stage in group.GroupBy(h => (h.Quest, h.Stage)).Where(g => g.Count() > 1))
            {
                var quest = stage.Key.Quest;
                _problems.Add(quest.PackName ?? "(unknown pack)", quest.Lenient, quest.SourceFile,
                    $"quest '{quest.Id}' stage '{stage.Key.Stage.Id}' has objectives {string.Join(" and ", stage.Select(h => $"'{h.Objective.Id}'"))} "
                    + $"both answering '{group.Key.Npc}' on the {group.Key.Kind} '{group.Key.Phrase}'");
            }

            var quests = group.Select(h => h.Quest).Distinct().ToList();
            if (quests.Select(HeldWith).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                _warnings.Add($"[{quests[0].PackName}] {quests[0].SourceFile}: quests {string.Join(" and ", quests.Select(q => $"'{q.Id}'"))} "
                    + $"both answer '{group.Key.Npc}' on the {group.Key.Kind} '{group.Key.Phrase}'. One sentence advances only one of them.");
            }
        }
    }

    private void CheckChoices()
    {
        foreach (var choice in _choices.All())
        {
            var options = _quests.All().Count(q => q.Choice == choice.Id);
            if (options < 2)
            {
                _warnings.Add($"[{choice.PackName}] {choice.SourceFile}: choice '{choice.Id}' has {options} option(s). A choice wants at least two.");
            }
            if (BuiltinRules.TellText(choice.Taken) is { } text && text.Any(c => c > 126))
            {
                _problems.Add(choice.PackName ?? "(unknown pack)", choice.Lenient, choice.SourceFile, $"choice '{choice.Id}' taken line must be plain 7-bit ASCII");
            }
        }
    }

    private void CheckLines()
    {
        var owner = new Dictionary<string, string>();
        foreach (var line in _lines.All())
        {
            void Problem(string message) =>
                _problems.Add(line.PackName ?? "(unknown pack)", line.Lenient, line.SourceFile, $"line '{line.Id}' {message}");

            foreach (var chapter in line.Chapters)
            {
                if (_quests.Get(chapter) == null)
                {
                    Problem($"names chapter '{chapter}', which does not exist");
                }
                else if (!owner.TryAdd(chapter, line.Id))
                {
                    Problem($"names chapter '{chapter}', which already belongs to line '{owner[chapter]}'");
                }
            }
        }
    }

    // A requires B when A cannot open or finish until B is done.
    private void CheckCycles()
    {
        var requires = new Dictionary<string, HashSet<string>>();
        foreach (var quest in _quests.All())
        {
            var needs = new HashSet<string>(quest.Prereqs.QuestsCompleted);
            var blocks = quest.Stages.SelectMany(s => s.Objectives).Where(o => o.Type == "check").Select(o => o.If).Append(quest.Prereqs.If);
            foreach (var block in blocks)
            {
                // Only "done" is a requirement. Waiting for a quest to be open or active is not.
                var wanted = block != null && block.TryGetValue("quest", out var argument) ? RuleArgs.Map(argument) : null;
                foreach (var (id, state) in wanted ?? new Dictionary<string, object?>())
                {
                    if (RuleArgs.Str(state) == "done")
                    {
                        needs.Add(RuleIds.Qualify(id, quest.PackNamespace));
                    }
                }
            }
            requires[quest.Id] = needs;
        }

        var done = new HashSet<string>();
        var reported = new HashSet<string>();
        foreach (var start in requires.Keys.OrderBy(id => id, StringComparer.Ordinal))
        {
            Walk(start, new List<string>());
        }

        void Walk(string id, List<string> path)
        {
            if (done.Contains(id) || !requires.ContainsKey(id))
            {
                return;
            }

            var at = path.IndexOf(id);
            if (at >= 0)
            {
                var loop = path.Skip(at).ToList();
                if (reported.Add(string.Join("|", loop.OrderBy(x => x, StringComparer.Ordinal))))
                {
                    var first = _quests.Get(loop[0])!;
                    _problems.Add(first.PackName ?? "(unknown pack)", loop.All(q => _quests.Get(q)?.Lenient == true), first.SourceFile,
                        $"quest requirements form a cycle: {string.Join(" -> ", loop.Append(id))}");
                }
                return;
            }

            path.Add(id);
            foreach (var next in requires[id])
            {
                Walk(next, path);
            }
            path.RemoveAt(path.Count - 1);
            done.Add(id);
        }
    }
}
