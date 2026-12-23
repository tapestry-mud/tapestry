namespace Tapestry.Engine.Quests;

/// <summary>
/// A pick-one group. Quests join by naming it in their choice field. Every option
/// stays open on its own prereqs until one is accepted, which closes the rest.
/// </summary>
public class QuestChoice
{
    public string Id { get; set; } = "";

    /// <summary>Only "one" is supported. Kept as a field so the count can grow later.</summary>
    public string Pick { get; set; } = "one";

    /// <summary>What an option's giver says once a different option has been taken.</summary>
    public object? Taken { get; set; }

    public string? PackNamespace { get; set; }

    /// <summary>Manifest name of the owning pack, for boot errors.</summary>
    public string? PackName { get; set; }

    /// <summary>True when the owning pack asked for validation: lenient.</summary>
    public bool Lenient { get; set; }

    public string? SourceFile { get; set; }
}

public class QuestChoiceRegistry
{
    private readonly Dictionary<string, QuestChoice> _choices = new(StringComparer.Ordinal);

    public void Register(QuestChoice choice)
    {
        _choices[choice.Id] = choice;
    }

    public QuestChoice? Get(string choiceId) => _choices.GetValueOrDefault(choiceId);

    public IReadOnlyCollection<QuestChoice> All() => _choices.Values;
}
