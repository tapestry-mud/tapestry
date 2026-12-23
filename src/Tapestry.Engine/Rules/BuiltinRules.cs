using Tapestry.Engine.Progression;

namespace Tapestry.Engine.Rules;

/// <summary>
/// The checks and effects every pack gets. Each reads real state: class, level,
/// abilities, inventory. None of them keeps a flag of its own.
/// </summary>
public static class BuiltinRules
{
    public const string PackTooHeavy = "You are carrying too much for that. Make some room first.";

    public static void Register(RuleRegistry registry, RuleServices services)
    {
        RegisterChecks(registry, services);
        RegisterEffects(registry, services);
    }

    private static void RegisterChecks(RuleRegistry registry, RuleServices services)
    {
        registry.RegisterCheck("class",
            (ctx, arg) => RuleArgs.Strings(arg).Contains(PlayerClass(ctx.Player)),
            arg => NeedsStrings("class", arg), references: Refs("class"));

        registry.RegisterCheck("class_not",
            (ctx, arg) => !RuleArgs.Strings(arg).Contains(PlayerClass(ctx.Player)),
            arg => NeedsStrings("class_not", arg), references: Refs("class"));

        registry.RegisterCheck("level",
            (ctx, arg) =>
            {
                var wanted = LevelArgument(arg, services.Config);
                return wanted != null && wanted.All(pair => LevelOn(ctx.Player, pair.Key) >= pair.Value);
            },
            arg => LevelArgument(arg, services.Config) == null
                ? "level needs a number or a map of track to number, such as { combat: 5 }"
                : null,
            references: arg => Tracks(arg, services.Config));

        registry.RegisterCheck("has_ability",
            (ctx, arg) => RuleArgs.Strings(arg).All(id => services.Proficiency.GetProficiency(ctx.Player.Id, id) != null),
            arg => NeedsStrings("has_ability", arg), references: Refs("ability"));

        registry.RegisterCheck("lacks_ability",
            (ctx, arg) => RuleArgs.Strings(arg).All(id => services.Proficiency.GetProficiency(ctx.Player.Id, id) == null),
            arg => NeedsStrings("lacks_ability", arg), references: Refs("ability"));

        registry.RegisterCheck("has_item",
            (ctx, arg) => RuleArgs.Strings(arg).All(id => Holds(ctx.Player, ctx.Ref(id))),
            arg => NeedsStrings("has_item", arg), references: Refs("item"));

        registry.RegisterCheck("lacks_item",
            (ctx, arg) => RuleArgs.Strings(arg).All(id => !Holds(ctx.Player, ctx.Ref(id))),
            arg => NeedsStrings("lacks_item", arg), references: Refs("item"));
    }

    private static void RegisterEffects(RuleRegistry registry, RuleServices services)
    {
        registry.RegisterEffect("give_item", new EffectDefinition
        {
            Blocker = (ctx, args) =>
            {
                var all = args.SelectMany(RuleArgs.Strings).Select(ctx.Ref).ToList();
                return services.Items.WouldFitAll(ctx.Player, all) ? null : PackTooHeavy;
            },
            Apply = (ctx, arg, mode) =>
            {
                foreach (var id in RuleArgs.Strings(arg))
                {
                    var outcome = services.Items.Grant(ctx.Player, ctx.Ref(id), floorIfFull: mode == EffectMode.Overflow, out var itemName);
                    if (outcome == GrantOutcome.Floor)
                    {
                        services.Messenger.Tell(ctx.Player.Id, $"You cannot carry {itemName}. It lands at your feet.\r\n");
                    }
                }
            },
        }, arg => NeedsStrings("give_item", arg), references: Refs("item"));

        registry.RegisterEffect("xp", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                var grants = LevelArgument(arg, services.Config);
                if (grants == null)
                {
                    return;
                }
                foreach (var (track, amount) in grants)
                {
                    if (amount > 0)
                    {
                        services.Progression.GrantExperience(ctx.Player.Id, amount, track, "quest");
                    }
                }
            },
        }, arg => LevelArgument(arg, services.Config) == null
            ? "xp needs a number or a map of track to number, such as { combat: 105 }"
            : null,
            references: arg => Tracks(arg, services.Config));

        registry.RegisterEffect("gold", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                var amount = RuleArgs.Int(arg) ?? 0;
                if (amount > 0)
                {
                    services.Currency.AddGold(ctx.Player, amount, "quest_reward");
                }
            },
        }, arg => RuleArgs.Int(arg) == null ? "gold needs a number" : null);

        registry.RegisterEffect("learn", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                foreach (var lesson in LearnArgument(arg) ?? [])
                {
                    Teach(services, ctx.Player.Id, lesson);
                }
            },
        }, arg => LearnArgument(arg) == null
            ? "learn needs an ability, a list of abilities, or a map of ability to proficiency"
            : null,
            references: arg => (LearnArgument(arg) ?? []).Select(lesson => new RuleReference("ability", lesson.AbilityId)));

        registry.RegisterEffect("class", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                var classId = RuleArgs.Str(arg);
                if (!string.IsNullOrEmpty(classId))
                {
                    services.Classes.SetClass(ctx.Player, classId);
                }
            },
        }, arg => string.IsNullOrEmpty(RuleArgs.Str(arg)) ? "class needs a class id" : null, references: Refs("class"));

        registry.RegisterEffect("race", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                var raceId = RuleArgs.Str(arg);
                if (!string.IsNullOrEmpty(raceId))
                {
                    ctx.Player.SetProperty("race", raceId);
                }
            },
        }, arg => string.IsNullOrEmpty(RuleArgs.Str(arg)) ? "race needs a race id" : null);

        registry.RegisterEffect("tell", new EffectDefinition
        {
            Apply = (ctx, arg, _) =>
            {
                var text = TellText(arg);
                if (text != null)
                {
                    services.Messenger.Tell(ctx.Player.Id, text);
                }
            },
        }, arg => TellText(arg) == null ? "tell needs text or a list of lines" : null);
    }

    /// <summary>One or more lines, ended the way telnet wants them.</summary>
    public static string? TellText(object? argument)
    {
        var lines = RuleArgs.Strings(argument);
        if (lines.Count == 0)
        {
            return null;
        }
        var text = string.Join("\r\n", lines).Replace("\r\n", "\n").Replace("\n", "\r\n");
        return text.EndsWith("\r\n", StringComparison.Ordinal) ? text : text + "\r\n";
    }

    public sealed record Lesson(string AbilityId, int Proficiency, int? Cap);

    /// <summary>
    /// "kick", [kick, bash], { kick: 65 }, or { kick: { proficiency: 65, cap: 100 } }.
    /// </summary>
    public static IReadOnlyList<Lesson>? LearnArgument(object? argument)
    {
        var map = RuleArgs.Map(argument);
        if (map == null)
        {
            var names = RuleArgs.Strings(argument);
            return names.Count == 0 ? null : names.Select(name => new Lesson(name, 1, null)).ToList();
        }

        var lessons = new List<Lesson>();
        foreach (var (abilityId, value) in map)
        {
            var detail = RuleArgs.Map(value);
            if (detail == null)
            {
                var proficiency = RuleArgs.Int(value);
                if (proficiency == null)
                {
                    return null;
                }
                lessons.Add(new Lesson(abilityId, proficiency.Value, null));
                continue;
            }

            var stated = detail.TryGetValue("proficiency", out var raw) ? RuleArgs.Int(raw) : 1;
            if (stated == null)
            {
                return null;
            }
            var cap = detail.TryGetValue("cap", out var rawCap) ? RuleArgs.Int(rawCap) : null;
            lessons.Add(new Lesson(abilityId, stated.Value, cap));
        }
        return lessons.Count == 0 ? null : lessons;
    }

    private static void Teach(RuleServices services, Guid playerId, Lesson lesson)
    {
        var known = services.Proficiency.GetProficiency(playerId, lesson.AbilityId);
        if (known == null)
        {
            services.Proficiency.Learn(playerId, lesson.AbilityId, lesson.Proficiency);
        }
        else if (known.Value < lesson.Proficiency)
        {
            // Never lower what the player already earned through use.
            services.Proficiency.SetProficiency(playerId, lesson.AbilityId, lesson.Proficiency);
        }

        if (lesson.Cap != null)
        {
            services.Proficiency.SetCap(playerId, lesson.AbilityId, lesson.Cap.Value);
        }
    }

    private static IReadOnlyDictionary<string, int>? LevelArgument(object? argument, RuleConfig config)
    {
        var bare = RuleArgs.Int(argument);
        if (bare != null)
        {
            return new Dictionary<string, int> { [config.DefaultTrack] = bare.Value };
        }
        return RuleArgs.IntMap(argument);
    }

    /// <summary>A player with no recorded level on a track is level 1, as everywhere else in the engine.</summary>
    public static int LevelOn(Entity player, string track)
    {
        var levels = player.GetProperty<Dictionary<string, int>>(ProgressionProperties.Level);
        var level = levels != null && levels.TryGetValue(track, out var value) ? value : 0;
        return level < 1 ? 1 : level;
    }

    private static string PlayerClass(Entity player)
    {
        return player.GetProperty<string>(CommonProperties.Class) ?? "";
    }

    private static bool Holds(Entity player, string templateId)
    {
        bool Matches(Entity item) => item.GetProperty<string>(CommonProperties.TemplateId) == templateId;
        return player.Contents.Any(Matches) || player.Equipment.Values.Any(Matches);
    }

    // A bare number lands on the default track, so that track is what it points at.
    private static IEnumerable<RuleReference> Tracks(object? argument, RuleConfig config)
    {
        return (LevelArgument(argument, config)?.Keys ?? []).Select(track => new RuleReference("track", track));
    }

    private static ReferenceLister Refs(string kind)
    {
        return argument => RuleArgs.Strings(argument).Select(id => new RuleReference(kind, id));
    }

    private static string? NeedsStrings(string name, object? argument)
    {
        return RuleArgs.Strings(argument).Count == 0 ? $"{name} needs an id or a list of ids" : null;
    }
}
