using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>
/// Who a kill counts for. The pack that owns combat says who took part. The engine credits
/// them, and falls back to the killer alone when nobody says.
/// </summary>
public class QuestKillCreditTests
{
    private const string Wolf = "village:wolf";

    private readonly QuestBench _bench = new();
    private readonly Entity _friend = new("player", "Bryn");
    private readonly Entity _wolf = new("npc", "a wolf");

    public QuestKillCreditTests()
    {
        _bench.World.TrackEntity(_friend);
        _wolf.SetProperty(CommonProperties.TemplateId, Wolf);
        _bench.World.TrackEntity(_wolf);
        new QuestObjectiveWatcher(_bench.Service, _bench.States, _bench.Bus, _bench.World).Start();
    }

    private Entity Player => _bench.Player;

    private void Hunt(string? credit = null, int count = 3)
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:hunt",
            Name = "Hunt",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "wolves", Type = "kill", Target = Wolf, Count = count, Credit = credit })],
        });
    }

    private void Take(Entity who) => _bench.Service.AcceptQuest(who, "village:hunt");

    private int Wolves(Entity who) =>
        _bench.States.Get(who.Id)?.Active.FirstOrDefault(q => q.QuestId == "village:hunt")?.Objectives.Single().Current ?? 0;

    /// <summary>The engine's own announcement, as CombatManager publishes it after the pack has had its say.</summary>
    private void Announce(Entity killer)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "mob.killed",
            SourceEntityId = killer.Id,
            TargetEntityId = _wolf.Id,
            Data = { ["templateId"] = Wolf },
        });
    }

    [Fact]
    public void ASharedKill_CountsOnceForEveryoneWhoTookPart()
    {
        Hunt();
        Take(Player);
        Take(_friend);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [Player.Id, _friend.Id, _friend.Id]);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(1, "a name listed twice is still one kill");
    }

    [Fact]
    public void APersonalKill_CountsForTheKillerAlone()
    {
        Hunt(credit: "personal");
        Take(Player);
        Take(_friend);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [Player.Id, _friend.Id]);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(0);
    }

    [Fact]
    public void TheKiller_IsCredited_EvenIfThePackLeftThemOffTheList()
    {
        Hunt();
        Take(Player);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [_friend.Id]);

        Wolves(Player).Should().Be(1);
    }

    [Fact]
    public void AKillThePackCredited_IsNotCountedAgain_WhenTheEngineAnnouncesIt()
    {
        Hunt();
        Take(Player);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [Player.Id]);
        Announce(Player);

        Wolves(Player).Should().Be(1);
    }

    [Fact]
    public void WithNoWordFromAPack_TheKillerAloneIsCredited()
    {
        Hunt();
        Take(Player);
        Take(_friend);

        Announce(Player);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(0);
    }

    [Fact]
    public void AQuestTakenAfterTheKillWasCredited_CannotClaimThatKill()
    {
        // The kill pays experience, the experience can open a quest, and the engine announces
        // the kill after that. The quest that just opened must not count the kill that opened it.
        Hunt();

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [Player.Id]);
        Take(Player);
        Announce(Player);

        Wolves(Player).Should().Be(0);
    }

    [Fact]
    public void TheNextWolf_CountsAgain()
    {
        Hunt();
        Take(Player);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [Player.Id]);
        Announce(Player);
        var second = new Entity("npc", "a wolf");
        _bench.World.TrackEntity(second);
        _bench.Service.CreditKill(second.Id, Wolf, Player.Id, [Player.Id]);

        Wolves(Player).Should().Be(2);
    }

    [Fact]
    public void AMobOnTheList_GetsNoCredit()
    {
        Hunt();
        var pet = new Entity("npc", "a hound");
        _bench.World.TrackEntity(pet);

        _bench.Service.CreditKill(_wolf.Id, Wolf, Player.Id, [pet.Id]);

        _bench.States.Get(pet.Id).Should().BeNull();
    }
}
