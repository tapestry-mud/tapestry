using Tapestry.Engine.Rules;
using YamlDotNet.Serialization;

namespace Tapestry.Engine.Quests;

public class QuestReward
{
    /// <summary>A number, granted on the default track, or a map of track to amount.</summary>
    public object? Xp { get; set; }

    public int Gold { get; set; }
    public List<string> Items { get; set; } = new();

    /// <summary>A list of ability ids, learned at proficiency 1, or a map of ability to proficiency.</summary>
    public object? Abilities { get; set; }

    [YamlMember(Alias = "class_unlock")]
    public string? ClassUnlock { get; set; }

    /// <summary>Same as class_unlock. Reads better beside on_accept.</summary>
    public string? Class { get; set; }

    [YamlMember(Alias = "race_unlock")]
    public string? RaceUnlock { get; set; }

    /// <summary>Further effects in the shared vocabulary, run after the typed rewards.</summary>
    public List<Dictionary<string, object?>> Do { get; set; } = new();

    /// <summary>Story text sent before anything is granted.</summary>
    public object? Tell { get; set; }

    /// <summary>Total experience across tracks, for the quest.completed event.</summary>
    public int TotalXp()
    {
        var bare = RuleArgs.Int(Xp);
        if (bare != null)
        {
            return bare.Value;
        }
        return RuleArgs.IntMap(Xp)?.Values.Sum() ?? 0;
    }

    public IReadOnlyList<string> AbilityIds()
    {
        var map = RuleArgs.Map(Abilities);
        return map != null ? map.Keys.ToList() : RuleArgs.Strings(Abilities);
    }

    /// <summary>
    /// The rewards as one effect list: story text, xp, gold, abilities, class, race, items, then extras.
    /// </summary>
    public List<Dictionary<string, object?>> ToEffects()
    {
        var effects = new List<Dictionary<string, object?>>();

        void Add(string name, object? argument)
        {
            effects.Add(new Dictionary<string, object?> { [name] = argument });
        }

        if (Tell != null)
        {
            Add("tell", Tell);
        }
        if (Xp != null)
        {
            // Even a malformed amount goes through, so the boot check can name it.
            Add("xp", Xp);
        }
        if (Gold > 0)
        {
            Add("gold", Gold);
        }
        if (AbilityIds().Count > 0)
        {
            Add("learn", Abilities);
        }

        var classId = !string.IsNullOrEmpty(Class) ? Class : ClassUnlock;
        if (!string.IsNullOrEmpty(classId))
        {
            Add("class", classId);
        }
        if (!string.IsNullOrEmpty(RaceUnlock))
        {
            Add("race", RaceUnlock);
        }
        if (Items.Count > 0)
        {
            Add("give_item", Items);
        }

        effects.AddRange(Do);
        return effects;
    }
}
