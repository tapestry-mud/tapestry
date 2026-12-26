using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Data;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Persistence;
using Tapestry.Engine.Stats;
using Tapestry.Server.Persistence;

namespace Tapestry.Engine.Tests.Persistence;

/// <summary>
/// An item instance holds its own values. A save writes everything the instance needs,
/// and a load reads it back from the save alone: nothing is filled in from the item's
/// template. Two things an item carries are structured, not plain properties, so each
/// has a section of its own on the saved item: `effect_data` and `modifiers`.
/// </summary>
public class PlayerSerializerItemValuesTests : IDisposable
{
    private readonly PropertyRegistry _registry = new();
    private readonly PlayerSerializer _serializer;
    private readonly string _tmpDir;
    private readonly FilePlayerStore _store;

    public PlayerSerializerItemValuesTests()
    {
        CommonProperties.Register(_registry);
        CombatProperties.Register(_registry);
        InventoryProperties.Register(_registry);
        ItemProperties.Register(_registry);
        ConsumableProperties.Register(_registry);
        _serializer = new PlayerSerializer(_registry, NullLogger<PlayerSerializer>.Instance);

        _tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tmpDir);
        _store = new FilePlayerStore(
            new ServerConfig { Persistence = new PersistenceSection { SavePath = _tmpDir } },
            NullLogger<FilePlayerStore>.Instance);
    }

    public void Dispose()
    {
        Directory.Delete(_tmpDir, recursive: true);
    }

    // The shape the content loader hands a template: text keys, values as written.
    private static Entity Draught(object healHp)
    {
        var template = new ItemTemplate
        {
            Id = "test:draught",
            Name = "a draught",
            Type = "item",
            Properties =
            {
                ["consume_method"] = "quaff",
                ["charges"] = 1,
                ["effect_id"] = "core:instant-heal",
                ["effect_data"] = new Dictionary<string, object?> { ["heal_hp"] = healHp }
            }
        };
        return template.CreateEntity();
    }

    private static Entity Sword()
    {
        var template = new ItemTemplate
        {
            Id = "test:sword",
            Name = "a sword",
            Type = "item",
            Properties = { ["slot"] = "wield" },
            Modifiers =
            {
                new ItemTemplate.ModifierEntry { Stat = "strength", Value = 2 },
                new ItemTemplate.ModifierEntry { Stat = "maxHp", Value = 12 }
            }
        };
        return template.CreateEntity();
    }

    private PlayerSaveData Saved(params Entity[] items)
    {
        var player = new Entity("player", "Krakus") { LocationRoomId = "limbo:recall" };
        foreach (var item in items)
        {
            player.AddToContents(item);
        }
        return _serializer.ToSaveData(player, Guid.Empty, items.ToList());
    }

    // Through the real file: written as YAML, read back, rebuilt. No template exists
    // anywhere the serializer could reach.
    private async Task<Entity> ThroughTheSaveFile(Entity item)
    {
        await _store.SaveAsync(Saved(item));
        var data = await _store.LoadAsync("Krakus");
        return _serializer.FromSaveData(data!).AllItems.Single();
    }

    [Fact]
    public async Task ADraughtCarriedThroughASave_KeepsHowMuchItHeals()
    {
        var loaded = await ThroughTheSaveFile(Draught("25"));

        // Read the way ConsumableService reads it to publish item.consumed.
        var effectData = loaded.GetProperty<Dictionary<string, object>>(ConsumableProperties.EffectData);
        effectData.Should().ContainKey("heal_hp");
        Convert.ToString(effectData!["heal_hp"]).Should().Be("25");
        ItemInspector.Identify(loaded).EffectData.Should().ContainSingle()
            .Which.Should().Be(new KeyValuePair<string, string>("heal_hp", "25"));
    }

    [Fact]
    public async Task EffectDataKeepsEveryKeyItsAuthorGaveIt()
    {
        var scroll = Draught("25");
        scroll.SetProperty(ConsumableProperties.EffectData, new Dictionary<string, object?>
        {
            ["ability_id"] = "parry",
            ["proficiency"] = 10,
            ["heal_hp_percent"] = 50
        });

        var loaded = await ThroughTheSaveFile(scroll);

        ItemInspector.Identify(loaded).EffectData.Should().Equal(
            new KeyValuePair<string, string>("ability_id", "parry"),
            new KeyValuePair<string, string>("heal_hp_percent", "50"),
            new KeyValuePair<string, string>("proficiency", "10"));
    }

    [Fact]
    public async Task ASwordCarriedThroughASave_KeepsItsModifiers()
    {
        var sword = Sword();

        var loaded = await ThroughTheSaveFile(sword);

        var modifiers = loaded.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers);
        modifiers.Should().HaveCount(2);
        modifiers![0].Stat.Should().Be(StatType.Strength);
        modifiers[0].Value.Should().Be(2);
        modifiers[1].Stat.Should().Be(StatType.MaxHp);
        modifiers[1].Value.Should().Be(12);
        // The source names the item, so taking the item off removes exactly its own bonus.
        modifiers.Should().OnlyContain(m => m.Source == $"equipment:{sword.Id}");
    }

    [Fact]
    public async Task AValueChangedOnTheInstance_IsWhatComesBack()
    {
        // Made from a template that says 25 and +2 strength, then changed. The save is
        // the only record of what this one item is.
        var draught = Draught("25");
        draught.SetProperty(ConsumableProperties.EffectData, new Dictionary<string, object?> { ["heal_hp"] = 40 });
        var loadedDraught = await ThroughTheSaveFile(draught);
        Convert.ToString(loadedDraught.GetProperty<Dictionary<string, object>>(ConsumableProperties.EffectData)!["heal_hp"])
            .Should().Be("40");

        var sword = Sword();
        sword.SetProperty(InventoryProperties.Modifiers, new List<StatModifier>
        {
            new($"equipment:{sword.Id}", StatType.Strength, 5)
        });
        var loadedSword = await ThroughTheSaveFile(sword);
        loadedSword.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers)
            .Should().ContainSingle().Which.Value.Should().Be(5);
    }

    [Fact]
    public async Task AWornItem_GrantsItsBonusOnce_BeforeAndAfterASave()
    {
        var slots = new SlotRegistry();
        slots.Register(new SlotDefinition("wield", "<wield>", 1));
        var equipment = new EquipmentManager(slots, new EventBus());
        var player = new Entity("player", "Krakus") { LocationRoomId = "limbo:recall" };
        player.Stats.BaseStrength = 10;
        player.Stats.BaseMaxHp = 100;
        var sword = Sword();
        player.AddToContents(sword);
        equipment.Equip(player, sword, "wield").Success.Should().BeTrue();
        player.Stats.Strength.Should().Be(12);

        await _store.SaveAsync(_serializer.ToSaveData(player, Guid.Empty, new List<Entity> { sword }));
        var loaded = _serializer.FromSaveData((await _store.LoadAsync("Krakus"))!).Entity;

        // Worn through the save: the bonus is there once, not twice.
        loaded.Stats.Strength.Should().Be(12);
        loaded.Stats.MaxHp.Should().Be(112);

        var slot = loaded.Equipment.Keys.Single();
        var loadedSword = loaded.Equipment[slot];
        equipment.Unequip(loaded, slot).Should().BeTrue();
        loaded.Stats.Strength.Should().Be(10);
        loaded.Stats.MaxHp.Should().Be(100);

        // The sword still knows its own bonus, so putting it back on grants it again.
        equipment.Equip(loaded, loadedSword, "wield").Success.Should().BeTrue();
        loaded.Stats.Strength.Should().Be(12);
        loaded.Stats.MaxHp.Should().Be(112);
    }

    [Fact]
    public async Task ASavedModifierThatNamesNoStat_IsSkipped()
    {
        // Only a hand-edited save can hold these. None of them may stop a login.
        var data = Saved(Sword());
        data.Items[0].Modifiers = new List<ItemModifierSaveData>
        {
            new() { Stat = "Strength", Value = 2 },
            new() { Stat = "sharpness", Value = 9 },
            new() { Stat = "99", Value = 9 },
            null!
        };
        await _store.SaveAsync(data);

        var loaded = _serializer.FromSaveData((await _store.LoadAsync("Krakus"))!).AllItems.Single();

        var modifier = loaded.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers).Should().ContainSingle().Subject;
        modifier.Stat.Should().Be(StatType.Strength);
        modifier.Value.Should().Be(2);
    }

    [Fact]
    public async Task EffectDataSetByAScript_ComesBackReadable()
    {
        // tapestry.world.setProperty hands a JS object over as an ExpandoObject with
        // numbers as doubles. After a load it is the same plain map content makes.
        dynamic fromScript = new System.Dynamic.ExpandoObject();
        fromScript.heal_hp = 40d;
        fromScript.lasting = true;
        var draught = Draught("25");
        draught.SetProperty(ConsumableProperties.EffectData, (object)fromScript);

        var loaded = await ThroughTheSaveFile(draught);

        ItemInspector.Identify(loaded).EffectData.Should().Equal(
            new KeyValuePair<string, string>("heal_hp", "40"),
            new KeyValuePair<string, string>("lasting", "true"));
    }

    [Fact]
    public void EachGetsASectionOfItsOwn_OutsideTheProperties()
    {
        var data = Saved(Draught("25"), Sword());

        var draught = data.Items[0];
        draught.EffectData.Should().ContainKey("heal_hp").WhoseValue.Should().Be("25");
        draught.Modifiers.Should().BeNull();
        draught.Properties.Should().NotContainKey(ConsumableProperties.EffectData);
        draught.Properties.Should().ContainKey(ConsumableProperties.EffectId);

        var sword = data.Items[1];
        sword.EffectData.Should().BeNull();
        sword.Modifiers.Should().HaveCount(2);
        sword.Modifiers![0].Stat.Should().Be("Strength");
        sword.Modifiers[0].Value.Should().Be(2);
        sword.Properties.Should().NotContainKey(InventoryProperties.Modifiers);
    }

    [Fact]
    public async Task AnItemWithNeither_WritesNeitherSection()
    {
        var rock = new Entity("item", "a rock");
        rock.SetProperty(InventoryProperties.Weight, 3);

        await _store.SaveAsync(Saved(rock));

        var yaml = await File.ReadAllTextAsync(Path.Combine(_tmpDir, "players", "krakus", "player.yaml"));
        yaml.Should().NotContain("effect_data");
        // The player's own stats carry a `modifiers:` list; the item must not add one.
        yaml.Split("items:")[1].Should().NotContain("modifiers");
    }

    [Fact]
    public async Task ASaveWithNoSections_LoadsTheItemAsItWasSaved()
    {
        // A save written before the sections existed, for an item whose template is gone.
        var data = Saved(Draught("25"));
        data.Items[0].EffectData = null;
        data.Items[0].Modifiers = null;
        await _store.SaveAsync(data);

        var loaded = _serializer.FromSaveData((await _store.LoadAsync("Krakus"))!).AllItems.Single();

        loaded.GetProperty<string>(ConsumableProperties.EffectId).Should().Be("core:instant-heal");
        loaded.HasProperty(ConsumableProperties.EffectData).Should().BeFalse();
        loaded.HasProperty(InventoryProperties.Modifiers).Should().BeFalse();
    }
}
