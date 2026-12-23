using FluentAssertions;
using Tapestry.Contracts;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Rules;
using Tapestry.Server.Modules;
using Tapestry.Shared;

namespace Tapestry.Server.Tests.Modules;

public class InteractionStartupModuleTests
{
    private sealed class Quiet : IRuleMessenger
    {
        public void Tell(Guid entityId, string text) { }
    }

    [Fact]
    public void Configure_StartsTheLayerListeningForCommandsThatSucceed()
    {
        var world = new World();
        var bus = new EventBus();
        var registry = new InteractionRegistry();
        var room = new Room("village:graves", "The Graves", "Quiet.");
        world.AddRoom(room);
        var player = new Entity(EntityTypes.Player, "Alice");
        world.TrackEntity(player);
        room.AddEntity(player);
        var ran = 0;
        registry.Register(new Interaction
        {
            Name = "bow", Owner = "village", Command = "bow", Place = InteractionPlace.Room, PlaceId = room.Id,
            Check = (_, _) => InteractionCheck.Live, Run = (_, _) => ran++,
        });
        IGameModule module = new InteractionStartupModule(new InteractionService(registry, world, bus, new Quiet()));
        void Bow() => bus.Publish(new GameEvent
        {
            Type = "command.succeeded", SourceEntityId = player.Id, RoomId = room.Id,
            Data = { ["command"] = "bow", ["targets"] = new List<string>() },
        });

        Bow();
        ran.Should().Be(0, "nothing listens until the module is configured");

        module.Configure();
        Bow();
        ran.Should().Be(1);
    }
}
