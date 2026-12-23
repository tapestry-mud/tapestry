using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Tapestry.Engine.Rules;

/// <summary>
/// Evaluates check blocks and runs effect lists against the registered vocabulary.
/// A check block is a map: every entry must pass. An effect list runs in order.
/// </summary>
public sealed class RuleEngine
{
    private readonly RuleRegistry _registry;
    private readonly ILogger<RuleEngine> _logger;

    public RuleEngine(RuleRegistry registry, ILogger<RuleEngine>? logger = null)
    {
        _registry = registry;
        _logger = logger ?? NullLogger<RuleEngine>.Instance;
    }

    public RuleRegistry Registry => _registry;

    public bool Passes(RuleContext context, IReadOnlyDictionary<string, object?>? checks)
    {
        if (checks == null)
        {
            return true;
        }

        foreach (var (name, argument) in checks)
        {
            var handler = _registry.GetCheck(name);
            if (handler == null)
            {
                // Boot validation rejects unknown names in strict packs. A lenient pack
                // reaches here, and an unknown condition must never read as satisfied.
                _logger.LogError("Unknown check '{Check}' treated as failed", name);
                return false;
            }
            if (!handler(context, argument))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The first reason this list cannot apply right now, or null when all of it can.</summary>
    public string? Blocker(RuleContext context, IEnumerable<IReadOnlyDictionary<string, object?>>? effects)
    {
        if (effects == null)
        {
            return null;
        }

        // All or none means the whole list has to fit at once, not each step by itself.
        foreach (var uses in Flatten(effects).GroupBy(entry => entry.Name))
        {
            var reason = _registry.GetEffect(uses.Key)?.Blocker?.Invoke(context, uses.Select(entry => entry.Argument).ToList());
            if (reason != null)
            {
                return reason;
            }
        }
        return null;
    }

    public void Run(RuleContext context, IEnumerable<IReadOnlyDictionary<string, object?>>? effects, EffectMode mode)
    {
        if (effects == null)
        {
            return;
        }

        foreach (var (name, argument) in Flatten(effects))
        {
            var effect = _registry.GetEffect(name);
            if (effect == null)
            {
                _logger.LogError("Unknown effect '{Effect}' skipped", name);
                continue;
            }
            effect.Apply(context, argument, mode);
        }
    }

    /// <summary>
    /// All or none, for a transition the player started. When anything is blocked,
    /// nothing is applied and <paramref name="refusal"/> carries the line for the player.
    /// </summary>
    public bool TryRun(RuleContext context, IEnumerable<IReadOnlyDictionary<string, object?>>? effects, out string? refusal)
    {
        var list = effects?.ToList();
        refusal = Blocker(context, list);
        if (refusal != null)
        {
            return false;
        }
        Run(context, list, EffectMode.Refuse);
        return true;
    }

    public IReadOnlyList<string> ValidateChecks(IReadOnlyDictionary<string, object?>? checks)
    {
        var problems = new List<string>();
        if (checks == null)
        {
            return problems;
        }

        foreach (var (name, argument) in checks)
        {
            if (!_registry.HasCheck(name))
            {
                problems.Add($"unknown check '{name}'");
                continue;
            }
            var problem = _registry.ValidateCheck(name, argument);
            if (problem != null)
            {
                problems.Add(problem);
            }
        }
        return problems;
    }

    public IReadOnlyList<string> ValidateEffects(IEnumerable<IReadOnlyDictionary<string, object?>>? effects)
    {
        var problems = new List<string>();
        if (effects == null)
        {
            return problems;
        }

        foreach (var (name, argument) in Flatten(effects))
        {
            if (!_registry.HasEffect(name))
            {
                problems.Add($"unknown effect '{name}'");
                continue;
            }
            var problem = _registry.ValidateEffect(name, argument);
            if (problem != null)
            {
                problems.Add(problem);
            }
        }
        return problems;
    }

    /// <summary>Everything a check block points at. Ids are as written, before any pack prefix.</summary>
    public IReadOnlyList<RuleReference> CheckReferences(IReadOnlyDictionary<string, object?>? checks)
    {
        return checks == null
            ? []
            : checks.SelectMany(entry => _registry.CheckReferences(entry.Key, entry.Value)).ToList();
    }

    public IReadOnlyList<RuleReference> EffectReferences(IEnumerable<IReadOnlyDictionary<string, object?>>? effects)
    {
        return effects == null
            ? []
            : Flatten(effects).SelectMany(entry => _registry.EffectReferences(entry.Name, entry.Argument)).ToList();
    }

    // An effect list is a list of single-entry maps. A map with several entries still
    // runs, in the order the YAML wrote them.
    private static IEnumerable<(string Name, object? Argument)> Flatten(IEnumerable<IReadOnlyDictionary<string, object?>> effects)
    {
        foreach (var step in effects)
        {
            foreach (var (name, argument) in step)
            {
                yield return (name, argument);
            }
        }
    }
}
