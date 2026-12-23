using YamlDotNet.Serialization;

namespace Tapestry.Engine.Quests;

public class QuestPrereqs
{
    /// <summary>Level on the configured default track. Prefer <see cref="Level"/>, which names the track.</summary>
    [YamlMember(Alias = "min_level")]
    public int MinLevel { get; set; }

    /// <summary>Track name to minimum level, such as { combat: 5 }.</summary>
    public Dictionary<string, int> Level { get; set; } = new();

    [YamlMember(Alias = "class")]
    public string? Class { get; set; }

    [YamlMember(Alias = "quests_completed")]
    public List<string> QuestsCompleted { get; set; } = new();

    [YamlMember(Alias = "quests_not_completed")]
    public List<string> QuestsNotCompleted { get; set; } = new();

    /// <summary>Any further checks, in the shared vocabulary.</summary>
    public Dictionary<string, object?>? If { get; set; }

    /// <summary>What the giver says when the player asks before meeting these.</summary>
    public object? Refuse { get; set; }
}
