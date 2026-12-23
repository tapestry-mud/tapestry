using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Items;
using Tapestry.Scripting;
using Tapestry.Scripting.Tests;

namespace Tapestry.Scripting.Tests.Modules;

public class ItemsModuleTests
{
    private (JintRuntime rt, World world, ItemRegistry items) BuildRuntime()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        var provider = services.BuildServiceProvider();
        var rt = provider.GetRequiredService<JintRuntime>();
        rt.Initialize();
        return (rt, provider.GetRequiredService<World>(), provider.GetRequiredService<ItemRegistry>());
    }

    private static void RegisterCoin(ItemRegistry items)
    {
        items.Register(new ItemTemplate
        {
            Id = "core:coin",
            Name = "a coin",
            Type = "item",
            Properties = new Dictionary<string, object?>(),
            Modifiers = new List<ItemTemplate.ModifierEntry>()
        });
    }

    [Fact]
    public void SpawnToContainer_PlacesAndTracksItemInContainer()
    {
        var (rt, world, items) = BuildRuntime();
        RegisterCoin(items);
        var room = new Room("test-room", "Room", "A room.");
        world.AddRoom(room);
        var chest = new Entity("container", "a chest");
        room.AddEntity(chest);
        world.TrackEntity(chest);

        EsmTest.Eval(rt, $"tapestry.items.spawnToContainer('core:coin', '{chest.Id}')");

        chest.Contents.Should().ContainSingle(e => e.Name == "a coin");
        var coin = chest.Contents.Single();
        world.GetEntity(coin.Id).Should().NotBeNull(); // tracked → survives ticks
    }

    [Fact]
    public void SpawnToContainer_NonContainerTarget_ReturnsNullAndPlacesNothing()
    {
        var (rt, world, items) = BuildRuntime();
        RegisterCoin(items);
        var room = new Room("test-room", "Room", "A room.");
        world.AddRoom(room);
        var sack = new Entity("item", "a sack"); // type != container
        room.AddEntity(sack);
        world.TrackEntity(sack);

        var result = EsmTest.Eval(rt,
            $"tapestry.items.spawnToContainer('core:coin', '{sack.Id}') === null");

        ((bool)result!).Should().BeTrue();
        sack.Contents.Should().BeEmpty();
    }

    [Fact]
    public void AScriptPuttingAnItemOnAMob_MakesThatMobItsSource()
    {
        var (rt, world, items) = BuildRuntime();
        RegisterCoin(items);
        var wolf = new Entity("npc", "a wolf");
        wolf.SetProperty(CommonProperties.TemplateId, "core:wolf");
        var player = new Entity("player", "Hero");
        world.TrackEntity(wolf);
        world.TrackEntity(player);

        EsmTest.Eval(rt, $"tapestry.items.spawnToInventory('core:coin', '{wolf.Id}')");
        EsmTest.Eval(rt, $"tapestry.items.spawnToInventory('core:coin', '{player.Id}')");

        var onWolf = ItemProvenance.Read(wolf.Contents.Single());
        onWolf.SourceKind.Should().Be(ItemProvenance.Mob);
        onWolf.SourceId.Should().Be("core:wolf");
        onWolf.SourceInstance.Should().Be(wolf.Id);
        ItemProvenance.Read(player.Contents.Single()).SourceKind.Should().Be(ItemProvenance.Script);
    }

    [Fact]
    public void AnItemAScriptMakesFromNothing_IsMarkedAsScriptMade_ButACorpseIsNot()
    {
        var (rt, world, _) = BuildRuntime();

        var stick = world.GetEntity(Guid.Parse((string)EsmTest.Eval(rt, "tapestry.world.createEntity('item', 'a stick')")!))!;
        var blade = world.GetEntity(Guid.Parse((string)EsmTest.Eval(rt, "tapestry.world.createEntity('item:weapon', 'a blade')")!))!;
        var corpse = world.GetEntity(Guid.Parse((string)EsmTest.Eval(rt, "tapestry.world.createEntity('container', 'a corpse')")!))!;

        ItemProvenance.Read(stick).SourceKind.Should().Be(ItemProvenance.Script);
        ItemProvenance.Read(blade).SourceKind.Should().Be(ItemProvenance.Script);
        ItemProvenance.Read(corpse).SourceKind.Should().BeNull();
    }
}
