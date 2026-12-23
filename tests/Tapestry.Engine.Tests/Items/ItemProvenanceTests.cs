using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine.Economy;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Persistence;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Items;

/// <summary>
/// Each item instance remembers where it came from and who first took it out of the world.
/// A loot is the one moment that can never be repeated: the first player to take an item
/// out of the corpse of the mob that was carrying it.
/// </summary>
public class ItemProvenanceTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private const string Wolf = "village:wolf";
    private const string Pelt = "village:pelt";
    private static readonly DateTimeOffset Noon = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly EventBus _bus = new();
    private readonly World _world = new();
    private readonly Room _room = new("village:windbreak", "Windbreak", "Grass.");
    private readonly ItemRegistry _items = new();
    private readonly SpawnManager _spawner;
    private readonly InventoryManager _inventory;
    private readonly Entity _player = new("player", "Alice");
    private readonly Entity _friend = new("player", "Bryn");
    private readonly List<GameEvent> _loots = new();

    public ItemProvenanceTests()
    {
        _world.AddRoom(_room);
        _room.AddEntity(_player);
        _room.AddEntity(_friend);
        _world.TrackEntity(_player);
        _world.TrackEntity(_friend);
        _items.Register(new ItemTemplate { Id = Pelt, Name = "a pelt", Type = "item", Properties = { [InventoryProperties.Slot] = "body" } });
        _spawner = new SpawnManager(_world, _bus, new LootTableResolver(), _items);
        _spawner.RegisterTemplate(new MobTemplate
        {
            Id = Wolf,
            Name = "a wolf",
            Type = "npc",
            Stats = new MobTemplateStats { MaxHp = 10 },
            Equipment = [Pelt],
        });
        _inventory = new InventoryManager(_bus, _world, new CurrencyService(_world, _bus), new FixedClock(Noon));
        _bus.Subscribe("entity.item.looted", evt => { _loots.Add(evt); });
    }

    private (Entity Wolf, Entity Pelt) SpawnWolf()
    {
        var wolf = _spawner.SpawnMob(Wolf, _room.Id)!;
        var pelt = wolf.Equipment.Values.Concat(wolf.Contents).Single();
        return (wolf, pelt);
    }

    /// <summary>What the death script does: a container gets everything the mob had.</summary>
    private Entity Kill(Entity wolf)
    {
        var corpse = new Entity("container", "the corpse of a wolf");
        _room.AddEntity(corpse);
        _world.TrackEntity(corpse);
        foreach (var slot in wolf.Equipment.Keys.ToList())
        {
            var worn = wolf.GetEquipment(slot)!;
            wolf.RemoveEquipment(slot);
            wolf.AddToContents(worn);
        }
        foreach (var item in wolf.Contents.ToList())
        {
            _inventory.Give(wolf, corpse, item, silent: true);
        }
        return corpse;
    }

    private (Entity Corpse, Entity Pelt) WolfCorpse()
    {
        var (wolf, pelt) = SpawnWolf();
        return (Kill(wolf), pelt);
    }

    [Fact]
    public void WhatAMobSpawnsWith_RemembersThatMob()
    {
        var (wolf, pelt) = SpawnWolf();

        var record = ItemProvenance.Read(pelt);

        record.SourceKind.Should().Be(ItemProvenance.Mob);
        record.SourceId.Should().Be(Wolf);
        record.SourceInstance.Should().Be(wolf.Id);
        record.FirstLooter.Should().BeNull();
    }

    [Fact]
    public void TheFirstPlayerToTakeIt_IsRecorded_WithTheTime()
    {
        var (corpse, pelt) = WolfCorpse();

        _inventory.TakeFrom(corpse, _player, pelt);

        var record = ItemProvenance.Read(pelt);
        record.FirstLooter.Should().Be(_player.Id);
        record.FirstLootedAt.Should().Be(Noon);
        record.SourceId.Should().Be(Wolf, "taking it does not change where it came from");
    }

    [Fact]
    public void TakingItFromItsOwnMobsCorpse_IsALoot()
    {
        var (corpse, pelt) = WolfCorpse();

        _inventory.TakeFrom(corpse, _player, pelt);

        var loot = _loots.Should().ContainSingle().Subject;
        loot.SourceEntityId.Should().Be(_player.Id);
        loot.TargetEntityId.Should().Be(pelt.Id);
        loot.Data["templateId"].Should().Be(Pelt);
        loot.Data["from"].Should().Be(Wolf);
    }

    [Fact]
    public void PuttingItBackInTheCorpse_AndTakingItAgain_IsNotASecondLoot()
    {
        var (corpse, pelt) = WolfCorpse();
        _inventory.TakeFrom(corpse, _player, pelt);

        _inventory.PutInContainer(_player, pelt, corpse).Success.Should().BeTrue();
        _inventory.TakeFrom(corpse, _player, pelt);
        _inventory.PutInContainer(_player, pelt, corpse).Success.Should().BeTrue();
        _inventory.TakeFrom(corpse, _friend, pelt);

        _loots.Should().ContainSingle();
        ItemProvenance.Read(pelt).FirstLooter.Should().Be(_player.Id);
    }

    [Fact]
    public void TradingAndDropping_KeepTheRecord_AndAreNotLoots()
    {
        var (corpse, pelt) = WolfCorpse();
        _inventory.TakeFrom(corpse, _player, pelt);
        var before = ItemProvenance.Read(pelt);

        _inventory.Give(_player, _friend, pelt).Should().BeTrue();
        _inventory.Drop(_friend, pelt).Should().BeTrue();
        _inventory.PickUp(_friend, pelt).Should().BeTrue();

        _loots.Should().ContainSingle();
        ItemProvenance.Read(pelt).Should().Be(before);
    }

    [Fact]
    public void AnItemInAnotherMobsCorpse_IsNotALoot()
    {
        var (_, pelt) = SpawnWolf();
        var (otherCorpse, otherPelt) = WolfCorpse();
        pelt.Container?.RemoveFromContents(pelt);
        otherCorpse.AddToContents(pelt);

        _inventory.TakeFrom(otherCorpse, _player, pelt);

        _loots.Should().BeEmpty("this pelt never went into its own wolf's corpse");
        ItemProvenance.Read(pelt).FirstLooter.Should().Be(_player.Id, "it is still the first time a player took it");
        ItemProvenance.Read(otherPelt).FirstLooter.Should().BeNull();
    }

    [Fact]
    public void PickedUpOffTheGroundFirst_ItCanNeverBeLooted()
    {
        var (wolf, pelt) = SpawnWolf();
        pelt.Container?.RemoveFromContents(pelt);
        foreach (var slot in wolf.Equipment.Keys.ToList())
        {
            wolf.RemoveEquipment(slot);
        }
        _room.AddEntity(pelt);
        _inventory.PickUp(_player, pelt).Should().BeTrue();
        var corpse = Kill(wolf);

        _player.RemoveFromContents(pelt);
        corpse.AddToContents(pelt);
        _inventory.TakeFrom(corpse, _friend, pelt);

        _loots.Should().BeEmpty();
        ItemProvenance.Read(pelt).FirstLooter.Should().Be(_player.Id);
    }

    [Fact]
    public void AMobTakingIt_IsNotALooter_AndSpendsNothing()
    {
        var (corpse, pelt) = WolfCorpse();
        var crow = new Entity("npc", "a crow");
        _room.AddEntity(crow);

        _inventory.TakeFrom(corpse, crow, pelt);

        _loots.Should().BeEmpty();
        ItemProvenance.Read(pelt).FirstLooter.Should().BeNull();

        // The crow drops it back on the body. The one loot is still there for a player.
        crow.RemoveFromContents(pelt);
        corpse.AddToContents(pelt);
        _inventory.TakeFrom(corpse, _player, pelt);

        _loots.Should().ContainSingle().Which.SourceEntityId.Should().Be(_player.Id);
    }

    [Fact]
    public void AnItemWithNoRecord_ReadsAsUnknown_AndStillRecordsItsFirstTaker()
    {
        var stick = new Entity("item", "a stick");
        _room.AddEntity(stick);

        ItemProvenance.Read(stick).SourceKind.Should().BeNull();
        _inventory.PickUp(_player, stick).Should().BeTrue();

        ItemProvenance.Read(stick).FirstLooter.Should().Be(_player.Id);
        _loots.Should().BeEmpty();
    }

    [Fact]
    public void TheRecord_SurvivesASaveAndALoad()
    {
        var (corpse, pelt) = WolfCorpse();
        _inventory.TakeFrom(corpse, _player, pelt);
        var before = ItemProvenance.Read(pelt);
        var registry = new PropertyRegistry();
        CommonProperties.Register(registry);
        ItemProperties.Register(registry);
        var serializer = new PlayerSerializer(registry, NullLogger<PlayerSerializer>.Instance);

        var loaded = serializer.FromSaveData(serializer.ToSaveData(_player, Guid.NewGuid(), [pelt]));

        ItemProvenance.Read(loaded.Entity.Contents.Single()).Should().Be(before);
    }

    [Fact]
    public async Task TheRecord_SurvivesTheSaveFileOnDisk_InsideACarriedSack()
    {
        // A restart is a YAML file written and read back, so this goes through the real store.
        var (corpse, pelt) = WolfCorpse();
        _inventory.TakeFrom(corpse, _player, pelt);
        var before = ItemProvenance.Read(pelt);
        var sack = new Entity("container", "a sack");
        _player.AddToContents(sack);
        _player.RemoveFromContents(pelt);
        sack.AddToContents(pelt);
        var registry = new PropertyRegistry();
        CommonProperties.Register(registry);
        ItemProperties.Register(registry);
        var serializer = new PlayerSerializer(registry, NullLogger<PlayerSerializer>.Instance);
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(folder);
        try
        {
            var store = new Tapestry.Server.Persistence.FilePlayerStore(
                new Tapestry.Data.ServerConfig { Persistence = new Tapestry.Data.PersistenceSection { SavePath = folder } },
                NullLogger<Tapestry.Server.Persistence.FilePlayerStore>.Instance);

            await store.SaveAsync(serializer.ToSaveData(_player, Guid.NewGuid(), [sack, pelt]));
            var loaded = serializer.FromSaveData((await store.LoadAsync(_player.Name))!);

            var reloaded = loaded.Entity.Contents.Single().Contents.Single();
            reloaded.Id.Should().Be(pelt.Id);
            loaded.Entity.Id.Should().Be(_player.Id, "the first looter is recorded by this id, so it has to be stable");
            ItemProvenance.Read(reloaded).Should().Be(before);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
