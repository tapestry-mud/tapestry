using Tapestry.Contracts;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Shared;

namespace Tapestry.Server.Gmcp.Handlers;

/// <summary>
/// Room.Actions: what a player can do where they stand, beyond the ordinary commands. A client
/// can show these as buttons, and a screen reader can read them out. An interaction marked
/// hint: never is never in it.
/// </summary>
public class RoomActionsHandler : IGmcpPackageHandler
{
    private const string Package = "Room.Actions";

    // The player's own state changed, so only their list can have.
    private static readonly string[] PlayerEvents =
    [
        "player.moved", "combat.flee", "quest.started", "quest.objective.advanced", "quest.stage.advanced",
        "quest.completed", "quest.abandoned", "interaction.performed",
    ];

    // Something came into the room, left it or changed hands, so everyone there may see a
    // different list. Handing a quest's item to the wrong person is how it gets lost.
    private static readonly string[] RoomEvents = ["entity.item.dropped", "entity.item.given", "entity.item.picked_up"];

    private readonly IGmcpConnectionManager _connectionManager;
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly InteractionService _interactions;
    private readonly Dictionary<Guid, string> _lastSent = new();

    public string Name => "RoomActions";
    public IReadOnlyList<string> PackageNames { get; } = new[] { Package };

    public RoomActionsHandler(
        IGmcpConnectionManager connectionManager,
        World world,
        EventBus eventBus,
        InteractionService interactions)
    {
        _connectionManager = connectionManager;
        _world = world;
        _eventBus = eventBus;
        _interactions = interactions;
    }

    public void Configure()
    {
        foreach (var type in PlayerEvents)
        {
            _eventBus.Subscribe(type, evt =>
            {
                if (evt.SourceEntityId is { } id && _world.GetEntity(id) is { } player)
                {
                    Update(player);
                }
            });
        }

        // The same event is published when an NPC walks. Then the players in the room it
        // left and the room it entered may each see a different list.
        _eventBus.Subscribe("player.moved", evt =>
        {
            if (evt.SourceEntityId is not { } id || _world.GetEntity(id) is not { } walker
                || walker.Type == EntityTypes.Player)
            {
                return;
            }
            UpdateRoom(evt.Data.GetValueOrDefault("old_room_id") as string);
            UpdateRoom(evt.Data.GetValueOrDefault("new_room_id") as string ?? evt.RoomId);
        });

        foreach (var type in RoomEvents)
        {
            _eventBus.Subscribe(type, evt =>
            {
                UpdateRoom(evt.RoomId
                    ?? (evt.SourceEntityId is { } id ? _world.GetEntity(id)?.LocationRoomId : null));
            });
        }

        _eventBus.Subscribe("player.logout", evt =>
        {
            if (evt.SourceEntityId is { } id)
            {
                _lastSent.Remove(id);
            }
        });
    }

    public void SendBurst(string connectionId, object entity)
    {
        var player = (Entity)entity;
        var listings = _interactions.ListFor(player);
        _lastSent[player.Id] = Signature(listings);
        _connectionManager.Send(connectionId, Package, Payload(listings));
    }

    private void UpdateRoom(string? roomId)
    {
        var room = roomId == null || !_interactions.HasAny ? null : _world.GetRoom(roomId);
        if (room == null)
        {
            return;
        }
        foreach (var player in room.Entities.Where(e => e.Type == EntityTypes.Player).ToList())
        {
            Update(player);
        }
    }

    // Sent only when it differs from what the player last got. Quest steps fire several
    // events for one act, and most of them change nothing here.
    private void Update(Entity player)
    {
        if (!_interactions.HasAny || player.Type != EntityTypes.Player)
        {
            return;
        }

        var listings = _interactions.ListFor(player);
        var signature = Signature(listings);
        if (_lastSent.TryGetValue(player.Id, out var last) && last == signature)
        {
            return;
        }
        _lastSent[player.Id] = signature;
        _connectionManager.Send(player.Id, Package, Payload(listings));
    }

    private static string Signature(IReadOnlyList<InteractionListing> listings) =>
        string.Join('\n', listings.Select(l => $"{l.Command}|{l.On}|{l.Kind}|{l.QuestId}|{l.QuestRole}|{l.QuestName}"));

    // An action no quest declared is sent with no quest fields at all, not with empty ones.
    private static object Payload(IReadOnlyList<InteractionListing> listings) => new
    {
        actions = listings.Select(l => l.QuestId == null
            ? (object)new { command = l.Command, on = l.On, kind = l.Kind }
            : new
            {
                command = l.Command,
                on = l.On,
                kind = l.Kind,
                questId = l.QuestId,
                questRole = l.QuestRole,
                questName = l.QuestName,
            }).ToList(),
    };
}
