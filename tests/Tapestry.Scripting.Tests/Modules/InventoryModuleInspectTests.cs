using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Stats;
using Tapestry.Scripting;

namespace Tapestry.Scripting.Tests.Modules;

public class InventoryModuleInspectTests
{
    private sealed class Scene
    {
        public required JintRuntime Runtime { get; init; }
        public required World World { get; init; }
        public required Room Room { get; init; }
        public required Entity Player { get; init; }

        public string Eval(string script)
        {
            return EsmTest.Eval(Runtime, script)?.ToString() ?? "null";
        }

        // Eval takes one expression. This runs statements first, then returns the last one.
        public string Run(string statements, string result)
        {
            return Eval("(function() { " + statements + "return " + result + "; })()");
        }

        public Entity Item(string name, string keyword, string? dice = null, string? type = null, string? slot = null)
        {
            var item = new Entity(EntityTypes.Item, name);
            item.AddTag("item");
            item.AddKeyword(keyword);
            if (dice != null) { item.SetProperty(CombatProperties.DamageDice, dice); }
            if (type != null) { item.SetProperty(CombatProperties.DamageType, type); }
            if (slot != null) { item.SetProperty(InventoryProperties.Slot, slot); }
            World.TrackEntity(item);
            return item;
        }

        public Entity Carried(string name, string keyword, string? dice = null, string? type = null, string? slot = null)
        {
            var item = Item(name, keyword, dice, type, slot);
            Player.AddToContents(item);
            return item;
        }

        public Entity Worn(string slotKey, string name, string keyword, string? dice = null, string? type = null)
        {
            var item = Item(name, keyword, dice, type, slotKey.Split(':')[0]);
            Player.SetEquipment(slotKey, item);
            return item;
        }

        public Entity OnTheFloor(string name, string keyword, string? dice = null)
        {
            var item = Item(name, keyword, dice);
            Room.AddEntity(item);
            return item;
        }
    }

    private static Scene Build()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        var provider = services.BuildServiceProvider();
        var runtime = provider.GetRequiredService<JintRuntime>();
        runtime.Initialize();
        var world = provider.GetRequiredService<World>();

        var room = new Room("inspect-room", "Test Room", "A plain room.");
        world.AddRoom(room);
        var player = new Entity(EntityTypes.Player, "Rand");
        room.AddEntity(player);
        world.TrackEntity(player);

        return new Scene { Runtime = runtime, World = world, Room = room, Player = player };
    }

    private static void Modifiers(Entity item, params (StatType stat, int value)[] modifiers)
    {
        item.SetProperty(InventoryProperties.Modifiers,
            modifiers.Select(m => new StatModifier("item", m.stat, m.value)).ToList());
    }

    // --- examineItem: the damage block ---

    [Fact]
    public void ExamineItem_OfAWeapon_CarriesItsDamage()
    {
        var scene = Build();
        scene.Carried("a barley knife", "knife", "2d4+1", "pierce");

        scene.Eval($"JSON.stringify(tapestry.inventory.examineItem('{scene.Player.Id}', 'knife').damage)")
            .Should().Be("{\"dice\":\"2d4+1\",\"minimum\":3,\"maximum\":9,\"average\":6,\"type\":\"pierce\"}");
    }

    [Fact]
    public void ExamineItem_OfAWeaponWithNoType_HasANullType()
    {
        var scene = Build();
        scene.Carried("a barley knife", "knife", "1d6");

        scene.Eval($"tapestry.inventory.examineItem('{scene.Player.Id}', 'knife').damage.average").Should().Be("3.5");
        scene.Eval($"tapestry.inventory.examineItem('{scene.Player.Id}', 'knife').damage.type === null").Should().Be("True");
    }

    [Fact]
    public void ExamineItem_OfSomethingElse_HasNoDamage()
    {
        var scene = Build();
        scene.Carried("a hat", "hat");

        scene.Eval($"tapestry.inventory.examineItem('{scene.Player.Id}', 'hat').damage === null").Should().Be("True");
    }

    [Fact]
    public void ExamineItem_KeepsWhatItAlreadyReported()
    {
        var scene = Build();
        var ring = scene.Carried("a gold ring", "ring", slot: "finger");
        ring.SetProperty(InventoryProperties.Weight, 2);
        ring.SetProperty(ItemProperties.Rarity, "rare");
        Modifiers(ring, (StatType.Luck, 2));

        scene.Run($"var i = tapestry.inventory.examineItem('{scene.Player.Id}', 'ring'); ", "[i.id, i.name, i.slot, i.weight, i.rarity, i.location, i.isContainer, i.modifiers[0].stat, i.modifiers[0].value].join('|')")
            .Should().Be($"{ring.Id}|a gold ring|finger|2|rare|inventory|false|Luck|2");
    }

    // --- inspectItem: by id ---

    [Fact]
    public void InspectItem_FindsTheExactItem_WhenAWornOneSharesItsName()
    {
        var scene = Build();
        scene.Worn("wield", "a sword", "sword", "1d4");
        var floor = scene.OnTheFloor("a sword", "sword", "3d6");

        scene.Run($"var i = tapestry.inventory.inspectItem('{scene.Player.Id}', '{floor.Id}'); ", "i.id + '|' + i.location + '|' + i.damage.dice")
            .Should().Be($"{floor.Id}|room|3d6");
    }

    [Fact]
    public void InspectItem_SaysWhereTheItemIs()
    {
        var scene = Build();
        var carried = scene.Carried("a knife", "knife");
        var worn = scene.Worn("head", "a hat", "hat");

        scene.Eval($"tapestry.inventory.inspectItem('{scene.Player.Id}', '{carried.Id}').location").Should().Be("inventory");
        scene.Eval($"tapestry.inventory.inspectItem('{scene.Player.Id}', '{worn.Id}').location").Should().Be("equipped");
    }

    [Fact]
    public void InspectItem_OutOfReach_IsNull()
    {
        var scene = Build();
        var elsewhere = scene.Item("a far sword", "sword", "3d6");

        scene.Eval($"tapestry.inventory.inspectItem('{scene.Player.Id}', '{elsewhere.Id}') === null").Should().Be("True");
        scene.Eval($"tapestry.inventory.inspectItem('{scene.Player.Id}', 'not-an-id') === null").Should().Be("True");
    }

    // --- wornInSlotOf ---

    [Fact]
    public void WornInSlotOf_ListsBothRings()
    {
        var scene = Build();
        var gold = scene.Worn("finger:0", "a gold ring", "gold");
        var silver = scene.Worn("finger:1", "a silver ring", "silver");
        scene.Worn("head", "a hat", "hat");
        var copper = scene.Carried("a copper ring", "copper", slot: "finger");

        scene.Eval($"tapestry.inventory.wornInSlotOf('{scene.Player.Id}', '{copper.Id}').map(function(w) {{ return w.id + ':' + w.name; }}).join('|')")
            .Should().Be($"{gold.Id}:a gold ring|{silver.Id}:a silver ring");
    }

    [Fact]
    public void WornInSlotOf_NothingWornThere_IsEmpty()
    {
        var scene = Build();
        var copper = scene.Carried("a copper ring", "copper", slot: "finger");

        scene.Eval($"tapestry.inventory.wornInSlotOf('{scene.Player.Id}', '{copper.Id}').length").Should().Be("0");
    }

    // --- compareItems ---

    [Fact]
    public void CompareItems_ACarriedWeaponWithTheWieldedOne()
    {
        var scene = Build();
        var sword = scene.Carried("a sword", "sword", "2d6", "slash");
        Modifiers(sword, (StatType.Strength, 1));
        var knife = scene.Worn("wield", "a knife", "knife", "2d4+1", "pierce");
        Modifiers(knife, (StatType.Luck, 2));

        scene.Run($"var c = tapestry.inventory.compareItems('{scene.Player.Id}', '{sword.Id}', '{knife.Id}'); ", "[c.first.name, c.first.location, c.first.damage.average, c.second.name, c.second.location, c.second.damage.average, c.averageDifference].join('|')")
            .Should().Be("a sword|inventory|7|a knife|equipped|6|1");
        scene.Eval($"tapestry.inventory.compareItems('{scene.Player.Id}', '{sword.Id}', '{knife.Id}').stats"
            + ".map(function(s) { return [s.stat, s.first, s.second, s.difference].join(':'); }).join('|')")
            .Should().Be("Strength:1:0:1|Luck:0:2:-2");
    }

    [Fact]
    public void CompareItems_WhenOneIsNotAWeapon_HasNoAverageDifference()
    {
        var scene = Build();
        var sword = scene.Carried("a sword", "sword", "2d6");
        var hat = scene.Carried("a hat", "hat");

        scene.Run($"var c = tapestry.inventory.compareItems('{scene.Player.Id}', '{sword.Id}', '{hat.Id}'); ", "(c.averageDifference === null) + '|' + (c.second.damage === null) + '|' + c.stats.length")
            .Should().Be("true|true|0");
    }

    [Fact]
    public void CompareItems_NeedsBothCarriedOrWorn()
    {
        var scene = Build();
        var sword = scene.Carried("a sword", "sword", "2d6");
        var floor = scene.OnTheFloor("a floor sword", "floor", "3d6");

        scene.Eval($"tapestry.inventory.compareItems('{scene.Player.Id}', '{sword.Id}', '{floor.Id}') === null").Should().Be("True");
        scene.Eval($"tapestry.inventory.compareItems('{scene.Player.Id}', '{floor.Id}', '{sword.Id}') === null").Should().Be("True");
    }

    // --- identifyItem ---

    [Fact]
    public void IdentifyItem_RevealsWhatLookingDoesNot()
    {
        var scene = Build();
        var blade = scene.Carried("a frost blade", "blade", "2d6", "slash");
        blade.SetProperty(CombatProperties.HitBonus, 2);
        blade.SetProperty(CombatProperties.ArmorClass, new Dictionary<string, int> { ["slash"] = 1 });
        blade.SetProperty(ConsumableProperties.Charges, 3);
        blade.SetProperty(ConsumableProperties.MaxCharges, 5);
        blade.SetProperty(ItemProperties.Identify, new List<string> { "Chill: 5 in 100 hits slow the target." });

        scene.Run($"var r = tapestry.inventory.identifyItem('{scene.Player.Id}', '{blade.Id}'); var d = r.identified; ", "[r.name, r.damage.dice, d.charges, d.maxCharges, d.hitBonus, d.armor[0].type, d.armor[0].value, d.notes[0], d.hasAnything].join('|')")
            .Should().Be("a frost blade|2d6|3|5|2|slash|1|Chill: 5 in 100 hits slow the target.|true");
    }

    [Fact]
    public void IdentifyItem_RevealsHowMuchAConsumableDoes()
    {
        var scene = Build();
        var draught = scene.Carried("a cherry draught", "draught");
        draught.SetProperty(ConsumableProperties.ConsumeMethod, "quaff");
        draught.SetProperty(ConsumableProperties.EffectId, "core:instant-heal");
        draught.SetProperty(ConsumableProperties.EffectData, new Dictionary<string, object?> { ["heal_hp"] = 25 });

        scene.Run($"var d = tapestry.inventory.identifyItem('{scene.Player.Id}', '{draught.Id}').identified; ", "[d.effectId, d.effectData.length, d.effectData[0].key, d.effectData[0].value, d.hasAnything].join('|')")
            .Should().Be("core:instant-heal|1|heal_hp|25|true");
    }

    [Fact]
    public void IdentifyItem_OfAPlainItem_SaysThereIsNothingMore()
    {
        var scene = Build();
        var rock = scene.Carried("a rock", "rock");

        scene.Run($"var d = tapestry.inventory.identifyItem('{scene.Player.Id}', '{rock.Id}').identified; ", "[d.charges === null, d.consumeMethod === null, d.effectId === null, d.armor.length, d.notes.length, d.hasAnything].join('|')")
            .Should().Be("true|true|true|0|0|false");
    }

    [Fact]
    public void IdentifyItem_WorksOnWhatIsWorn_AndNotOnTheFloor()
    {
        var scene = Build();
        var hat = scene.Worn("head", "a hat", "hat");
        var floor = scene.OnTheFloor("a floor sword", "floor", "3d6");

        scene.Eval($"tapestry.inventory.identifyItem('{scene.Player.Id}', '{hat.Id}').location").Should().Be("equipped");
        scene.Eval($"tapestry.inventory.identifyItem('{scene.Player.Id}', '{floor.Id}') === null").Should().Be("True");
    }
}
