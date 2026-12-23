// src/Tapestry.Engine/Combat/HitResolver.cs
namespace Tapestry.Engine.Combat;

public record HitResult(bool IsHit, bool IsCritical, bool IsFumble, int NaturalRoll, int TotalRoll, int TargetAC);

public static class HitResolver
{
    public const string UnarmedDamageDice = "1d2+0";
    public const string UnarmedDamageType = "bash";
    private const int BaseAC = 10;

    public static string GetAttackName(Entity attacker, Entity? weapon)
    {
        var label = (weapon ?? attacker).GetProperty<string>(CombatProperties.CombatName);
        if (!string.IsNullOrWhiteSpace(label)) { return label; }
        if (weapon == null) { return "punch"; }

        var name = weapon.Name;
        var space = name.IndexOf(' ');
        if (space > 0 && name[..space] is "a" or "an" or "the")
        {
            return name[(space + 1)..];
        }
        return name;
    }

    public static string GetWeaponDamageType(Entity? weapon)
    {
        if (weapon == null)
        {
            return UnarmedDamageType;
        }

        var damageType = weapon.GetProperty<string>(CombatProperties.DamageType);
        return string.IsNullOrEmpty(damageType) ? UnarmedDamageType : damageType;
    }

    public static int CalculateHitRoll(Entity attacker, Entity? weapon)
    {
        var dexMod = attacker.Stats.Dexterity - 10;
        var hitBonus = 0;

        if (weapon != null)
        {
            var bonus = weapon.GetProperty<object>(CombatProperties.HitBonus);
            if (bonus != null)
            {
                hitBonus = Convert.ToInt32(bonus);
            }
        }

        return dexMod + hitBonus;
    }

    public static int CalculateArmorClass(Entity defender, string damageType)
    {
        var dexMod = defender.Stats.Dexterity - 10;

        // Innate/natural armor: the defender's own `ac` map (mobs author this directly).
        var innateAC = 0;
        var acMap = defender.GetProperty<Dictionary<string, int>>(CombatProperties.ArmorClass);
        if (acMap != null && acMap.TryGetValue(damageType, out var innateValue))
        {
            innateAC = innateValue;
        }

        // Worn armor: sum each equipped item's `ac[damageType]`. Stateless — reflects
        // current Equipment, so unequipping removes the contribution for free.
        var equippedAC = 0;
        foreach (var item in defender.Equipment.Values)
        {
            var itemAc = item.GetProperty<Dictionary<string, int>>(CombatProperties.ArmorClass);
            if (itemAc != null && itemAc.TryGetValue(damageType, out var itemValue))
            {
                equippedAC += itemValue;
            }
        }

        return BaseAC + innateAC + equippedAC + dexMod;
    }

    public static HitResult ResolveHit(Entity attacker, Entity defender, Entity? weapon, Random? random = null)
    {
        var damageType = GetWeaponDamageType(weapon);
        var naturalRoll = DiceRoller.RollD20(random);

        if (naturalRoll == 1)
        {
            var ac = CalculateArmorClass(defender, damageType);
            return new HitResult(false, false, true, naturalRoll, naturalRoll + CalculateHitRoll(attacker, weapon), ac);
        }

        if (naturalRoll == 20)
        {
            var ac = CalculateArmorClass(defender, damageType);
            return new HitResult(true, true, false, naturalRoll, naturalRoll + CalculateHitRoll(attacker, weapon), ac);
        }

        var hitroll = CalculateHitRoll(attacker, weapon);
        var totalRoll = naturalRoll + hitroll;
        var targetAC = CalculateArmorClass(defender, damageType);

        return new HitResult(totalRoll >= targetAC, false, false, naturalRoll, totalRoll, targetAC);
    }

    public static int CalculateDamage(Entity attacker, string damageDice, Random? random = null)
    {
        var baseDamage = DiceRoller.Roll(damageDice, random);
        var strMod = attacker.Stats.Strength - 10;
        var scaling = 1.0 + (strMod * 0.05);
        var scaledDamage = (int)(baseDamage * scaling);

        return Math.Max(1, scaledDamage);
    }

    public static string GetWeaponDamageDice(Entity? weapon, Entity? attacker = null)
    {
        if (weapon != null)
        {
            var dice = weapon.GetProperty<string>(CombatProperties.DamageDice);
            if (!string.IsNullOrEmpty(dice)) { return dice; }
        }

        // No weapon (or weapon carries no dice): fall back to the attacker's intrinsic
        // damage_dice (mobs/NPCs may carry it; it is registered for Npc). An unarmed
        // entity with no damage_dice (e.g. a weaponless player) still gets UnarmedDamageDice.
        if (attacker != null)
        {
            var natural = attacker.GetProperty<string>(CombatProperties.DamageDice);
            if (!string.IsNullOrEmpty(natural)) { return natural; }
        }

        return UnarmedDamageDice;
    }

    public static Entity? GetWieldedWeapon(Entity entity)
    {
        return entity.GetEquipment("wield");
    }
}
