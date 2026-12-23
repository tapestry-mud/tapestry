using Tapestry.Engine.Registration;

namespace Tapestry.Engine.Interactions;

/// <summary>
/// Every interaction in the loaded world, indexed by where it is attached. It is not the
/// command registry and never feeds it.
/// </summary>
public sealed class InteractionRegistry
{
    private readonly Dictionary<(InteractionPlace Place, string Id), List<Interaction>> _byPlace = new();
    private readonly HashSet<string> _verbs = new(StringComparer.Ordinal);
    private readonly List<Interaction> _all = new();
    private readonly RegistrationGate? _gate;

    public InteractionRegistry(RegistrationGate? gate = null)
    {
        _gate = gate;
    }

    public IReadOnlyList<Interaction> All => _all;

    public bool IsEmpty => _all.Count == 0;

    /// <summary>
    /// Reduces typed or authored text to comparable words: trimmed, lower case, single spaces,
    /// no punctuation at the end.
    /// </summary>
    public static string[] Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        return text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public void Register(Interaction interaction)
    {
        var hasVerb = !string.IsNullOrWhiteSpace(interaction.Verb);
        var hasCommand = !string.IsNullOrWhiteSpace(interaction.Command);
        if (hasVerb == hasCommand)
        {
            throw new ArgumentException(
                $"interaction '{interaction.Name}' from '{interaction.Owner}' needs a verb or a command, and not both");
        }
        if (string.IsNullOrWhiteSpace(interaction.PlaceId))
        {
            throw new ArgumentException(
                $"interaction '{interaction.Name}' from '{interaction.Owner}' is not attached to anything");
        }

        if (hasVerb && Words(interaction.Verb).Length == 0)
        {
            throw new ArgumentException(
                $"interaction '{interaction.Name}' from '{interaction.Owner}' has a verb with no words in it");
        }

        _gate?.AssertCommitScope("interaction", interaction.Name);

        interaction.Words = Words(interaction.Verb);
        interaction.Order = _all.Count;
        _all.Add(interaction);

        var key = (interaction.Place, interaction.PlaceId);
        if (!_byPlace.TryGetValue(key, out var list))
        {
            list = new List<Interaction>();
            _byPlace[key] = list;
        }
        list.Add(interaction);

        if (interaction.Words.Length > 0)
        {
            _verbs.Add(interaction.Words[0]);
        }
    }

    public IReadOnlyList<Interaction> At(InteractionPlace place, string id)
    {
        return _byPlace.TryGetValue((place, id), out var list) ? list : [];
    }

    /// <summary>
    /// True when this exact word is the verb of some interaction, anywhere. Watched commands
    /// do not count: their word belongs to the command. Abbreviations do not count either, so
    /// a typo is still a typo.
    /// </summary>
    public bool KnowsVerb(string word)
    {
        return _verbs.Contains(word.ToLowerInvariant());
    }

    /// <summary>True when the word could be the start of some interaction's verb.</summary>
    internal bool AnyVerbStartsWith(string typed)
    {
        if (typed.Length == 0)
        {
            return false;
        }
        foreach (var verb in _verbs)
        {
            if (verb.StartsWith(typed, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
