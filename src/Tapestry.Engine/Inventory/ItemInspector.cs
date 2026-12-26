using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Items;
using Tapestry.Engine.Stats;

namespace Tapestry.Engine.Inventory;

/// <summary>What a weapon rolls, before anything its wielder adds.</summary>
/// <param name="Type">The authored damage type, or null when the item names none.</param>
public sealed record WeaponDamage(string Dice, int Minimum, int Maximum, double Average, string? Type);

/// <summary>One stat as two items change it. Difference is first minus second.</summary>
public sealed record StatDifference(StatType Stat, int First, int Second)
{
    public int Difference => First - Second;
}

/// <summary>Two items side by side. The numbers only; which is better is the player's call.</summary>
/// <param name="AverageDifference">First average minus second, or null unless both are weapons.</param>
public sealed record ItemComparison(
    WeaponDamage? FirstDamage,
    WeaponDamage? SecondDamage,
    double? AverageDifference,
    IReadOnlyList<StatDifference> Stats);

/// <summary>
/// What identifying an item reveals beyond looking at it. Every member is null or empty
/// when the item has nothing of that kind.
/// </summary>
/// <param name="EffectData">What the effect is authored to do, such as heal_hp 25: each value as written, in name order.</param>
public sealed record ItemIdentification(
    int? Charges,
    int? MaxCharges,
    string? ConsumeMethod,
    string? EffectId,
    int? EffectDuration,
    int? HitBonus,
    int? AttackSpeed,
    IReadOnlyList<KeyValuePair<string, int>> Armor,
    IReadOnlyList<KeyValuePair<string, string>> EffectData,
    IReadOnlyList<string> Notes)
{
    public bool HasAnything =>
        Charges != null || MaxCharges != null || ConsumeMethod != null || EffectId != null
        || EffectDuration != null || HitBonus != null || AttackSpeed != null
        || Armor.Count > 0 || EffectData.Count > 0 || Notes.Count > 0;
}

/// <summary>
/// Reads an item the way a player inspects it. One place for the numbers, so EXAMINE,
/// COMPARE and identify cannot disagree with each other or with combat.
/// </summary>
public static class ItemInspector
{
    /// <summary>
    /// The item's own damage dice, read through the getters combat uses. Null for
    /// anything that carries no dice, or dice combat cannot roll.
    /// </summary>
    public static WeaponDamage? Damage(Entity item)
    {
        if (string.IsNullOrEmpty(item.GetProperty<string>(CombatProperties.DamageDice)))
        {
            return null;
        }

        var notation = HitResolver.GetWeaponDamageDice(item);
        if (!DiceRoller.TryParse(notation, out var dice))
        {
            return null;
        }

        var hasType = !string.IsNullOrEmpty(item.GetProperty<string>(CombatProperties.DamageType));
        return new WeaponDamage(
            notation.Trim(),
            dice.Minimum,
            dice.Maximum,
            dice.Average,
            hasType ? HitResolver.GetWeaponDamageType(item) : null);
    }

    public static ItemComparison Compare(Entity first, Entity second)
    {
        var firstDamage = Damage(first);
        var secondDamage = Damage(second);
        double? averageDifference = null;
        if (firstDamage != null && secondDamage != null)
        {
            averageDifference = firstDamage.Average - secondDamage.Average;
        }

        var firstStats = StatTotals(first);
        var secondStats = StatTotals(second);
        var stats = firstStats.Keys.Union(secondStats.Keys)
            .OrderBy(stat => stat)
            .Select(stat => new StatDifference(
                stat,
                firstStats.GetValueOrDefault(stat),
                secondStats.GetValueOrDefault(stat)))
            .ToList();

        return new ItemComparison(firstDamage, secondDamage, averageDifference, stats);
    }

    /// <summary>
    /// What the holder wears in the slot this item goes in, in slot order, leaving out
    /// the item itself. Two rings give two answers.
    /// </summary>
    public static IReadOnlyList<Entity> WornInSlotOf(Entity holder, Entity item)
    {
        var slot = item.GetProperty<string>(InventoryProperties.Slot);
        if (string.IsNullOrEmpty(slot))
        {
            return Array.Empty<Entity>();
        }

        return holder.Equipment
            .Where(worn => worn.Value.Id != item.Id
                && worn.Value.GetProperty<string>(InventoryProperties.Slot) == slot)
            .OrderBy(worn => worn.Key, StringComparer.Ordinal)
            .Select(worn => worn.Value)
            .ToList();
    }

    public static ItemIdentification Identify(Entity item)
    {
        var armor = item.GetProperty<Dictionary<string, int>>(CombatProperties.ArmorClass);
        var notes = item.GetProperty<List<string>>(ItemProperties.Identify);

        return new ItemIdentification(
            Number(item, ConsumableProperties.Charges),
            Number(item, ConsumableProperties.MaxCharges),
            Text(item, ConsumableProperties.ConsumeMethod),
            Text(item, ConsumableProperties.EffectId),
            Number(item, ConsumableProperties.EffectDuration),
            Number(item, CombatProperties.HitBonus),
            Number(item, CombatProperties.AttackSpeed),
            armor == null
                ? Array.Empty<KeyValuePair<string, int>>()
                : armor.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList(),
            EffectNumbers(item),
            notes == null
                ? Array.Empty<string>()
                : notes.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim()).ToList());
    }

    private static Dictionary<StatType, int> StatTotals(Entity item)
    {
        var totals = new Dictionary<StatType, int>();
        var modifiers = item.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers);
        if (modifiers == null)
        {
            return totals;
        }

        foreach (var modifier in modifiers)
        {
            totals[modifier.Stat] = totals.GetValueOrDefault(modifier.Stat) + modifier.Value;
        }

        return totals;
    }

    // What the item's effect is authored to do: `effect_data`, each value as written, in
    // name order. This reads the map the way ConsumableService reads it to publish
    // item.consumed, so identify never states an amount that using the item would not
    // hand to a script. Only plain values are reported: a number, a word, true or false. A
    // nested list or map has no one-line form and is left out.
    private static IReadOnlyList<KeyValuePair<string, string>> EffectNumbers(Entity item)
    {
        var data = item.GetProperty<Dictionary<string, object>>(ConsumableProperties.EffectData);
        if (data == null)
        {
            return Array.Empty<KeyValuePair<string, string>>();
        }

        var entries = new List<KeyValuePair<string, string>>();
        foreach (var (key, raw) in data)
        {
            var value = raw switch
            {
                string text => text.Trim(),
                bool flag => flag ? "true" : "false",
                IFormattable number when raw.GetType().IsPrimitive || raw is decimal =>
                    number.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrEmpty(value))
            {
                continue;
            }

            entries.Add(new KeyValuePair<string, string>(key, value));
        }

        return entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList();
    }

    private static int? Number(Entity item, string key)
    {
        if (!item.HasProperty(key))
        {
            return null;
        }

        return item.GetProperty<int>(key);
    }

    private static string? Text(Entity item, string key)
    {
        var value = item.GetProperty<string>(key);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
