using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Persistence;
using Tapestry.Engine.Stats;

namespace Tapestry.Engine.Tests.Persistence;

/// <summary>
/// A save keeps only what the property registry says to persist. Two things an item gets
/// from its template are never written: its stat modifiers and transient properties such
/// as `effect_data`. On load they come back from the template, so an item that has been
/// through a logout is the item it was.
/// </summary>
public class PlayerSerializerTemplateRestoreTests
{
    private readonly PropertyRegistry _registry = new();
    private readonly ItemRegistry _items = new();
    private readonly PlayerSerializer _serializer;

    public PlayerSerializerTemplateRestoreTests()
    {
        CommonProperties.Register(_registry);
        CombatProperties.Register(_registry);
        InventoryProperties.Register(_registry);
        ItemProperties.Register(_registry);
        ConsumableProperties.Register(_registry);
        _serializer = new PlayerSerializer(_registry, NullLogger<PlayerSerializer>.Instance, _items);

        _items.Register(new ItemTemplate
        {
            Id = "test:draught",
            Name = "a draught",
            Type = "item",
            Properties =
            {
                ["consume_method"] = "quaff",
                ["charges"] = 1,
                ["effect_id"] = "core:instant-heal",
                // The shape the content loader hands a template.
                ["effect_data"] = new Dictionary<string, object?> { ["heal_hp"] = 25 }
            }
        });
        _items.Register(new ItemTemplate
        {
            Id = "test:sword",
            Name = "a sword",
            Type = "item",
            Properties = { ["slot"] = "wield" },
            Modifiers = { new ItemTemplate.ModifierEntry { Stat = "strength", Value = 2 } }
        });
    }

    // Saves a player carrying the item and loads the save back. Returns the loaded item.
    private Entity ThroughASave(Entity item, PlayerSerializer? serializer = null)
    {
        var player = new Entity("player", "Krakus") { LocationRoomId = "limbo:recall" };
        player.AddToContents(item);
        var data = _serializer.ToSaveData(player, Guid.Empty, new List<Entity> { item });
        return (serializer ?? _serializer).FromSaveData(data).AllItems.Single();
    }

    [Fact]
    public void ADraughtCarriedThroughASave_KeepsHowMuchItHeals()
    {
        var loaded = ThroughASave(_items.CreateItem("test:draught")!);

        loaded.GetProperty<Dictionary<string, object>>(ConsumableProperties.EffectData)
            .Should().ContainKey("heal_hp").WhoseValue.Should().Be(25);
        ItemInspector.Identify(loaded).EffectData.Should().ContainSingle()
            .Which.Should().Be(new KeyValuePair<string, string>("heal_hp", "25"));
    }

    [Fact]
    public void ASwordCarriedThroughASave_KeepsItsModifiers()
    {
        var sword = _items.CreateItem("test:sword")!;

        var loaded = ThroughASave(sword);

        var modifier = loaded.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers).Should().ContainSingle().Subject;
        modifier.Stat.Should().Be(StatType.Strength);
        modifier.Value.Should().Be(2);
        // The source names the item, so removing the item removes exactly its own bonus.
        modifier.Source.Should().Be($"equipment:{sword.Id}");
    }

    [Fact]
    public void WhatWasSavedIsNotReplacedFromTheTemplate()
    {
        var draught = _items.CreateItem("test:draught")!;
        draught.SetProperty(ConsumableProperties.Charges, 0);

        var loaded = ThroughASave(draught);

        loaded.GetProperty<int>(ConsumableProperties.Charges).Should().Be(0);
    }

    [Fact]
    public void AnItemWhoseTemplateIsGone_LoadsAsItWasSaved()
    {
        var orphan = _items.CreateItem("test:draught")!;
        orphan.SetProperty(CommonProperties.TemplateId, "test:no-longer-exists");

        var loaded = ThroughASave(orphan);

        loaded.GetProperty<string>(ConsumableProperties.EffectId).Should().Be("core:instant-heal");
        loaded.HasProperty(ConsumableProperties.EffectData).Should().BeFalse();
    }

    [Fact]
    public void TheEngineHandsItsSerializerTheTemplates()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        var provider = services.BuildServiceProvider();
        // The server registers engine properties at startup, before any player loads.
        var registry = provider.GetRequiredService<PropertyRegistry>();
        CommonProperties.Register(registry);
        ConsumableProperties.Register(registry);
        provider.GetRequiredService<ItemRegistry>().Register(_items.GetTemplate("test:draught")!);

        var loaded = ThroughASave(_items.CreateItem("test:draught")!, provider.GetRequiredService<PlayerSerializer>());

        loaded.HasProperty(ConsumableProperties.EffectData).Should().BeTrue();
    }

    [Fact]
    public void ASerializerGivenNoTemplates_LoadsAsItWasSaved()
    {
        var bare = new PlayerSerializer(_registry, NullLogger<PlayerSerializer>.Instance);

        var loaded = ThroughASave(_items.CreateItem("test:draught")!, bare);

        loaded.HasProperty(ConsumableProperties.EffectData).Should().BeFalse();
    }
}
