namespace Tapestry.Engine.Combat;

/// <summary>
/// How a fight with one mob behaves. A normal mob gets the defaults. A mob names a
/// preset in its <c>encounter</c> property to change them, and every part of combat
/// asks these rules instead of looking for a special tag.
/// </summary>
/// <param name="Lethal">Outcomes can hurt. When false, nothing in the encounter changes HP, kills, or pays XP.</param>
/// <param name="AutoAttacks">Either side swings on its own between beats.</param>
/// <param name="ObeysSafeRooms">A safe room prevents the encounter from starting.</param>
/// <param name="Continuous">Beats keep coming until someone falls or flees. When false, it is over after one.</param>
/// <param name="TargetableByAbilities">Offensive abilities can be aimed at the mob.</param>
/// <param name="OneAtATime">Only a player not already fighting can start it, and only while the mob is free.</param>
public sealed record EncounterRules(
    bool Lethal = true,
    bool AutoAttacks = true,
    bool ObeysSafeRooms = true,
    bool Continuous = true,
    bool TargetableByAbilities = true,
    bool OneAtATime = false)
{
    public const string Property = "encounter";

    public const string DrillPreset = "drill";

    public static readonly EncounterRules Normal = new();

    /// <summary>
    /// A drill: one real telegraph and window against a harmless partner. It works in a
    /// safe room, takes one player at a time, and ends after a single beat either way.
    /// </summary>
    public static readonly EncounterRules Drill = new(
        Lethal: false,
        AutoAttacks: false,
        ObeysSafeRooms: false,
        Continuous: false,
        TargetableByAbilities: false,
        OneAtATime: true);

    private static readonly Dictionary<string, EncounterRules> Presets = new(StringComparer.Ordinal)
    {
        [DrillPreset] = Drill,
    };

    public static bool IsPreset(string name) => Presets.ContainsKey(name);

    public static IReadOnlyCollection<string> PresetNames => Presets.Keys;

    /// <summary>The rules a preset name stands for. No name, or an unknown one, is a normal fight.</summary>
    public static EncounterRules ForPreset(string? name)
    {
        return !string.IsNullOrEmpty(name) && Presets.TryGetValue(name, out var rules) ? rules : Normal;
    }

    public static EncounterRules For(Entity? mob)
    {
        if (mob == null || mob.Type != EntityTypes.Npc)
        {
            return Normal;
        }

        var preset = mob.GetProperty<string>(Property);
        if (string.IsNullOrEmpty(preset) || !Presets.TryGetValue(preset, out var rules))
        {
            return Normal;
        }

        // A one-beat encounter is driven by the swell clock. Without a window to open
        // there is no beat, so the mob falls back to an ordinary fight.
        if (!rules.Continuous && string.IsNullOrEmpty(mob.GetProperty<string>("swell_window")))
        {
            return Normal;
        }
        return rules;
    }
}
