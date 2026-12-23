namespace Tapestry.Engine.Quests;

/// <summary>
/// An ordered run of chapter quests. The first is offered on arrival, each next one
/// when the chapter before it completes.
/// </summary>
public class QuestLine
{
    public string Id { get; set; } = "";

    public List<string> Chapters { get; set; } = new();

    public string? PackNamespace { get; set; }

    /// <summary>Manifest name of the owning pack, for boot errors.</summary>
    public string? PackName { get; set; }

    /// <summary>True when the owning pack asked for validation: lenient.</summary>
    public bool Lenient { get; set; }

    public string? SourceFile { get; set; }
}

public class QuestLineRegistry
{
    private readonly Dictionary<string, QuestLine> _lines = new(StringComparer.Ordinal);

    public void Register(QuestLine line)
    {
        _lines[line.Id] = line;
    }

    public QuestLine? Get(string lineId) => _lines.GetValueOrDefault(lineId);

    public IReadOnlyCollection<QuestLine> All() => _lines.Values;

    public bool IsChapter(string questId) => _lines.Values.Any(line => line.Chapters.Contains(questId));
}
