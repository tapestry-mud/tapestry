using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>
/// Who a kill counts for. The pack that owns combat says who took part by publishing
/// combat.kill.credit once per player, between the engine's two announcements of the kill.
/// The engine credits them, and falls back to the killer alone when no pack speaks.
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

    /// <summary>The engine's first word on a kill, before any pack has paid for it.</summary>
    private void Struck(Entity killer, Entity? victim = null)
    {
        _bench.Bus.Publish(new GameEvent { Type = "combat.kill", SourceEntityId = killer.Id, TargetEntityId = (victim ?? _wolf).Id });
    }

    /// <summary>The pack naming one player who took part, as a script publishes it: ids as text.</summary>
    private void Credit(Entity who, Entity? victim = null)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "combat.kill.credit",
            Data = { ["playerId"] = who.Id.ToString(), ["victimId"] = (victim ?? _wolf).Id.ToString(), ["templateId"] = Wolf },
        });
    }

    /// <summary>The engine's last word on a kill, after the pack has had its say.</summary>
    private void Announce(Entity killer, Entity? victim = null)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "mob.killed",
            SourceEntityId = killer.Id,
            TargetEntityId = (victim ?? _wolf).Id,
            Data = { ["templateId"] = Wolf },
        });
    }

    [Fact]
    public void ASharedKill_CountsOnceForEveryoneWhoTookPart()
    {
        Hunt();
        Take(Player);
        Take(_friend);

        Struck(Player);
        Credit(Player);
        Credit(_friend);
        Credit(_friend);
        Announce(Player);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(1, "a player named twice is still one kill");
    }

    [Fact]
    public void APersonalKill_CountsForTheKillerAlone()
    {
        Hunt(credit: "personal");
        Take(Player);
        Take(_friend);

        Struck(Player);
        Credit(Player);
        Credit(_friend);
        Announce(Player);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(0);
    }

    [Fact]
    public void ThePacksWordIsFinal_AKillerItLeftOutGetsNothing()
    {
        // The pack may have its own reasons, such as a rule against idle farming.
        Hunt();
        Take(Player);
        Take(_friend);

        Struck(Player);
        Credit(_friend);
        Announce(Player);

        Wolves(Player).Should().Be(0);
        Wolves(_friend).Should().Be(1);
    }

    [Fact]
    public void WithNoWordFromAPack_TheKillerAloneIsCredited()
    {
        Hunt();
        Take(Player);
        Take(_friend);

        Struck(Player);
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

        Struck(Player);
        Credit(Player);
        Take(Player);
        Announce(Player);

        Wolves(Player).Should().Be(0);
    }

    [Fact]
    public void TheNextWolf_CountsAgain()
    {
        Hunt();
        Take(Player);
        var second = new Entity("npc", "a wolf");
        _bench.World.TrackEntity(second);

        Struck(Player);
        Credit(Player);
        Announce(Player);
        Struck(Player, second);
        Credit(Player, second);
        Announce(Player, second);

        Wolves(Player).Should().Be(2);
    }

    [Fact]
    public void AMobNamedByThePack_HasNoQuestsToCount()
    {
        Hunt();
        var pet = new Entity("npc", "a hound");
        _bench.World.TrackEntity(pet);

        Struck(Player);
        Credit(pet);
        Announce(Player);

        _bench.States.Get(pet.Id).Should().BeNull();
    }

    [Fact]
    public void ACreditThatNamesNothingReal_IsIgnored()
    {
        Hunt();
        Take(Player);

        _bench.Bus.Publish(new GameEvent { Type = "combat.kill.credit" });
        _bench.Bus.Publish(new GameEvent { Type = "combat.kill.credit", Data = { ["playerId"] = Player.Id.ToString(), ["victimId"] = "not-an-id", ["templateId"] = Wolf } });
        Credit(Player, new Entity("npc", "a wolf nobody is tracking"));

        Wolves(Player).Should().Be(0);
    }

    [Fact]
    public void ACreditForAMobNobodyKilled_IsIgnored_AndTheRealKillStillCounts()
    {
        // Credit only means something between the engine's two announcements of a kill.
        Hunt();
        Take(Player);

        Credit(Player);
        Wolves(Player).Should().Be(0, "the wolf is alive");

        Struck(Player);
        Credit(Player);
        Announce(Player);
        Wolves(Player).Should().Be(1);
    }

    [Fact]
    public void WhenThePackSpeaks_AndNamesNobody_NobodyIsCredited()
    {
        // A lone idle fighter at a sentry: the pack's rule leaves no one eligible. It says so
        // with a credit that carries no player, and the killer does not fall back in.
        Hunt();
        Take(Player);

        Struck(Player);
        _bench.Bus.Publish(new GameEvent
        {
            Type = "combat.kill.credit",
            Data = { ["victimId"] = _wolf.Id.ToString(), ["templateId"] = Wolf },
        });
        Announce(Player);

        Wolves(Player).Should().Be(0);
    }

    [Fact]
    public void AKillOfAMobWithNoTemplate_LeavesNothingOpen()
    {
        Hunt();
        Take(Player);

        Struck(Player);
        _bench.Bus.Publish(new GameEvent { Type = "mob.killed", SourceEntityId = Player.Id, TargetEntityId = _wolf.Id, Data = { ["templateId"] = null } });

        _bench.Service.OpenKills.Should().Be(0);
    }

    [Fact]
    public void ARealDeath_RunsInTheOrderThePackReliesOn()
    {
        // Nothing here is published by hand. CombatManager announces the kill, and a handler
        // standing where the pack's stands answers inside combat.kill, naming only the friend.
        Hunt();
        Take(Player);
        Take(_friend);
        _bench.Add(new QuestDefinition
        {
            Id = "village:duel",
            Name = "Duel",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "blow", Type = "kill", Target = Wolf, Credit = "personal" })],
        });
        _bench.Service.AcceptQuest(Player, "village:duel");
        var combat = new Tapestry.Engine.Combat.CombatManager(_bench.World, _bench.Bus, vitalsService: new VitalsService(_bench.Bus));
        _bench.Bus.Subscribe("combat.kill", evt =>
        {
            foreach (var who in new[] { Player, _friend })
            {
                _bench.Bus.Publish(new GameEvent
                {
                    Type = "combat.kill.credit",
                    Data = { ["playerId"] = who.Id.ToString(), ["victimId"] = evt.TargetEntityId.ToString(), ["templateId"] = Wolf },
                });
            }
        });

        combat.HandleEntityDeath(_wolf.Id, Player.Id);

        Wolves(Player).Should().Be(1);
        Wolves(_friend).Should().Be(1);
        _bench.Service.IsCompleted(Player.Id, "village:duel").Should().BeTrue("the engine heard who struck the blow before the pack answered");
        _bench.Service.OpenKills.Should().Be(0);
    }
}
