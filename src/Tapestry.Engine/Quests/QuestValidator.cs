using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Classes;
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
}

public sealed class EngineQuestReferenceCatalog : IQuestReferenceCatalog
{
    private readonly SpawnManager _mobs;
    private readonly ItemRegistry _items;
    private readonly World _world;
    private readonly AbilityRegistry _abilities;
    private readonly ClassRegistry _classes;

    public EngineQuestReferenceCatalog(SpawnManager mobs, ItemRegistry items, World world, AbilityRegistry abilities, ClassRegistry classes)
    {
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
        "kill", "collect", "deliver", "visit", "milestone", "respond", "act", "check", "drill", "use",
    };

    private readonly QuestRegistry _quests;
    private readonly QuestChoiceRegistry _choices;
    private readonly QuestLineRegistry _lines;
    private readonly RuleEngine _rules;
    private readonly IQuestReferenceCatalog _catalog;
    private readonly QuestBootProblems _problems;
    private readonly ILogger<QuestValidator> _logger;
    private readonly List<string> _warnings = new();

    public QuestValidator(
        QuestRegistry quests,
        QuestChoiceRegistry choices,
        QuestLineRegistry lines,
        RuleEngine rules,
        IQuestReferenceCatalog catalog,
        QuestBootProblems problems,
        ILogger<QuestValidator>? logger = null)
    {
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
        CheckChoices();
        CheckLines();
        CheckCycles();
    }

    private void CheckQuest(QuestDefinition quest)
    {
        void Problem(string message) =>
            _problems.Add(quest.PackName ?? "(unknown pack)", quest.Lenient, quest.SourceFile, $"quest '{quest.Id}' {message}");

        void Need(bool exists, string what, string? id, string where)
        {
            if (!string.IsNullOrEmpty(id) && !exists)
            {
                Problem($"{where} names {what} '{id}', which does not exist");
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

        Need(_catalog.MobExists(quest.Giver ?? ""), "NPC", quest.Giver, "giver");
        Need(_choices.Get(quest.Choice ?? "") != null, "choice", quest.Choice, "choice");

        if (quest.Offer != null)
        {
            if (!string.IsNullOrWhiteSpace(quest.Offer.Say) && string.IsNullOrEmpty(quest.Giver))
            {
                Problem("has offer.say but no giver to say it to");
            }
            Need(_catalog.RoomExists(quest.Offer.Enter ?? ""), "room", quest.Offer.Enter, "offer.enter");
            Text(quest.Offer.Tell, "offer.tell");
            Text(quest.Offer.After, "offer.after");
        }

        Need(_catalog.ClassExists(quest.Prereqs.Class ?? ""), "class", quest.Prereqs.Class, "prereqs.class");
        foreach (var required in quest.Prereqs.QuestsCompleted.Concat(quest.Prereqs.QuestsNotCompleted))
        {
            Need(_quests.Get(required) != null, "quest", required, "prereqs");
        }
        Checks(quest.Prereqs.If, "prereqs.if");
        Text(quest.Prereqs.Refuse, "prereqs.refuse");

        Effects(quest.OnAccept, "on_accept");
        Effects(quest.Rewards.ToEffects(), "rewards");

        foreach (var stage in quest.Stages)
        {
            Text(stage.Tell, $"stage '{stage.Id}' tell");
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
                        Need(_catalog.MobExists(objective.Target), "NPC", objective.Target, where);
                        break;
                    case "collect":
                        Need(_catalog.ItemExists(objective.Target), "item", objective.Target, where);
                        break;
                    case "deliver":
                        Need(_catalog.ItemExists(objective.Target), "item", objective.Target, where);
                        break;
                    case "visit":
                        Need(_catalog.RoomExists(objective.Target), "room", objective.Target, where);
                        break;
                    case "respond":
                        Requires(!string.IsNullOrWhiteSpace(objective.Say) && !string.IsNullOrEmpty(objective.Npc), "say and npc");
                        break;
                    case "act":
                        Requires(!string.IsNullOrWhiteSpace(objective.Verb), "verb");
                        break;
                    case "check":
                        Requires(objective.If != null && objective.If.Count > 0, "if");
                        break;
                    case "use":
                        Requires(!string.IsNullOrEmpty(objective.Ability), "ability");
                        Need(_catalog.AbilityExists(objective.Ability ?? ""), "ability", objective.Ability, where);
                        break;
                    case "drill":
                        Requires(!string.IsNullOrEmpty(objective.Npc), "npc");
                        break;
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
            foreach (var reference in blocks.SelectMany(block => _rules.CheckReferences(block)).Where(r => r.Kind == "quest"))
            {
                needs.Add(RuleIds.Qualify(reference.Id, quest.PackNamespace));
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
