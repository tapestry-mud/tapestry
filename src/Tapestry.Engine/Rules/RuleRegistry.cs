namespace Tapestry.Engine.Rules;

/// <summary>A yes/no question about a player. The argument is the YAML value beside the check's name.</summary>
public delegate bool CheckHandler(RuleContext context, object? argument);

/// <summary>Something a check or effect argument points at, so boot can confirm it exists.</summary>
/// <param name="Kind">item, ability, class, quest, or choice.</param>
public sealed record RuleReference(string Kind, string Id);

/// <summary>Lists what an argument refers to.</summary>
public delegate IEnumerable<RuleReference> ReferenceLister(object? argument);

/// <summary>How an effect list is being run.</summary>
public enum EffectMode
{
    /// <summary>The player started this. Blockers were asked first, so every effect can apply.</summary>
    Refuse,

    /// <summary>The game started this and it cannot be refused. What will not fit must land somewhere.</summary>
    Overflow,
}

public sealed class EffectDefinition
{
    public required Action<RuleContext, object?, EffectMode> Apply { get; init; }

    /// <summary>
    /// Returns a line for the player when this effect cannot apply right now, or null when it can.
    /// Only asked for player-started transitions. It is handed the argument of every use of
    /// this effect in the list about to run, so two grants are judged together.
    /// </summary>
    public Func<RuleContext, IReadOnlyList<object?>, string?>? Blocker { get; init; }
}

/// <summary>
/// The shared vocabulary of checks and effects. Quests are the first user; nothing here knows about quests.
/// </summary>
public sealed class RuleRegistry
{
    private sealed record CheckEntry(CheckHandler Handler, Func<object?, string?>? Validate, ReferenceLister? References);
    private sealed record EffectEntry(EffectDefinition Definition, Func<object?, string?>? Validate, ReferenceLister? References);

    private readonly Dictionary<string, CheckEntry> _checks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EffectEntry> _effects = new(StringComparer.Ordinal);

    /// <param name="validate">Boot-time shape check of the YAML argument. Returns what is wrong, or null.</param>
    /// <param name="references">What the argument points at, for the boot-time existence check.</param>
    public void RegisterCheck(string name, CheckHandler handler, Func<object?, string?>? validate = null, bool replace = false, ReferenceLister? references = null)
    {
        if (!replace && _checks.ContainsKey(name))
        {
            throw new InvalidOperationException($"Check '{name}' is already registered.");
        }
        _checks[name] = new CheckEntry(handler, validate, references);
    }

    public void RegisterEffect(string name, EffectDefinition definition, Func<object?, string?>? validate = null, bool replace = false, ReferenceLister? references = null)
    {
        if (!replace && _effects.ContainsKey(name))
        {
            throw new InvalidOperationException($"Effect '{name}' is already registered.");
        }
        _effects[name] = new EffectEntry(definition, validate, references);
    }

    public bool HasCheck(string name) => _checks.ContainsKey(name);

    public bool HasEffect(string name) => _effects.ContainsKey(name);

    public IReadOnlyCollection<string> CheckNames => _checks.Keys;

    public IReadOnlyCollection<string> EffectNames => _effects.Keys;

    internal CheckHandler? GetCheck(string name) => _checks.GetValueOrDefault(name)?.Handler;

    internal EffectDefinition? GetEffect(string name) => _effects.GetValueOrDefault(name)?.Definition;

    internal string? ValidateCheck(string name, object? argument) => _checks.GetValueOrDefault(name)?.Validate?.Invoke(argument);

    internal string? ValidateEffect(string name, object? argument) => _effects.GetValueOrDefault(name)?.Validate?.Invoke(argument);

    internal IEnumerable<RuleReference> CheckReferences(string name, object? argument) =>
        _checks.GetValueOrDefault(name)?.References?.Invoke(argument) ?? [];

    internal IEnumerable<RuleReference> EffectReferences(string name, object? argument) =>
        _effects.GetValueOrDefault(name)?.References?.Invoke(argument) ?? [];
}
