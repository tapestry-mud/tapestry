namespace Tapestry.Engine.Interactions;

/// <summary>What an interaction is attached to.</summary>
public enum InteractionPlace
{
    Room,
    Npc,
    Item,
}

/// <summary>When an interaction may run.</summary>
public enum InteractionPace
{
    /// <summary>Any time. The default.</summary>
    Free,

    /// <summary>Held while a swell is open for the player, exactly like a battle-pace command.</summary>
    Battle,

    /// <summary>Not while the player is fighting at all.</summary>
    Calm,
}

/// <summary>
/// Whether an interaction would do something for a player right now, and if not, what it has
/// to say about that.
/// </summary>
public readonly record struct InteractionCheck(bool Applies, string? Explain, bool Repeat = false, bool Recovery = false)
{
    /// <summary>It would run.</summary>
    public static readonly InteractionCheck Live = new(true, null);

    /// <summary>
    /// It would run, but only to do again something already done. Anything fresh goes first,
    /// and it is not listed.
    /// </summary>
    public static readonly InteractionCheck Again = new(true, null, true);

    /// <summary>
    /// It was done before, and doing it again would give back something the player has lost.
    /// Anything never done still goes first, but this one is listed, so the way back is not a secret.
    /// </summary>
    public static readonly InteractionCheck Recover = new(true, null, true, true);

    /// <summary>Worth telling the player about: it would run, and not only to repeat itself.</summary>
    public bool Useful => Applies && (!Repeat || Recovery);

    /// <summary>It would not, and has nothing to say.</summary>
    public static readonly InteractionCheck None = new(false, null);

    /// <summary>It would not, and this is why. Empty text is the same as <see cref="None"/>.</summary>
    public static InteractionCheck Say(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? None : new InteractionCheck(false, text);
    }
}

/// <summary>
/// Something a player can do in one place: in a room, to an NPC, or to an item. It is typed
/// like a command but is not one. It exists only where it is attached, so any number of packs
/// can use the same word.
/// </summary>
public sealed class Interaction
{
    /// <summary>Unique within its owner. Shown in the registry view and in boot messages.</summary>
    public string Name { get; init; } = "";

    /// <summary>The pack that declared it.</summary>
    public required string Owner { get; init; }

    public string SourceFile { get; init; } = "";

    /// <summary>From a pack that boots with warnings where a strict pack would stop.</summary>
    public bool Lenient { get; init; }

    /// <summary>What declared it: "quest" or "script". A quest checks its own places at boot.</summary>
    public string Source { get; init; } = "";

    /// <summary>
    /// What the player types. A whole phrase ("pick apples") is matched word for word. A verb
    /// alone ("rub") on an NPC or an item takes its noun from that thing's keywords.
    /// </summary>
    public string? Verb { get; init; }

    /// <summary>
    /// Instead of a verb: an existing command that counts when it succeeds here. The command
    /// runs on its own terms first. This only watches it.
    /// </summary>
    public string? Command { get; init; }

    public required InteractionPlace Place { get; init; }

    /// <summary>A room id, or the template id of the NPC or item.</summary>
    public required string PlaceId { get; init; }

    public InteractionPace Pace { get; init; } = InteractionPace.Free;

    /// <summary>Never listed for discovery, on any channel. It still works.</summary>
    public bool Hidden { get; init; }

    /// <summary>Breaks a tie between interactions on the same kind of place. Higher goes first.</summary>
    public int Priority { get; init; }

    /// <summary>The quest this belongs to, when a quest declared it. Listed with it, so a client can mark it.</summary>
    public string? QuestId { get; init; }

    /// <summary>That quest's name as the player reads it.</summary>
    public string? QuestName { get; init; }

    /// <summary>What it is to that quest: "offer" or "objective". Listed as "recovery" while it is one.</summary>
    public string? QuestRole { get; init; }

    /// <summary>The player, and the thing in reach when the place is an NPC or an item.</summary>
    public required Func<Entity, Entity?, InteractionCheck> Check { get; init; }

    public required Action<Entity, Entity?> Run { get; init; }

    /// <summary>The verb as comparable words. Empty for a watched command.</summary>
    internal string[] Words { get; set; } = [];

    /// <summary>Registration order, the last tie-break.</summary>
    internal int Order { get; set; }

    /// <summary>True when the noun comes from the thing's keywords, not from the phrase.</summary>
    internal bool NounFromTarget => Words.Length == 1 && Place != InteractionPlace.Room;
}

/// <summary>One interaction in reach that the typed words fit.</summary>
public sealed record InteractionMatch(Interaction Interaction, Entity? Target, bool ExactVerb, int Reach);

/// <summary>
/// One line of "what can I do here". The quest fields are set only for something a quest
/// declared: which quest, its name, and "offer", "objective" or "recovery".
/// </summary>
public sealed record InteractionListing(
    string Command,
    string? On,
    string Kind,
    string? QuestId = null,
    string? QuestRole = null,
    string? QuestName = null)
{
    public const string RoleOffer = "offer";
    public const string RoleObjective = "objective";
    public const string RoleRecovery = "recovery";
}
