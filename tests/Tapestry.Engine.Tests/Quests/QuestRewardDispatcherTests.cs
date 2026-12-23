using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Rules;
using Tapestry.Engine.Tests.Rules;

namespace Tapestry.Engine.Tests.Quests;

public class QuestRewardDispatcherTests
{
    private readonly RuleFakes _fakes = new();
    private readonly Entity _player = new("player", "TestPlayer");

    private void Dispatch(QuestReward? reward, string? pack = null)
    {
        new QuestRewardDispatcher(_fakes.BuildEngine()).Dispatch(_player, reward, pack);
    }

    [Fact]
    public void Dispatch_GrantsXp_WhenRewardHasXp()
    {
        Dispatch(new QuestReward { Xp = 250 });

        _fakes.Progression.Grants.Should().ContainSingle()
            .Which.Should().Be((_player.Id, 250, "main", "quest"));
    }

    [Fact]
    public void Dispatch_GrantsXpOnNamedTracks_WhenXpIsAMap()
    {
        Dispatch(new QuestReward { Xp = new Dictionary<object, object> { ["combat"] = "105" } });

        _fakes.Progression.Grants.Should().ContainSingle()
            .Which.Should().Be((_player.Id, 105, "combat", "quest"));
    }

    [Fact]
    public void Dispatch_SkipsXpGrant_WhenXpIsZero()
    {
        Dispatch(new QuestReward { Xp = 0 });

        _fakes.Progression.Grants.Should().BeEmpty();
    }

    [Fact]
    public void Dispatch_AddsGold_WhenRewardHasGold()
    {
        Dispatch(new QuestReward { Gold = 50 });

        _fakes.Currency.Adds.Should().ContainSingle().Which.Should().Be((_player.Id, 50, "quest_reward"));
    }

    [Fact]
    public void Dispatch_SkipsGold_WhenGoldIsZero()
    {
        Dispatch(new QuestReward { Gold = 0 });

        _fakes.Currency.Adds.Should().BeEmpty();
    }

    [Fact]
    public void Dispatch_TeachesEachAbility()
    {
        Dispatch(new QuestReward { Abilities = new List<object> { "dodge", "parry" } });

        _fakes.Proficiency.Known[(_player.Id, "dodge")].Should().Be(1);
        _fakes.Proficiency.Known[(_player.Id, "parry")].Should().Be(1);
    }

    [Fact]
    public void Dispatch_TeachesAtTheStatedProficiency_WhenAbilitiesIsAMap()
    {
        Dispatch(new QuestReward { Abilities = new Dictionary<object, object> { ["kick"] = "65" } });

        _fakes.Proficiency.Known[(_player.Id, "kick")].Should().Be(65);
    }

    [Fact]
    public void Dispatch_SetsClass_WhenClassUnlockPresent()
    {
        Dispatch(new QuestReward { ClassUnlock = "fighter" });

        _player.GetProperty<string>("class").Should().Be("fighter");
    }

    [Fact]
    public void Dispatch_SkipsClassProperty_WhenClassUnlockNull()
    {
        Dispatch(new QuestReward());

        _player.GetProperty<string>("class").Should().BeNull();
    }

    [Fact]
    public void Dispatch_SetsRaceProperty_WhenRaceUnlockPresent()
    {
        Dispatch(new QuestReward { RaceUnlock = "elf" });

        _player.GetProperty<string>("race").Should().Be("elf");
    }

    [Fact]
    public void Dispatch_GivesEachItem()
    {
        Dispatch(new QuestReward { Items = ["lf:quest-sword"] });

        _fakes.Items.Grants.Should().ContainSingle()
            .Which.Should().Be((_player.Id, "lf:quest-sword", GrantOutcome.Carried));
    }

    [Fact]
    public void Dispatch_DropsAnItemThatWillNotFit_AtThePlayersFeet()
    {
        _fakes.Items.TooHeavy.Add("lf:anvil");

        Dispatch(new QuestReward { Items = ["lf:anvil"], Gold = 5 });

        _fakes.Items.Grants.Should().ContainSingle().Which.Outcome.Should().Be(GrantOutcome.Floor);
        _fakes.Currency.Adds.Should().ContainSingle("a completion is never refused");
    }

    [Fact]
    public void Dispatch_ResolvesBareItemIdsAgainstThePack()
    {
        Dispatch(new QuestReward { Items = ["sword"] }, "village");

        _fakes.Items.Grants.Should().ContainSingle().Which.TemplateId.Should().Be("village:sword");
    }

    [Fact]
    public void Dispatch_SendsStoryText_BeforeAnythingIsGranted()
    {
        _fakes.Items.TooHeavy.Add("lf:anvil");

        Dispatch(new QuestReward { Tell = "The last nail bends.", Items = ["lf:anvil"] });

        _fakes.Messenger.Sent.Select(s => s.Text).Should().HaveCount(2)
            .And.HaveElementAt(0, "The last nail bends.\r\n");
    }

    [Fact]
    public void Dispatch_NullRewards_DoesNothing()
    {
        var act = () => Dispatch(null);

        act.Should().NotThrow();
    }
}
