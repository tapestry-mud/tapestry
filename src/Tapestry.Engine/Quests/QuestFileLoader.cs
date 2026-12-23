using Tapestry.Engine.Rules;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Tapestry.Engine.Quests;

/// <summary>The pack a quest file belongs to.</summary>
public sealed record QuestPackInfo(string Directory, string Name, string Namespace, bool Lenient);

public sealed record QuestBootProblem(string Pack, bool Lenient, string File, string Message);

/// <summary>
/// Everything wrong with the quest content, gathered while loading and validating so a
/// boot reports all of it at once instead of the first broken file.
/// </summary>
public sealed class QuestBootProblems
{
    private readonly List<QuestBootProblem> _problems = new();

    public IReadOnlyList<QuestBootProblem> All => _problems;

    public void Add(string pack, bool lenient, string? file, string message)
    {
        _problems.Add(new QuestBootProblem(pack, lenient, file ?? "(unknown file)", message));
    }
}

/// <summary>
/// Reads one file from a pack's quests folder: a quest, a choice, or a line.
/// Bare ids written in the file get the pack's prefix here, once, so the rest of the
/// engine only ever sees full ids.
/// </summary>
public sealed class QuestFileLoader
{
    // Unknown keys are errors on purpose: a misspelled "offer" must not load as a quest nobody can start.
    private static readonly IDeserializer Strict = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer Peek = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly QuestRegistry _quests;
    private readonly QuestChoiceRegistry _choices;
    private readonly QuestLineRegistry _lines;
    private readonly QuestBootProblems _problems;

    public QuestFileLoader(QuestRegistry quests, QuestChoiceRegistry choices, QuestLineRegistry lines, QuestBootProblems problems)
    {
        _quests = quests;
        _choices = choices;
        _lines = lines;
        _problems = problems;
    }

    private sealed class Header
    {
        public string? Kind { get; set; }
        public string? Id { get; set; }
    }

    private sealed class ChoiceFile
    {
        public string Kind { get; set; } = "";
        public string Id { get; set; } = "";
        public string Pick { get; set; } = "one";
        public object? Taken { get; set; }
    }

    private sealed class LineFile
    {
        public string Kind { get; set; } = "";
        public string Id { get; set; } = "";
        public List<string> Chapters { get; set; } = new();
    }

    /// <returns>The quest, when the file held one and it loaded.</returns>
    public QuestDefinition? LoadFile(string file, string yaml, QuestPackInfo pack)
    {
        void Problem(string message) => _problems.Add(pack.Name, pack.Lenient, file, message);

        try
        {
            var header = Peek.Deserialize<Header>(yaml);
            if (header == null || string.IsNullOrWhiteSpace(header.Id))
            {
                Problem("has no id");
                return null;
            }

            var id = RuleIds.Qualify(header.Id, pack.Namespace);
            switch (header.Kind ?? "quest")
            {
                case "quest":
                    return LoadQuest(file, yaml, pack, id, Problem);

                case "choice":
                    var choice = Strict.Deserialize<ChoiceFile>(yaml);
                    if (choice.Pick != "one")
                    {
                        Problem($"choice '{id}' has pick: {choice.Pick}. Only 'one' is supported");
                        return null;
                    }
                    if (_choices.Get(id) is { } earlierChoice)
                    {
                        Problem($"choice '{id}' is already defined in {earlierChoice.SourceFile}");
                        return null;
                    }
                    _choices.Register(new QuestChoice
                    {
                        Id = id,
                        Pick = choice.Pick,
                        Taken = choice.Taken,
                        PackName = pack.Name,
                        PackNamespace = pack.Namespace,
                        Lenient = pack.Lenient,
                        SourceFile = file,
                    });
                    return null;

                case "line":
                    var line = Strict.Deserialize<LineFile>(yaml);
                    if (_lines.Get(id) is { } earlierLine)
                    {
                        Problem($"line '{id}' is already defined in {earlierLine.SourceFile}");
                        return null;
                    }
                    _lines.Register(new QuestLine
                    {
                        Id = id,
                        Chapters = line.Chapters.Select(chapter => RuleIds.Qualify(chapter, pack.Namespace)).ToList(),
                        PackName = pack.Name,
                        PackNamespace = pack.Namespace,
                        Lenient = pack.Lenient,
                        SourceFile = file,
                    });
                    return null;

                default:
                    Problem($"has kind '{header.Kind}'. Known kinds are quest, choice, and line");
                    return null;
            }
        }
        catch (Exception ex)
        {
            Problem("does not parse: " + Describe(ex));
            return null;
        }
    }

    private QuestDefinition? LoadQuest(string file, string yaml, QuestPackInfo pack, string id, Action<string> problem)
    {
        var quest = Strict.Deserialize<QuestDefinition>(yaml);

        // A key written with nothing after it parses as null. Treat it as left out.
        quest.Prereqs ??= new QuestPrereqs();
        quest.Prereqs.Level ??= new Dictionary<string, int>();
        quest.Prereqs.QuestsCompleted ??= new List<string>();
        quest.Prereqs.QuestsNotCompleted ??= new List<string>();
        quest.OnAccept ??= new List<Dictionary<string, object?>>();
        quest.Rewards ??= new QuestReward();
        quest.Rewards.Items ??= new List<string>();
        quest.Rewards.Do ??= new List<Dictionary<string, object?>>();
        quest.Stages ??= new List<QuestStage>();
        foreach (var stage in quest.Stages)
        {
            stage.Objectives ??= new List<QuestObjective>();
            foreach (var objective in stage.Objectives)
            {
                objective.Do ??= new List<Dictionary<string, object?>>();
                objective.Target ??= "";
            }
        }

        if (_quests.Get(id) is { } earlier && earlier.SourceFile != file)
        {
            problem($"quest '{id}' is already defined in {earlier.SourceFile}");
            return null;
        }

        string Full(string value) => RuleIds.Qualify(value, pack.Namespace);
        string? FullOrNull(string? value) => string.IsNullOrEmpty(value) ? value : Full(value);

        quest.Id = id;
        quest.Giver = FullOrNull(quest.Giver);
        quest.Choice = FullOrNull(quest.Choice);
        if (quest.Offer != null)
        {
            quest.Offer.Enter = FullOrNull(quest.Offer.Enter);
            quest.Offer.Item = FullOrNull(quest.Offer.Item);
        }
        quest.Prereqs.QuestsCompleted = quest.Prereqs.QuestsCompleted.Select(Full).ToList();
        quest.Prereqs.QuestsNotCompleted = quest.Prereqs.QuestsNotCompleted.Select(Full).ToList();
        foreach (var objective in quest.Stages.SelectMany(stage => stage.Objectives))
        {
            objective.Target = string.IsNullOrEmpty(objective.Target) ? objective.Target : Full(objective.Target);
            objective.Npc = FullOrNull(objective.Npc);
            objective.Room = FullOrNull(objective.Room);
            objective.Item = FullOrNull(objective.Item);
            objective.On = FullOrNull(objective.On);
            objective.From = FullOrNull(objective.From);
        }

        quest.PackDirectory = pack.Directory;
        quest.PackName = pack.Name;
        quest.PackNamespace = pack.Namespace;
        quest.Lenient = pack.Lenient;
        quest.SourceFile = file;
        _quests.Register(quest);
        return quest;
    }

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (!parts.Contains(current.Message))
            {
                parts.Add(current.Message);
            }
        }
        return string.Join(" ", parts);
    }
}
