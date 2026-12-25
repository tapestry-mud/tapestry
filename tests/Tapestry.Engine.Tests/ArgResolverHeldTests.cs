using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine;
using Tapestry.Shared;
using Xunit;

namespace Tapestry.Engine.Tests;

/// <summary>The "held" argument type: something the actor carries or wears.</summary>
public class ArgResolverHeldTests
{
    private readonly World _world = new();
    private readonly ArgResolver _resolver;
    private readonly Entity _player;
    private readonly ActorContext _actor;
    private readonly ArgDefinition _held = new() { Type = "held", Required = true };

    public ArgResolverHeldTests()
    {
        _resolver = new ArgResolver(_world, new VisibilityFilter(),
            new DoorService(_world, new EventBus()), NullLogger<ArgResolver>.Instance);
        var room = new Room("held-room", "Test Room", "A plain room.");
        _world.AddRoom(room);
        _player = new Entity(EntityTypes.Player, "Rand");
        room.AddEntity(_player);
        _world.TrackEntity(_player);
        _actor = new ActorContext { EntityId = _player.Id, RoomId = room.Id };
    }

    private Entity Item(string name, string keyword)
    {
        var item = new Entity(EntityTypes.Item, name);
        item.AddKeyword(keyword);
        _world.TrackEntity(item);
        return item;
    }

    private string? ResolvedId(string token)
    {
        var (success, value, _) = _resolver.ResolveToken(_actor, "item", _held, token);
        if (!success)
        {
            return null;
        }

        return ((Dictionary<string, object?>)value!)["id"]?.ToString();
    }

    [Fact]
    public void Held_FindsWhatIsCarried()
    {
        var knife = Item("a barley knife", "knife");
        _player.AddToContents(knife);

        ResolvedId("knife").Should().Be(knife.Id.ToString());
    }

    [Fact]
    public void Held_FindsWhatIsWorn()
    {
        var hat = Item("a straw hat", "hat");
        _player.SetEquipment("head", hat);

        ResolvedId("hat").Should().Be(hat.Id.ToString());
    }

    [Fact]
    public void Held_CountsCarriedThingsBeforeWornOnes()
    {
        var gold = Item("a gold ring", "ring");
        var silver = Item("a silver ring", "ring");
        var copper = Item("a copper ring", "ring");
        _player.SetEquipment("finger:1", silver);
        _player.SetEquipment("finger:0", gold);
        _player.AddToContents(copper);

        ResolvedId("ring").Should().Be(copper.Id.ToString());
        ResolvedId("2.ring").Should().Be(gold.Id.ToString());
        ResolvedId("3.ring").Should().Be(silver.Id.ToString());
        ResolvedId("4.ring").Should().BeNull();
    }

    [Fact]
    public void Held_DoesNotReachTheFloor()
    {
        var sword = Item("a sword", "sword");
        _world.GetRoom("held-room")!.AddEntity(sword);

        var (success, value, error) = _resolver.ResolveToken(_actor, "item", _held, "sword");

        success.Should().BeFalse();
        value.Should().BeNull();
        error.Should().Be("You aren't carrying or wearing that.\r\n");
    }
}
