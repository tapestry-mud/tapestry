using System.Text.Json;
using FluentAssertions;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Tests.Rules;
using Tapestry.Server.Gmcp.Handlers;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Gmcp;

public class RoomActionsHandlerTests
{
    private readonly World _world = new();
    private readonly EventBus _bus = new();
    private readonly InteractionRegistry _registry = new();
    private readonly FakeGmcpConnectionManager _wire = new();
    private readonly Room _graves = new("village:graves", "The Graves", "Quiet.");
    private readonly Room _orchard = new("village:orchard", "The Orchard", "Green.");
    private readonly Entity _player = new(EntityTypes.Player, "Alice");
    private readonly RoomActionsHandler _handler;
    private readonly HashSet<string> _off = new();

    public RoomActionsHandlerTests()
    {
        _world.AddRoom(_graves);
        _world.AddRoom(_orchard);
        _world.TrackEntity(_player);
        _graves.AddEntity(_player);
        var service = new InteractionService(_registry, _world, _bus, new RuleFakes.FakeMessenger());
        _handler = new RoomActionsHandler(_wire, _world, _bus, service);
        _handler.Configure();
    }

    private void Add(string verb, Room room, bool hidden = false)
    {
        _registry.Register(new Interaction
        {
            Name = verb,
            Owner = "village",
            Verb = verb,
            Place = InteractionPlace.Room,
            PlaceId = room.Id,
            Hidden = hidden,
            Check = (_, _) => _off.Contains(verb) ? InteractionCheck.None : InteractionCheck.Live,
            Run = (_, _) => { },
        });
    }

    private List<string> Sent() =>
        _wire.Sent.Where(s => s.Package == "Room.Actions").Select(s => JsonSerializer.Serialize(s.Payload)).ToList();

    private void Publish(string type, Entity? source = null, string? roomId = null, Dictionary<string, object?>? data = null) =>
        _bus.Publish(new GameEvent { Type = type, SourceEntityId = source?.Id, RoomId = roomId, Data = data ?? new() });

    private void AddOnNpc(string verb, string templateId)
    {
        _registry.Register(new Interaction
        {
            Name = verb, Owner = "village", Verb = verb, Place = InteractionPlace.Npc, PlaceId = templateId,
            Check = (_, _) => InteractionCheck.Live, Run = (_, _) => { },
        });
    }

    [Fact]
    public void TheBurst_ListsWhatCanBeDoneHere_AndNothingHidden()
    {
        Add("rub stone", _graves);
        Add("part flowers", _graves, hidden: true);
        Add("pick apples", _orchard);

        _handler.SendBurst("conn-1", _player);

        _wire.Sent.Should().ContainSingle().Which.ConnectionId.Should().Be("conn-1");
        Sent().Single().Should().Be("""{"actions":[{"command":"rub stone","on":null,"kind":"room"}]}""");
    }

    [Fact]
    public void TheBurst_SendsAnEmptyList_SoAClientCanClearWhatItShowed()
    {
        _handler.SendBurst("conn-1", _player);

        Sent().Single().Should().Be("""{"actions":[]}""");
    }

    [Fact]
    public void WalkingSomewhere_SendsThatPlacesList()
    {
        Add("rub stone", _graves);
        Add("pick apples", _orchard);
        _handler.SendBurst("conn-1", _player);

        _graves.RemoveEntity(_player);
        _orchard.AddEntity(_player);
        Publish("player.moved", _player);

        Sent().Last().Should().Contain("pick apples").And.NotContain("rub stone");
        _wire.Sent.Last().ConnectionId.Should().Be(_player.Id.ToString(), "an update goes to the player, wherever they are connected");
    }

    [Theory]
    [InlineData("quest.started")]
    [InlineData("quest.objective.advanced")]
    [InlineData("quest.stage.advanced")]
    [InlineData("quest.completed")]
    [InlineData("quest.abandoned")]
    [InlineData("interaction.performed")]
    public void AChangeInWhatThePlayerMayDo_SendsTheNewList_AndNoChangeSendsNothing(string type)
    {
        Add("rub stone", _graves);
        _handler.SendBurst("conn-1", _player);

        Publish(type, _player);
        Sent().Should().HaveCount(1, "the list is the same as the one already sent");

        _off.Add("rub stone");
        Publish(type, _player);
        Sent().Should().HaveCount(2);
        Sent().Last().Should().Be("""{"actions":[]}""");
    }

    [Fact]
    public void AQuestsAction_CarriesItsQuest_AndAChangeOfRoleIsSentAgain()
    {
        var check = InteractionCheck.Live;
        _registry.Register(new Interaction
        {
            Name = "pies", Owner = "village", Verb = "pick apples", Place = InteractionPlace.Room, PlaceId = _graves.Id,
            QuestId = "village:pies", QuestName = "Pie", QuestRole = "objective",
            Check = (_, _) => check, Run = (_, _) => { },
        });

        _handler.SendBurst("conn-1", _player);
        Sent().Last().Should().Be(
            """{"actions":[{"command":"pick apples","on":null,"kind":"room","questId":"village:pies","questRole":"objective","questName":"Pie"}]}""");

        check = InteractionCheck.Recover;
        Publish("entity.item.dropped", _player, _graves.Id);

        Sent().Should().HaveCount(2, "the words are the same but what they mean to the player changed");
        Sent().Last().Should().Contain("\"questRole\":\"recovery\"");
    }

    [Theory]
    [InlineData("entity.item.dropped")]
    [InlineData("entity.item.given")]
    [InlineData("entity.item.picked_up")]
    public void AnItemComingOrGoing_UpdatesEveryPlayerInThatRoom(string type)
    {
        var bob = new Entity(EntityTypes.Player, "Bob");
        _world.TrackEntity(bob);
        _graves.AddEntity(bob);
        var carol = new Entity(EntityTypes.Player, "Carol");
        _world.TrackEntity(carol);
        _orchard.AddEntity(carol);
        Add("rub stone", _graves);

        Publish(type, bob, _graves.Id);

        _wire.Sent.Select(s => s.ConnectionId).Should().BeEquivalentTo([_player.Id.ToString(), bob.Id.ToString()]);
    }

    [Fact]
    public void WithNoInteractionsAtAll_UpdatesAreNotSent()
    {
        Publish("player.moved", _player);

        _wire.Sent.Should().BeEmpty();
    }

    [Fact]
    public void LoggingOut_DropsWhatWasRemembered()
    {
        Add("rub stone", _graves);
        _handler.SendBurst("conn-1", _player);

        Publish("player.logout", _player);
        Publish("quest.started", _player);

        Sent().Should().HaveCount(2);
    }

    [Fact]
    public void AnNpcWalkingInOrOut_UpdatesThePlayersInBothRooms()
    {
        AddOnNpc("salute", "village:miller");
        var miller = new Entity(EntityTypes.Npc, "the miller");
        miller.SetProperty(CommonProperties.TemplateId, "village:miller");
        miller.AddKeyword("miller");
        _world.TrackEntity(miller);
        _orchard.AddEntity(miller);
        _handler.SendBurst("conn-1", _player);
        Sent().Last().Should().Be("""{"actions":[]}""");

        _orchard.RemoveEntity(miller);
        _graves.AddEntity(miller);
        Publish("player.moved", miller, _graves.Id, new() { ["old_room_id"] = _orchard.Id, ["new_room_id"] = _graves.Id });
        Sent().Last().Should().Contain("salute miller");

        _graves.RemoveEntity(miller);
        _orchard.AddEntity(miller);
        Publish("player.moved", miller, _orchard.Id, new() { ["old_room_id"] = _graves.Id, ["new_room_id"] = _orchard.Id });
        Sent().Last().Should().Be("""{"actions":[]}""");
    }

    [Fact]
    public void Fleeing_SendsTheListOfTheRoomFledTo()
    {
        Add("rub stone", _graves);
        Add("pick apples", _orchard);
        _handler.SendBurst("conn-1", _player);

        _graves.RemoveEntity(_player);
        _orchard.AddEntity(_player);
        Publish("combat.flee", _player, _graves.Id);

        Sent().Last().Should().Contain("pick apples");
    }
}
