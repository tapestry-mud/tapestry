using Tapestry.Engine;
using Tapestry.Engine.Alignment;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Shared;

namespace Tapestry.Scripting.Services;

public class ApiWorld
{
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly SessionManager _sessions;
    private readonly MobAIManager _mobAIManager;
    private readonly AlignmentManager _alignmentManager;
    private readonly ApiMessaging _messaging;
    private readonly DoorService _doorService;
    private readonly VisibilityFilter _visibility;
    private readonly SpawnManager _spawnManager;
    private readonly ItemRegistry _itemRegistry;
    private readonly StubExitResolver _stubResolver;

    public ApiWorld(World world, EventBus eventBus, SessionManager sessions, MobAIManager mobAIManager,
                    AlignmentManager alignmentManager, ApiMessaging messaging, DoorService doorService,
                    VisibilityFilter visibility, SpawnManager spawnManager, ItemRegistry itemRegistry,
                    StubExitResolver stubResolver)
    {
        _world = world;
        _eventBus = eventBus;
        _sessions = sessions;
        _mobAIManager = mobAIManager;
        _alignmentManager = alignmentManager;
        _messaging = messaging;
        _doorService = doorService;
        _visibility = visibility;
        _spawnManager = spawnManager;
        _itemRegistry = itemRegistry;
        _stubResolver = stubResolver;
    }

    // --- Movement ---

    public bool MoveEntity(string entityIdStr, string directionStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return false;
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return false;
        }

        if (!DirectionExtensions.TryParse(directionStr, out var dir))
        {
            return false;
        }

        // Room alignment gate
        if (entity.LocationRoomId != null)
        {
            var currentRoom = _world.GetRoom(entity.LocationRoomId);
            if (currentRoom != null)
            {
                var exit = currentRoom.GetExit(dir);
                if (exit != null)
                {
                    var targetRoom = _world.GetRoom(exit.TargetRoomId);
                    if (targetRoom?.AlignmentRange != null && !entity.HasRole("admin"))
                    {
                        var alignment = _alignmentManager.Get(entityId);
                        if (!targetRoom.AlignmentRange.Allows(alignment))
                        {
                            var msg = targetRoom.AlignmentBlockMessage
                                ?? "A force turns you back at the threshold.\r\n";
                            _messaging.Send(entityId, msg);
                            _eventBus.Publish(new GameEvent
                            {
                                Type = "room.enter.blocked",
                                SourceEntityId = entity.Id,
                                RoomId = exit.TargetRoomId,
                                Data = new Dictionary<string, object?>
                                {
                                    ["entityId"] = entityIdStr,
                                    ["roomId"] = exit.TargetRoomId,
                                    ["reason"] = "alignment_restricted"
                                }
                            });
                            return false;
                        }
                    }
                }
            }
        }

        // Door check — closed doors block movement
        if (entity.LocationRoomId != null)
        {
            var currentRoom = _world.GetRoom(entity.LocationRoomId);
            if (currentRoom != null)
            {
                var exit = currentRoom.GetExit(dir);
                if (exit?.Door != null && exit.Door.IsClosed)
                {
                    _eventBus.Publish(new GameEvent
                    {
                        Type = "door.blocked",
                        SourceEntityId = entity.Id,
                        RoomId = currentRoom.Id,
                        Data = new Dictionary<string, object?>
                        {
                            ["roomId"] = currentRoom.Id,
                            ["direction"] = dir.ToShortString(),
                            ["actorId"] = entityIdStr,
                            ["doorName"] = exit.Door.Name
                        }
                    });
                    return false;
                }
            }
        }

        var oldRoomId = entity.LocationRoomId;
        var moved = _world.MoveEntity(entity, dir, _stubResolver);

        if (moved)
        {
            _eventBus.Publish(new GameEvent
            {
                Type = "player.moved",
                SourceEntityId = entity.Id,
                RoomId = entity.LocationRoomId,
                Data = new Dictionary<string, object?>
                {
                    ["old_room_id"] = oldRoomId,
                    ["new_room_id"] = entity.LocationRoomId
                }
            });

            if (entity.Type == EntityTypes.Player && entity.LocationRoomId != null)
            {
                _mobAIManager.OnPlayerEnteredRoom(entity.LocationRoomId, entityId);
            }

            if (entity.Type == EntityTypes.Npc && entity.DispositionRules != null && entity.LocationRoomId != null)
            {
                _mobAIManager.OnMobEnteredRoom(entity, entity.LocationRoomId);
            }
        }

        return moved;
    }

    public bool TeleportEntity(string entityIdStr, string roomId)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return false;
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return false;
        }

        var oldRoomId = entity.LocationRoomId;
        var currentRoom = entity.LocationRoomId != null ? _world.GetRoom(entity.LocationRoomId) : null;
        currentRoom?.RemoveEntity(entity);

        var targetRoom = _world.GetRoom(roomId);
        if (targetRoom == null)
        {
            return false;
        }

        targetRoom.AddEntity(entity);

        _eventBus.Publish(new GameEvent
        {
            Type = "player.moved",
            SourceEntityId = entity.Id,
            RoomId = roomId,
            Data = new Dictionary<string, object?>
            {
                ["old_room_id"] = oldRoomId,
                ["new_room_id"] = roomId
            }
        });

        return true;
    }

    // --- Room queries ---

    public string[] GetRoomExits(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return [];
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null || entity.LocationRoomId == null)
        {
            return [];
        }

        var room = _world.GetRoom(entity.LocationRoomId);
        if (room == null)
        {
            return [];
        }

        return room.AvailableExits().Select(d => d.ToString().ToLowerInvariant()).ToArray();
    }

    public string[] GetRoomExitsById(string roomId)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return [];
        }

        return room.AvailableExits().Select(d => d.ToString().ToLowerInvariant()).ToArray();
    }

    public string? GetRoomName(string roomId)
    {
        var room = _world.GetRoom(roomId);
        return room?.Name;
    }

    public string? GetRoomDescription(string roomId)
    {
        var room = _world.GetRoom(roomId);
        return room?.Description;
    }

    public string? GetRoomArea(string roomId)
    {
        var room = _world.GetRoom(roomId);
        return room?.Area;
    }

    public string[] GetRoomsInArea(string area)
    {
        if (string.IsNullOrEmpty(area))
        {
            return [];
        }

        return _world.AllRooms
            .Where(r => string.Equals(r.Area, area, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Id)
            .ToArray();
    }

    public string[] GetRoomTags(string roomId)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return [];
        }

        return room.Tags.ToArray();
    }

    public void AddRoomTag(string roomId, string tag)
    {
        var room = _world.GetRoom(roomId);
        if (room == null) { return; }
        room.AddTag(tag);
    }

    public Dictionary<string, object?> GetRoomProperties(string roomId)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return new Dictionary<string, object?>();
        }

        var result = new Dictionary<string, object?>();
        foreach (var key in room.GetAllPropertyKeys())
        {
            result[key] = room.GetRawProperty(key);
        }
        return result;
    }

    public object[] GetRoomOccupants(string roomId)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return [];
        }

        return room.Entities
            .Select(e => (object)new { id = e.Id.ToString(), name = e.Name, type = e.Type })
            .ToArray();
    }

    public bool SameArea(string roomA, string roomB)
    {
        return MobAIManager.GetAreaFromRoomId(roomA) == MobAIManager.GetAreaFromRoomId(roomB);
    }

    public string? GetExitTarget(string roomId, string direction)
    {
        if (!DirectionExtensions.TryParse(direction, out var dir))
        {
            return null;
        }

        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return null;
        }

        return room.GetExit(dir)?.TargetRoomId;
    }

    public object[] GetEntitiesInRoomByTag(string roomId, string tag)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return [];
        }

        return room.Entities
            .Where(e => string.Equals(e.Type, tag, StringComparison.OrdinalIgnoreCase) || e.HasTag(tag))
            .Select(e => (object)new { id = e.Id.ToString(), name = e.Name, type = e.Type })
            .ToArray();
    }

    public object[] GetVisibleEntities(string roomId, string observerEntityId)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return Array.Empty<object>();
        }

        Entity? observer = null;
        if (Guid.TryParse(observerEntityId, out var obsId))
        {
            observer = _world.GetEntity(obsId);
        }

        return _visibility.GetVisibleEntities(room, observer)
            .Select(e => (object)new
            {
                id = e.Id.ToString(),
                name = e.Name,
                type = e.Type,
                tags = e.Tags.ToArray()
            })
            .ToArray();
    }

    // --- Online players ---

    public object[] GetOnlinePlayers()
    {
        return _sessions.AllSessions
            .Where(s => s.Phase == LoginPhase.Playing)
            .Select(s =>
            {
                var e = s.PlayerEntity;
                return (object)new
                {
                    id = e.Id.ToString(),
                    name = e.Name,
                    race = e.GetProperty<string>("race") ?? "",
                    charClass = e.GetProperty<string>("class") ?? "",
                    roles = e.Roles.ToArray(),
                    roomId = e.LocationRoomId ?? "",
                    connectedAt = s.ConnectedAt.ToString("o"),
                    lastInputTick = s.LastInputTick,
                    connectionId = s.Connection.Id
                };
            })
            .ToArray();
    }

    public object? FindPlayerByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var lower = name.ToLowerInvariant();
        foreach (var session in _sessions.AllSessions)
        {
            var playerName = session.PlayerEntity.Name;
            if (playerName.StartsWith(lower, StringComparison.OrdinalIgnoreCase))
            {
                return new { id = session.PlayerEntity.Id.ToString(), name = playerName };
            }
        }

        return null;
    }

    public void DisconnectPlayer(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return;
        }

        var session = _sessions.GetByEntityId(entityId);
        if (session != null)
        {
            session.Connection.Disconnect("Quit");
        }
    }

    // --- Entity queries ---

    /// <summary>Locate every tracked entity whose name contains the keyword
    /// (case-insensitive). Rooms live in a separate index and are never tracked
    /// entities, so no type filter is needed. Carried items have no
    /// LocationRoomId; their room resolves through the container chain and the
    /// immediate holder is reported as holderName.</summary>
    public object[] FindEntitiesByName(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return Array.Empty<object>();
        }

        return _world.GetAllTrackedEntities()
            .Where(e => e.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Select(e =>
            {
                var roomId = ResolveContainedRoomId(e);
                return (object)new
                {
                    id = e.Id.ToString(),
                    name = e.Name,
                    type = e.Type,
                    roomId = roomId ?? "",
                    roomName = roomId != null ? _world.GetRoom(roomId)?.Name ?? "" : "",
                    holderName = e.Container?.Name ?? "",
                    templateId = e.TryGetProperty<string>("template_id", out var tid) ? tid ?? "" : ""
                };
            })
            .ToArray();
    }

    /// <summary>Tapestry's vnum equivalent: search mob + item templates by keyword
    /// ('all' = everything; otherwise case-insensitive Contains on id OR name),
    /// each row carrying the live instance count for that template. Covers both
    /// ROM vnum-lookup and ROM count in one seam.</summary>
    public object[] SearchTemplates(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return [];
        }

        var all = string.Equals(keyword, "all", StringComparison.OrdinalIgnoreCase);
        bool Match(string id, string name) =>
            all
            || id.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || name.Contains(keyword, StringComparison.OrdinalIgnoreCase);

        var results = new List<object>();
        foreach (var t in _spawnManager.AllTemplates)
        {
            if (Match(t.Id, t.Name))
            {
                results.Add(new
                {
                    id = t.Id,
                    name = t.Name,
                    kind = "mob",
                    instances = _world.GetEntitiesByTemplateId(t.Id).Count()
                });
            }
        }

        foreach (var t in _itemRegistry.AllTemplates)
        {
            if (Match(t.Id, t.Name))
            {
                results.Add(new
                {
                    id = t.Id,
                    name = t.Name,
                    kind = "item",
                    instances = _world.GetEntitiesByTemplateId(t.Id).Count()
                });
            }
        }

        return results.ToArray();
    }

    /// <summary>Walk the Container back-pointer chain until an entity with a room
    /// is found. Bounded as a defense against container cycles.</summary>
    private static string? ResolveContainedRoomId(Entity entity)
    {
        var current = entity;
        var depth = 0;
        while (current != null && depth < 16)
        {
            if (current.LocationRoomId != null)
            {
                return current.LocationRoomId;
            }
            current = current.Container;
            depth++;
        }
        return null;
    }

    public string? GetEntityName(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return null;
        }

        var entity = _world.GetEntity(entityId);
        return entity?.Name;
    }

    public string? GetEntityRoomId(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return null;
        }

        var entity = _world.GetEntity(entityId);
        return entity?.LocationRoomId;
    }

    // --- Entity management ---

    public string? CreateEntity(string type, string name)
    {
        var entity = new Entity(type, name);
        // An item a script makes from nothing still records where it came from.
        if (type == EntityTypes.Item || type.StartsWith(EntityTypes.Item + ":", StringComparison.Ordinal))
        {
            ItemProvenance.StampSource(entity, ItemProvenance.Script);
        }
        _world.TrackEntity(entity);
        return entity.Id.ToString();
    }

    public void AddEntityTag(string entityIdStr, string tag)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return;
        }

        var entity = _world.GetEntity(entityId);
        entity?.AddTag(tag);
    }

    public bool HasEntityTag(string entityIdStr, string tag)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return false;
        }

        var entity = _world.GetEntity(entityId);
        return entity?.HasTag(tag) ?? false;
    }

    public bool HasEntityRole(string entityIdStr, string role)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return false;
        }

        var entity = _world.GetEntity(entityId);
        return entity?.HasRole(role) ?? false;
    }

    public void SetEntityProperty(string entityIdStr, string key, object? value)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return;
        }

        var entity = _world.GetEntity(entityId);
        entity?.SetProperty(key, value);
    }

    public void PlaceEntityInRoom(string entityIdStr, string roomId)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return;
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return;
        }

        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return;
        }

        var currentRoom = entity.LocationRoomId != null ? _world.GetRoom(entity.LocationRoomId) : null;
        currentRoom?.RemoveEntity(entity);
        room.AddEntity(entity);
    }

    public void RemoveEntity(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return;
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return;
        }

        if (entity.LocationRoomId != null)
        {
            var room = _world.GetRoom(entity.LocationRoomId);
            room?.RemoveEntity(entity);
        }

        _world.UntrackEntityDeep(entity);
    }

    public int PurgeEntities(string roomId, string filter)
    {
        var room = _world.GetRoom(roomId);
        if (room == null)
        {
            return 0;
        }

        var toRemove = new List<Entity>();
        foreach (var entity in room.Entities)
        {
            if (filter == "all" && entity.Type != EntityTypes.Player)
            {
                toRemove.Add(entity);
            }
            else if (filter == "npc" && entity.Type == EntityTypes.Npc)
            {
                toRemove.Add(entity);
            }
            else if (filter == "item" && entity.Type == EntityTypes.Item)
            {
                toRemove.Add(entity);
            }
        }

        foreach (var entity in toRemove)
        {
            room.RemoveEntity(entity);
            _world.UntrackEntityDeep(entity);
        }

        return toRemove.Count;
    }

    public object? GetEntityDetails(string entityIdStr)
    {
        if (!Guid.TryParse(entityIdStr, out var entityId))
        {
            return null;
        }

        var entity = _world.GetEntity(entityId);
        if (entity == null)
        {
            return null;
        }

        var stats = new
        {
            strength = entity.Stats.Strength,
            intelligence = entity.Stats.Intelligence,
            wisdom = entity.Stats.Wisdom,
            dexterity = entity.Stats.Dexterity,
            constitution = entity.Stats.Constitution,
            luck = entity.Stats.Luck,
            hp = entity.Stats.Hp,
            max_hp = entity.Stats.MaxHp,
            resource = entity.Stats.Resource,
            max_resource = entity.Stats.MaxResource,
            movement = entity.Stats.Movement,
            max_movement = entity.Stats.MaxMovement
        };

        var equipment = new Dictionary<string, object?>();
        foreach (var kv in entity.Equipment)
        {
            equipment[kv.Key] = new { name = kv.Value.Name, id = kv.Value.Id.ToString() };
        }

        var inventory = entity.Contents
            .Select(c => (object)new { name = c.Name, id = c.Id.ToString() })
            .ToArray();

        return new
        {
            id = entity.Id.ToString(),
            entityId = entity.Id.ToString(),
            name = entity.Name,
            type = entity.Type,
            roomId = entity.LocationRoomId,
            tags = entity.Tags.ToArray(),
            stats,
            equipment,
            inventory,
            properties = entity.GetAllProperties()
        };
    }
}
