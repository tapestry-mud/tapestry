using YamlDotNet.Serialization;

namespace Tapestry.Engine.Quests;

public class QuestDefinition
{
    /// <summary>Always "quest" here. Choice and line files use the same folder with other kinds.</summary>
    public string Kind { get; set; } = "quest";

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "side";
    public string? Giver { get; set; }
    public bool Repeatable { get; set; }
    public bool Abandonable { get; set; } = true;
    public QuestPrereqs Prereqs { get; set; } = new();
    public List<QuestStage> Stages { get; set; } = new();
    public QuestReward Rewards { get; set; } = new();

    public bool Secret { get; set; }

    public string? Script { get; set; }

    /// <summary>How a player comes by this quest without script: a word to the giver, or a room.</summary>
    public QuestOffer? Offer { get; set; }

    /// <summary>Effects run once when the quest is accepted, before its first stage begins.</summary>
    [YamlMember(Alias = "on_accept")]
    public List<Dictionary<string, object?>> OnAccept { get; set; } = new();

    /// <summary>Id of the choice this quest is one option of. Taking one option closes the others.</summary>
    public string? Choice { get; set; }

    [YamlIgnore]
    public string? PackDirectory { get; set; }

    /// <summary>Namespace of the owning pack. Bare ids in this quest's checks and effects resolve against it.</summary>
    [YamlIgnore]
    public string? PackNamespace { get; set; }

    /// <summary>Manifest name of the owning pack, for boot errors.</summary>
    [YamlIgnore]
    public string? PackName { get; set; }

    /// <summary>True when the owning pack asked for validation: lenient.</summary>
    [YamlIgnore]
    public bool Lenient { get; set; }

    /// <summary>File the quest was loaded from, for boot errors.</summary>
    [YamlIgnore]
    public string? SourceFile { get; set; }
}

public class QuestOffer
{
    /// <summary>An action typed in the giver's room, without speaking it aloud.</summary>
    public string? Verb { get; set; }

    /// <summary>Instead of verb: an existing command that offers the quest when it succeeds on the giver or the item.</summary>
    public string? Command { get; set; }

    /// <summary>The item the verb or command is done to. Without it, the giver.</summary>
    public string? Item { get; set; }

    /// <summary>For verb: "free" (default), "battle" or "calm".</summary>
    public string? Pace { get; set; }

    /// <summary>For verb and command: "active" (default) or "never".</summary>
    public string? Hint { get; set; }

    /// <summary>The exact phrase the player says in the giver's room. It must be the whole sentence.</summary>
    public string? Say { get; set; }

    /// <summary>
    /// Beside or instead of say: words or short phrases that offer the quest when any one of
    /// them is heard as whole words anywhere in what the player says in the giver's room.
    /// </summary>
    public List<string>? Keywords { get; set; }

    /// <summary>Room that offers the quest on entry.</summary>
    public string? Enter { get; set; }

    /// <summary>Sent when the quest is accepted through this offer, ahead of the quest banner.</summary>
    public object? Tell { get; set; }

    /// <summary>Sent when the player says the word again after finishing the quest.</summary>
    public object? After { get; set; }
}
