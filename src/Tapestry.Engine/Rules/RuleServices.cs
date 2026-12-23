using Tapestry.Engine.Quests;

namespace Tapestry.Engine.Rules;

/// <summary>Sends a line of text to one player.</summary>
public interface IRuleMessenger
{
    void Tell(Guid entityId, string text);
}

/// <summary>Assigns a class the same way the pack-facing class API does.</summary>
public interface IClassAssigner
{
    bool Exists(string classId);

    bool SetClass(Entity player, string classId);
}

public enum GrantOutcome
{
    Carried,
    Floor,
    Failed,
}

/// <summary>Creates an item from a template and puts it with a player.</summary>
public interface IItemGranter
{
    bool Exists(string templateId);

    bool WouldFit(Entity holder, string templateId);

    /// <summary>True when every one of these items can be carried at the same time.</summary>
    bool WouldFitAll(Entity holder, IReadOnlyList<string> templateIds);

    /// <summary>
    /// Gives the item. When it will not fit and <paramref name="floorIfFull"/> is set it lands in the
    /// holder's room; otherwise nothing is created and the outcome is Failed.
    /// </summary>
    GrantOutcome Grant(Entity holder, string templateId, bool floorIfFull, out string itemName);
}

/// <summary>Settings the built-in vocabulary reads.</summary>
public sealed class RuleConfig
{
    /// <summary>Progression track used when YAML gives a bare number instead of naming a track.</summary>
    public string DefaultTrack { get; set; } = "main";
}

/// <summary>Everything the built-in checks and effects need from the rest of the engine.</summary>
public sealed class RuleServices
{
    public required IQuestProgressionService Progression { get; init; }
    public required IQuestCurrencyService Currency { get; init; }
    public required IQuestProficiencyService Proficiency { get; init; }
    public required IItemGranter Items { get; init; }
    public required IClassAssigner Classes { get; init; }
    public required IRuleMessenger Messenger { get; init; }
    public required RuleConfig Config { get; init; }
}
