namespace Tapestry.Engine.Quests;

public class QuestStage
{
    public string Id { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Hint { get; set; }

    /// <summary>Sent to the player when this stage begins.</summary>
    public object? Tell { get; set; }

    public List<QuestObjective> Objectives { get; set; } = new();
}
