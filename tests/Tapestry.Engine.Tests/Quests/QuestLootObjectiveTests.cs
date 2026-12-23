using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Economy;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Quests;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>
/// A loot objective is proof that the player took the thing off the body themselves. It runs
/// on the real inventory code, because the point is what the player cannot do to cheat it.
/// </summary>
public class QuestLootObjectiveTests
{
    private const string Wolf = "village:wolf";
    private const string Fox = "village:fox";
    private const string Pelt = "village:pelt";

    private readonly QuestBench _bench = new();
    private readonly Room _room = new("village:windbreak", "Windbreak", "Grass.");
    private readonly Entity _friend = new("player", "Bryn");
    private readonly SpawnManager _spawner;
    private readonly InventoryManager _inventory;

    public QuestLootObjectiveTests()
    {
        _bench.World.AddRoom(_room);
        _room.AddEntity(Player);
        _room.AddEntity(_friend);
        _bench.World.TrackEntity(_friend);
        var items = new ItemRegistry();
        items.Register(new ItemTemplate { Id = Pelt, Name = "a pelt", Type = "item", Properties = { [CommonProperties.TemplateId] = Pelt } });
        _spawner = new SpawnManager(_bench.World, _bench.Bus, new LootTableResolver(), items);
        foreach (var id in new[] { Wolf, Fox })
        {
            _spawner.RegisterTemplate(new MobTemplate
            {
                Id = id,
                Name = id,
                Type = "npc",
                Stats = new MobTemplateStats { MaxHp = 10 },
                LootTable = "pelts",
            });
        }
        _spawner.RegisterLootTable(new LootTable { Id = "pelts", Guaranteed = [new LootGuaranteed { Item = Pelt }] });
        _inventory = new InventoryManager(_bench.Bus, _bench.World, new CurrencyService(_bench.World, _bench.Bus));
        new QuestObjectiveWatcher(_bench.Service, _bench.States, _bench.Bus, _bench.World).Start();
    }

    private Entity Player => _bench.Player;

    private void Proof(string? from = Wolf, int count = 2)
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:proof",
            Name = "Proof",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "pelts", Type = "loot", Target = Pelt, From = from, Count = count })],
        });
        _bench.Service.AcceptQuest(Player, "village:proof");
        _bench.Service.AcceptQuest(_friend, "village:proof");
    }

    private int Pelts(Entity who) =>
        _bench.States.Get(who.Id)?.Active.FirstOrDefault(q => q.QuestId == "village:proof")?.Objectives.Single().Current ?? 0;

    /// <summary>A dead mob: its corpse on the ground with its pelt inside.</summary>
    private (Entity Corpse, Entity Pelt) Corpse(string mob = Wolf)
    {
        var animal = _spawner.SpawnMob(mob, _room.Id)!;
        var pelt = animal.Contents.Single();
        var corpse = new Entity("container", "a corpse");
        _room.AddEntity(corpse);
        _bench.World.TrackEntity(corpse);
        _inventory.Give(animal, corpse, pelt, silent: true);
        return (corpse, pelt);
    }

    private void PutBack(Entity holder, Entity corpse, Entity pelt)
    {
        _inventory.PutInContainer(holder, pelt, corpse).Success.Should().BeTrue();
        corpse.Contents.Should().Contain(pelt);
    }

    [Fact]
    public void TakingItOffTheBody_Counts()
    {
        Proof();
        var (corpse, pelt) = Corpse();

        _inventory.TakeFrom(corpse, Player, pelt);

        Pelts(Player).Should().Be(1);
        Pelts(_friend).Should().Be(0);
    }

    [Fact]
    public void PuttingItBack_AndTakingItAgain_CountsNothingMore_ForAnyone()
    {
        Proof();
        var (corpse, pelt) = Corpse();
        _inventory.TakeFrom(corpse, Player, pelt);

        PutBack(Player, corpse, pelt);
        _inventory.TakeFrom(corpse, Player, pelt);
        PutBack(Player, corpse, pelt);
        _inventory.TakeFrom(corpse, _friend, pelt);

        Pelts(Player).Should().Be(1);
        Pelts(_friend).Should().Be(0);
    }

    [Fact]
    public void TradingAndDropping_CountNothing_AndTheLooterKeepsTheirCredit()
    {
        Proof();
        var (corpse, pelt) = Corpse();
        _inventory.TakeFrom(corpse, Player, pelt);

        _inventory.Give(Player, _friend, pelt).Should().BeTrue("items stay tradable");
        _inventory.Drop(_friend, pelt).Should().BeTrue();
        _inventory.PickUp(_friend, pelt).Should().BeTrue();

        Pelts(_friend).Should().Be(0);
        Pelts(Player).Should().Be(1, "credit is for the taking, not for still holding it");
    }

    [Fact]
    public void ASecondBody_CountsAgain()
    {
        Proof();
        var (first, firstPelt) = Corpse();
        var (second, secondPelt) = Corpse();

        _inventory.TakeFrom(first, Player, firstPelt);
        _inventory.TakeFrom(second, Player, secondPelt);

        _bench.Service.IsCompleted(Player.Id, "village:proof").Should().BeTrue();
    }

    [Fact]
    public void From_NarrowsItToOneKindOfMob()
    {
        Proof(from: Wolf);
        var (corpse, pelt) = Corpse(Fox);

        _inventory.TakeFrom(corpse, Player, pelt);

        Pelts(Player).Should().Be(0, "a fox pelt is not proof of a wolf");
    }

    [Fact]
    public void WithoutFrom_AnyBodyCounts()
    {
        Proof(from: null);
        var (corpse, pelt) = Corpse(Fox);

        _inventory.TakeFrom(corpse, Player, pelt);

        Pelts(Player).Should().Be(1);
    }

    [Fact]
    public void FindingItOnTheGround_IsNotLoot()
    {
        Proof();
        var (corpse, pelt) = Corpse();
        corpse.RemoveFromContents(pelt);
        _room.AddEntity(pelt);

        _inventory.PickUp(Player, pelt).Should().BeTrue();

        Pelts(Player).Should().Be(0);
    }

    [Fact]
    public void TheTakeThatOpensALootStage_DoesNotAlsoCountForIt()
    {
        // Stage one is holding a pelt, stage two is looting one. One pelt off one body
        // finishes stage one. It must not be counted again for the stage it just opened.
        _bench.Add(new QuestDefinition
        {
            Id = "village:two-step",
            Name = "Two Step",
            Stages =
            [
                QuestBench.Stage("hold", new QuestObjective { Id = "held", Type = "collect", Target = Pelt }),
                QuestBench.Stage("prove", new QuestObjective { Id = "looted", Type = "loot", Target = Pelt }),
            ],
        });
        _bench.Service.AcceptQuest(Player, "village:two-step");
        var (corpse, pelt) = Corpse();

        _inventory.TakeFrom(corpse, Player, pelt);

        var active = _bench.States.Get(Player.Id)!.Active.Single(q => q.QuestId == "village:two-step");
        active.StageIndex.Should().Be(1, "holding the pelt finished the first stage");
        active.Objectives.Single().Current.Should().Be(0);
    }
}
