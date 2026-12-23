using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Combat;

namespace Tapestry.Engine.Tests.Combat;

public class EncounterRulesTests
{
    private static Entity Mob(string? encounter = null, string? window = "any-window")
    {
        var mob = new Entity(EntityTypes.Npc, "a dummy");
        if (encounter != null) { mob.SetProperty(EncounterRules.Property, encounter); }
        if (window != null) { mob.SetProperty("swell_window", window); }
        return mob;
    }

    [Fact]
    public void AnOrdinaryMob_GetsTheDefaults()
    {
        EncounterRules.For(Mob()).Should().Be(EncounterRules.Normal);
        EncounterRules.For(null).Should().Be(EncounterRules.Normal);
    }

    [Fact]
    public void ADrill_IsHarmless_OneBeat_AndOneAtATime()
    {
        var rules = EncounterRules.For(Mob("drill"));

        rules.Lethal.Should().BeFalse();
        rules.AutoAttacks.Should().BeFalse();
        rules.ObeysSafeRooms.Should().BeFalse();
        rules.Continuous.Should().BeFalse();
        rules.TargetableByAbilities.Should().BeFalse();
        rules.OneAtATime.Should().BeTrue();
    }

    [Fact]
    public void ADrillWithNoWindow_IsAnOrdinaryFight()
    {
        EncounterRules.For(Mob("drill", window: null)).Should().Be(EncounterRules.Normal);
    }

    [Fact]
    public void AnUnknownPreset_IsAnOrdinaryFight()
    {
        EncounterRules.For(Mob("duel")).Should().Be(EncounterRules.Normal);
    }

    [Fact]
    public void APlayer_NeverCarriesEncounterRules()
    {
        var player = new Entity(EntityTypes.Player, "Alice");
        player.SetProperty(EncounterRules.Property, "drill");
        player.SetProperty("swell_window", "any-window");

        EncounterRules.For(player).Should().Be(EncounterRules.Normal);
    }
}
