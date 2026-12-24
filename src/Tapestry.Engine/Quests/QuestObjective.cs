using YamlDotNet.Serialization;

namespace Tapestry.Engine.Quests;

public sealed class ActFeedback
{
    public string? Before { get; set; }
    public string? Blocked { get; set; }
    public string? After { get; set; }
}

public class QuestObjective
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Npc { get; set; }
    public int Count { get; set; } = 1;
    public string Description { get; set; } = "";

    public const string CreditShared = "shared";
    public const string CreditPersonal = "personal";

    /// <summary>
    /// kill: who the kill counts for. "shared" (the default) counts for everyone who took part.
    /// "personal" counts only for the one who struck the killing blow.
    /// </summary>
    public string? Credit { get; set; }

    [YamlIgnore]
    public bool IsPersonal => string.Equals(Credit, CreditPersonal, StringComparison.Ordinal);

    /// <summary>
    /// loot: the mob the item must be looted from. Any mob when absent. A loot is the first
    /// time a player takes an item out of the corpse of the mob that was carrying it.
    /// </summary>
    public string? From { get; set; }

    /// <summary>respond: the exact phrase the player says to <see cref="Npc"/>. It must be the whole sentence.</summary>
    public string? Say { get; set; }

    /// <summary>
    /// respond, beside or instead of say: words or short phrases that count when any one of
    /// them is heard as whole words anywhere in what the player says to <see cref="Npc"/>.
    /// </summary>
    public List<string>? Keywords { get; set; }

    /// <summary>act: the command the player types in <see cref="Room"/>, such as "rub stone".</summary>
    public string? Verb { get; set; }

    public ActFeedback? Feedback { get; set; }

    /// <summary>act: the room the verb works in. An act is attached to one room, NPC or item.</summary>
    public string? Room { get; set; }

    /// <summary>
    /// act: the item the verb works on, in the room or in the pack. With a one-word verb the
    /// player's noun is matched against the item's own keywords. (An act on an NPC uses npc.)
    /// </summary>
    public string? Item { get; set; }

    /// <summary>
    /// act, instead of verb: an existing command that counts when it succeeds on this act's
    /// room, NPC or item. The command must report success.
    /// </summary>
    public string? Command { get; set; }

    /// <summary>act: "free" (default), "battle" (held while a swell is open) or "calm" (not in a fight).</summary>
    public string? Pace { get; set; }

    /// <summary>act: "active" (default, listed while it would do something) or "never" (a puzzle, never listed).</summary>
    public string? Hint { get; set; }

    /// <summary>use: the ability that must be used.</summary>
    public string? Ability { get; set; }

    /// <summary>use: template the ability must be used on. Any target when absent.</summary>
    public string? On { get; set; }

    /// <summary>check: the block that must pass. respond and act: a gate on the trigger.</summary>
    public Dictionary<string, object?>? If { get; set; }

    /// <summary>respond and act: effects run when the trigger fires.</summary>
    public List<Dictionary<string, object?>> Do { get; set; } = new();
}
