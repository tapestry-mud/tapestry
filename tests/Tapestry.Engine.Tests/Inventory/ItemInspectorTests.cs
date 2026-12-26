using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Stats;

namespace Tapestry.Engine.Tests.Inventory;

public class ItemInspectorTests
{
    private static Entity Item(string name, string? dice = null, string? type = null, string? slot = null)
    {
        var item = new Entity(EntityTypes.Item, name);
        if (dice != null) { item.SetProperty(CombatProperties.DamageDice, dice); }
        if (type != null) { item.SetProperty(CombatProperties.DamageType, type); }
        if (slot != null) { item.SetProperty(InventoryProperties.Slot, slot); }
        return item;
    }

    private static void Modifiers(Entity item, params (StatType stat, int value)[] modifiers)
    {
        item.SetProperty(InventoryProperties.Modifiers,
            modifiers.Select(m => new StatModifier("item", m.stat, m.value)).ToList());
    }

    // --- dice ---

    [Theory]
    [InlineData("2d4+1", 2, 4, 1, 3, 9, 6.0)]
    [InlineData("1d6", 1, 6, 0, 1, 6, 3.5)]
    [InlineData("3d8+10", 3, 8, 10, 13, 34, 23.5)]
    [InlineData("2D6-1", 2, 6, -1, 1, 11, 6.0)]
    [InlineData(" 1d2+0 ", 1, 2, 0, 1, 2, 1.5)]
    public void Dice_ParseToTheirRange(string notation, int count, int sides, int modifier,
        int minimum, int maximum, double average)
    {
        DiceRoller.TryParse(notation, out var dice).Should().BeTrue();

        dice.Count.Should().Be(count);
        dice.Sides.Should().Be(sides);
        dice.Modifier.Should().Be(modifier);
        dice.Minimum.Should().Be(minimum);
        dice.Maximum.Should().Be(maximum);
        dice.Average.Should().Be(average);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sharp")]
    [InlineData("d6")]
    [InlineData("2d")]
    [InlineData("2d6+")]
    public void Dice_ThatCombatCannotRoll_DoNotParse(string notation)
    {
        DiceRoller.TryParse(notation, out _).Should().BeFalse();
    }

    [Fact]
    public void Dice_RollStaysInsideTheParsedRange()
    {
        DiceRoller.TryParse("2d4+1", out var dice).Should().BeTrue();
        var random = new Random(7);

        for (var i = 0; i < 200; i++)
        {
            DiceRoller.Roll("2d4+1", random).Should().BeInRange(dice.Minimum, dice.Maximum);
        }
    }

    // --- damage ---

    [Fact]
    public void Damage_OfAWeapon_IsItsDiceRangeAverageAndType()
    {
        var damage = ItemInspector.Damage(Item("a sword", "2d4+1", "slash"));

        damage.Should().NotBeNull();
        damage!.Dice.Should().Be("2d4+1");
        damage.Minimum.Should().Be(3);
        damage.Maximum.Should().Be(9);
        damage.Average.Should().Be(6.0);
        damage.Type.Should().Be("slash");
    }

    [Fact]
    public void Damage_WithNoAuthoredType_HasNoType()
    {
        var damage = ItemInspector.Damage(Item("a knife", "1d4"));

        damage.Should().NotBeNull();
        damage!.Type.Should().BeNull();
    }

    [Fact]
    public void Damage_OfSomethingThatIsNotAWeapon_IsNothing()
    {
        ItemInspector.Damage(Item("a hat")).Should().BeNull();
        ItemInspector.Damage(Item("a typed hat", type: "slash")).Should().BeNull();
    }

    [Fact]
    public void Damage_WithDiceCombatCannotRoll_IsNothing()
    {
        ItemInspector.Damage(Item("a broken sword", "lots")).Should().BeNull();
    }

    [Fact]
    public void Damage_ReadsTheDiceCombatReads()
    {
        var sword = Item("a sword", "3d6+2", "slash");

        ItemInspector.Damage(sword)!.Dice.Should().Be(HitResolver.GetWeaponDamageDice(sword));
        ItemInspector.Damage(sword)!.Type.Should().Be(HitResolver.GetWeaponDamageType(sword));
    }

    // --- compare ---

    [Fact]
    public void Compare_TwoWeapons_GivesEachDamageAndTheAverageDifference()
    {
        var comparison = ItemInspector.Compare(Item("a sword", "2d6", "slash"), Item("a knife", "2d4+1", "pierce"));

        comparison.FirstDamage!.Average.Should().Be(7.0);
        comparison.SecondDamage!.Average.Should().Be(6.0);
        comparison.AverageDifference.Should().Be(1.0);
    }

    [Fact]
    public void Compare_WhenOnlyOneIsAWeapon_HasNoAverageDifference()
    {
        var comparison = ItemInspector.Compare(Item("a sword", "2d6"), Item("a hat"));

        comparison.FirstDamage.Should().NotBeNull();
        comparison.SecondDamage.Should().BeNull();
        comparison.AverageDifference.Should().BeNull();
    }

    [Fact]
    public void Compare_ListsEveryStatEitherItemChanges_InStatOrder()
    {
        var first = Item("a ring");
        Modifiers(first, (StatType.Luck, 3), (StatType.Strength, 1));
        var second = Item("a band");
        Modifiers(second, (StatType.Luck, 1), (StatType.MaxHp, 10));

        var comparison = ItemInspector.Compare(first, second);

        comparison.Stats.Select(s => (s.Stat, s.First, s.Second, s.Difference)).Should().Equal(
            (StatType.Strength, 1, 0, 1),
            (StatType.Luck, 3, 1, 2),
            (StatType.MaxHp, 0, 10, -10));
    }

    [Fact]
    public void Compare_AddsUpSeveralModifiersOfOneStat()
    {
        var first = Item("a ring");
        Modifiers(first, (StatType.Luck, 3), (StatType.Luck, 2));

        var comparison = ItemInspector.Compare(first, Item("a band"));

        comparison.Stats.Should().ContainSingle();
        comparison.Stats[0].First.Should().Be(5);
        comparison.Stats[0].Second.Should().Be(0);
    }

    [Fact]
    public void Compare_WithNoModifiersOnEither_HasNoStatRows()
    {
        ItemInspector.Compare(Item("a rock"), Item("a stick")).Stats.Should().BeEmpty();
    }

    // --- worn in the same slot ---

    [Fact]
    public void WornInSlotOf_FindsEveryWornItemThatSharesTheSlot()
    {
        var holder = new Entity(EntityTypes.Player, "Rand");
        var gold = Item("a gold ring", slot: "finger");
        var silver = Item("a silver ring", slot: "finger");
        var hat = Item("a hat", slot: "head");
        holder.SetEquipment("finger:1", silver);
        holder.SetEquipment("finger:0", gold);
        holder.SetEquipment("head", hat);
        var carried = Item("a copper ring", slot: "finger");
        holder.AddToContents(carried);

        ItemInspector.WornInSlotOf(holder, carried).Should().Equal(gold, silver);
    }

    [Fact]
    public void WornInSlotOf_LeavesOutTheItemItself()
    {
        var holder = new Entity(EntityTypes.Player, "Rand");
        var gold = Item("a gold ring", slot: "finger");
        var silver = Item("a silver ring", slot: "finger");
        holder.SetEquipment("finger:0", gold);
        holder.SetEquipment("finger:1", silver);

        ItemInspector.WornInSlotOf(holder, gold).Should().Equal(silver);
    }

    [Fact]
    public void WornInSlotOf_AnItemThatGoesNowhere_IsEmpty()
    {
        var holder = new Entity(EntityTypes.Player, "Rand");
        holder.SetEquipment("head", Item("a hat", slot: "head"));

        ItemInspector.WornInSlotOf(holder, Item("a rock")).Should().BeEmpty();
    }

    // --- identify ---

    [Fact]
    public void Identify_APlainItem_HasNothingToReveal()
    {
        var identified = ItemInspector.Identify(Item("a rock"));

        identified.Charges.Should().BeNull();
        identified.MaxCharges.Should().BeNull();
        identified.ConsumeMethod.Should().BeNull();
        identified.EffectId.Should().BeNull();
        identified.EffectDuration.Should().BeNull();
        identified.HitBonus.Should().BeNull();
        identified.AttackSpeed.Should().BeNull();
        identified.Armor.Should().BeEmpty();
        identified.EffectData.Should().BeEmpty();
        identified.Notes.Should().BeEmpty();
        identified.HasAnything.Should().BeFalse();
    }

    [Fact]
    public void Identify_RevealsChargesAndHowTheItemIsUsed()
    {
        var wand = Item("a wand");
        wand.SetProperty(ConsumableProperties.Charges, 3);
        wand.SetProperty(ConsumableProperties.MaxCharges, 5);
        wand.SetProperty(ConsumableProperties.ConsumeMethod, "zap");
        wand.SetProperty(ConsumableProperties.EffectId, "slow");
        wand.SetProperty(ConsumableProperties.EffectDuration, 20);

        var identified = ItemInspector.Identify(wand);

        identified.Charges.Should().Be(3);
        identified.MaxCharges.Should().Be(5);
        identified.ConsumeMethod.Should().Be("zap");
        identified.EffectId.Should().Be("slow");
        identified.EffectDuration.Should().Be(20);
        identified.HasAnything.Should().BeTrue();
    }

    [Fact]
    public void Identify_RevealsHowMuchAnEffectDoes_InNameOrder()
    {
        // The shape the content loader stores: effect_data is transient, so its values
        // stay as authored and are not typed.
        var draught = Item("a draught");
        draught.SetProperty(ConsumableProperties.EffectId, "core:instant-heal");
        draught.SetProperty(ConsumableProperties.EffectData,
            new Dictionary<string, object?> { ["heal_hp"] = 25, ["ability_id"] = "parry" });

        var identified = ItemInspector.Identify(draught);

        identified.EffectData.Should().Equal(
            new KeyValuePair<string, string>("ability_id", "parry"),
            new KeyValuePair<string, string>("heal_hp", "25"));
        identified.HasAnything.Should().BeTrue();
    }

    [Fact]
    public void Identify_ReportsOnlyPlainEffectValues()
    {
        var charm = Item("a charm");
        charm.SetProperty(ConsumableProperties.EffectData, new Dictionary<string, object?>
        {
            ["heal_resource"] = 30,
            ["half"] = 2.5,
            ["lasting"] = true,
            ["blank"] = "  ",
            ["missing"] = null,
            ["steps"] = new List<object> { 1, 2 },
            ["nested"] = new Dictionary<string, object?> { ["deep"] = 1 }
        });

        ItemInspector.Identify(charm).EffectData.Should().Equal(
            new KeyValuePair<string, string>("half", "2.5"),
            new KeyValuePair<string, string>("heal_resource", "30"),
            new KeyValuePair<string, string>("lasting", "true"));
    }

    [Fact]
    public void Identify_RevealsCombatNumbersOrdinaryInspectionLeavesOut()
    {
        var sword = Item("a sword", "2d6", "slash");
        sword.SetProperty(CombatProperties.HitBonus, 2);
        sword.SetProperty(CombatProperties.AttackSpeed, -1);

        var identified = ItemInspector.Identify(sword);

        identified.HitBonus.Should().Be(2);
        identified.AttackSpeed.Should().Be(-1);
    }

    [Fact]
    public void Identify_RevealsArmorByDamageType_InNameOrder()
    {
        var mail = Item("a mail shirt");
        mail.SetProperty(CombatProperties.ArmorClass, new Dictionary<string, int> { ["slash"] = 4, ["bash"] = 1 });

        ItemInspector.Identify(mail).Armor.Should().Equal(
            new KeyValuePair<string, int>("bash", 1),
            new KeyValuePair<string, int>("slash", 4));
    }

    [Fact]
    public void Identify_RevealsTheLinesTheAuthorWrote_InOrder()
    {
        var blade = Item("a frost blade", "2d6", "slash");
        blade.SetProperty(ItemProperties.Identify, new List<string>
        {
            "Chill: 5 in 100 hits slow the target for two rounds.",
            "Wakes only in moonlight."
        });

        var identified = ItemInspector.Identify(blade);

        identified.Notes.Should().Equal(
            "Chill: 5 in 100 hits slow the target for two rounds.",
            "Wakes only in moonlight.");
        identified.HasAnything.Should().BeTrue();
    }

    [Fact]
    public void Identify_LeavesOutBlankAuthoredLines()
    {
        var blade = Item("a blade");
        blade.SetProperty(ItemProperties.Identify, new List<string> { "  ", "Hums near water." });

        ItemInspector.Identify(blade).Notes.Should().Equal("Hums near water.");
    }
}
