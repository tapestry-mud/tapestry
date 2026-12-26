using Tapestry.Engine;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Stats;
using Tapestry.Scripting.Services;
using Tapestry.Shared;
using JintEngine = Jint.Engine;

namespace Tapestry.Scripting.Modules;

public class InventoryModule : IJintApiModule
{
    private readonly InventoryManager _inventoryManager;
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly ApiMessaging _messaging;
    private readonly ApiTransfer _transfer;
    private readonly SlotRegistry _slotRegistry;

    public InventoryModule(InventoryManager inventoryManager, World world, EventBus eventBus,
                          ApiMessaging messaging, ApiTransfer transfer, SlotRegistry slotRegistry)
    {
        _inventoryManager = inventoryManager;
        _world = world;
        _eventBus = eventBus;
        _messaging = messaging;
        _transfer = transfer;
        _slotRegistry = slotRegistry;
    }

    public string Namespace => "inventory";

    public object Build(JintEngine engine)
    {
        return new
        {
            pickUp = new Func<string, string, bool>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return false;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null || entity.LocationRoomId == null)
                {
                    return false;
                }

                var room = _world.GetRoom(entity.LocationRoomId);
                if (room == null)
                {
                    return false;
                }

                var floorItems = room.Entities.Where(e => (e.Type == EntityTypes.Item || e.Type == EntityTypes.Container) && e.Container == null);
                var item = KeywordMatcher.FindByKeyword(floorItems, keyword);
                if (item == null)
                {
                    return false;
                }

                return _inventoryManager.PickUp(entity, item);
            }),

            drop = new Func<string, string, bool>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return false;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return false;
                }

                var item = KeywordMatcher.FindByKeyword(entity.Contents, keyword);
                if (item == null)
                {
                    return false;
                }

                return _inventoryManager.Drop(entity, item);
            }),

            findByKeyword = new Func<string, string, object?>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                var item = KeywordMatcher.FindByKeyword(entity.Contents, keyword);
                if (item == null)
                {
                    return null;
                }

                return new { id = item.Id.ToString(), name = item.Name };
            }),

            findInRoom = new Func<string, string, object?>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null || entity.LocationRoomId == null)
                {
                    return null;
                }

                var room = _world.GetRoom(entity.LocationRoomId);
                if (room == null)
                {
                    return null;
                }

                var floorItems = room.Entities.Where(e => (e.Type == EntityTypes.Item || e.Type == EntityTypes.Container) && e.Container == null);
                var item = KeywordMatcher.FindByKeyword(floorItems, keyword);
                if (item == null)
                {
                    return null;
                }

                return new { id = item.Id.ToString(), name = item.Name };
            }),

            getContents = new Func<string, object[]>(entityId =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return [];
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return [];
                }

                return entity.Contents
                    .Select(i => (object)new { id = i.Id.ToString(), name = i.Name })
                    .ToArray();
            }),

            getItemDetails = new Func<string, string, object?>((entityId, keywordOrId) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                Entity? item = null;

                if (Guid.TryParse(keywordOrId, out var itemId))
                {
                    item = entity.Contents.FirstOrDefault(i => i.Id == itemId);
                }

                if (item == null)
                {
                    item = KeywordMatcher.FindByKeyword(entity.Contents, keywordOrId);
                }

                if (item == null)
                {
                    return null;
                }

                return new
                {
                    id = item.Id.ToString(),
                    name = item.Name,
                    slot = item.GetProperty<string>(InventoryProperties.Slot),
                    weight = item.GetProperty<int>(InventoryProperties.Weight),
                    rarity = item.GetProperty<string>(ItemProperties.Rarity)
                };
            }),

            examineItem = new Func<string, string, object?>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                Entity? item = null;
                string location = "inventory";

                item = KeywordMatcher.FindByKeyword(entity.Contents, keyword);

                if (item == null)
                {
                    foreach (var (slotKey, equipped) in entity.Equipment)
                    {
                        if (KeywordMatcher.FindByKeyword(new[] { equipped }, keyword) != null)
                        {
                            item = equipped;
                            location = "equipped";
                            break;
                        }
                    }
                }

                if (item == null && entity.LocationRoomId != null)
                {
                    var room = _world.GetRoom(entity.LocationRoomId);
                    if (room != null)
                    {
                        var floorItems = room.Entities.Where(e => (e.Type == EntityTypes.Item || e.Type == EntityTypes.Container) && e.Container == null);
                        item = KeywordMatcher.FindByKeyword(floorItems, keyword);
                        if (item != null)
                        {
                            location = "room";
                        }
                    }
                }

                if (item == null)
                {
                    return null;
                }

                return DescribeItem(item, location, null);
            }),

            // inspectItem(entityId, itemId) -> the examineItem report for one exact item.
            // Reach is the same: carried, worn, or loose on the floor of the room. Use
            // this when the id is already known, so a worn item with the same name
            // cannot answer for the one that was meant.
            inspectItem = new Func<string, string, object?>((entityId, itemId) =>
            {
                var holder = FindEntity(entityId);
                if (holder == null)
                {
                    return null;
                }

                var item = FindWithinReach(holder, itemId, out var location);
                if (item == null)
                {
                    return null;
                }

                return DescribeItem(item, location, null);
            }),

            // wornInSlotOf(entityId, itemId) -> what the holder wears in the slot this
            // item goes in, in slot order: [{ id, name, slot, slotDisplay }]. Two rings
            // give two entries. The item itself is left out.
            wornInSlotOf = new Func<string, string, object[]>((entityId, itemId) =>
            {
                var holder = FindEntity(entityId);
                if (holder == null)
                {
                    return Array.Empty<object>();
                }

                var item = FindHeld(holder, itemId, out _);
                if (item == null)
                {
                    return Array.Empty<object>();
                }

                return ItemInspector.WornInSlotOf(holder, item)
                    .Select(worn =>
                    {
                        var slot = worn.GetProperty<string>(InventoryProperties.Slot);
                        return (object)new
                        {
                            id = worn.Id.ToString(),
                            name = worn.Name,
                            slot = slot,
                            slotDisplay = slot == null ? null : _slotRegistry.GetSlot(slot)?.Display
                        };
                    })
                    .ToArray();
            }),

            // compareItems(entityId, firstId, secondId) -> two carried or worn items side
            // by side, or null when either is not on the holder:
            //   { first, second,                    two examineItem reports
            //     averageDifference,                first average minus second, null unless both are weapons
            //     stats: [{ stat, first, second, difference }] }   every stat either item changes
            // Numbers only. Which item is better is left to whoever is asking.
            compareItems = new Func<string, string, string, object?>((entityId, firstId, secondId) =>
            {
                var holder = FindEntity(entityId);
                if (holder == null)
                {
                    return null;
                }

                var first = FindHeld(holder, firstId, out var firstLocation);
                var second = FindHeld(holder, secondId, out var secondLocation);
                if (first == null || second == null)
                {
                    return null;
                }

                var comparison = ItemInspector.Compare(first, second);
                return new
                {
                    first = DescribeItem(first, firstLocation, null),
                    second = DescribeItem(second, secondLocation, null),
                    averageDifference = comparison.AverageDifference,
                    stats = comparison.Stats
                        .Select(stat => (object)new
                        {
                            stat = stat.Stat.ToString(),
                            first = stat.First,
                            second = stat.Second,
                            difference = stat.Difference
                        })
                        .ToArray()
                };
            }),

            // identifyItem(entityId, itemId) -> the examineItem report for a carried or
            // worn item, plus `identified`: what looking does not show.
            //   { charges, maxCharges, consumeMethod, effectId, effectDuration,
            //     effectData: [{ key, value }],    what the effect is authored to do, such as
            //                                      heal_hp 25: value is text as written, in key order
            //     hitBonus, attackSpeed,           each null when the item has none
            //     armor: [{ type, value }],        by damage type, in name order
            //     notes: [string],                 the item's authored `identify` lines
            //     hasAnything }
            // Null when the item is not on the holder. This only reads. What it costs to
            // identify something is the caller's business.
            identifyItem = new Func<string, string, object?>((entityId, itemId) =>
            {
                var holder = FindEntity(entityId);
                if (holder == null)
                {
                    return null;
                }

                var item = FindHeld(holder, itemId, out var location);
                if (item == null)
                {
                    return null;
                }

                var identified = ItemInspector.Identify(item);
                return DescribeItem(item, location, new
                {
                    charges = identified.Charges,
                    maxCharges = identified.MaxCharges,
                    consumeMethod = identified.ConsumeMethod,
                    effectId = identified.EffectId,
                    effectDuration = identified.EffectDuration,
                    effectData = identified.EffectData
                        .Select(entry => (object)new { key = entry.Key, value = entry.Value })
                        .ToArray(),
                    hitBonus = identified.HitBonus,
                    attackSpeed = identified.AttackSpeed,
                    armor = identified.Armor
                        .Select(entry => (object)new { type = entry.Key, value = entry.Value })
                        .ToArray(),
                    notes = identified.Notes.ToArray(),
                    hasAnything = identified.HasAnything
                });
            }),

            findItemsInRoom = new Func<string, object[]>(entityId =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return [];
                }

                var entity = _world.GetEntity(eid);
                if (entity == null || entity.LocationRoomId == null)
                {
                    return [];
                }

                var room = _world.GetRoom(entity.LocationRoomId);
                if (room == null)
                {
                    return [];
                }

                return room.Entities
                    .Where(e => (e.Type == EntityTypes.Item || e.Type == EntityTypes.Container) && e.Container == null)
                    .Select(i => (object)new { id = i.Id.ToString(), name = i.Name })
                    .ToArray();
            }),

            getAll = new Func<string, string, object[]>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return [];
                }

                var entity = _world.GetEntity(eid);
                if (entity == null || entity.LocationRoomId == null)
                {
                    return [];
                }

                var room = _world.GetRoom(entity.LocationRoomId);
                if (room == null)
                {
                    return [];
                }

                var floorItems = room.Entities
                    .Where(e => (e.Type == EntityTypes.Item || e.Type == EntityTypes.Container) && e.Container == null && !e.HasTag("no_get") && !e.HasTag("fixture"))
                    .ToList();
                var matches = KeywordMatcher.FindAllByKeyword(floorItems, keyword);

                var picked = new List<object>();
                foreach (var item in matches)
                {
                    if (_inventoryManager.PickUp(entity, item))
                    {
                        picked.Add(new { id = item.Id.ToString(), name = item.Name });
                    }
                }

                return picked.ToArray();
            }),

            dropAll = new Func<string, string, object[]>((entityId, keyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return [];
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return [];
                }

                var matches = KeywordMatcher.FindAllByKeyword(entity.Contents, keyword);

                var dropped = new List<object>();
                foreach (var item in matches)
                {
                    if (_inventoryManager.Drop(entity, item))
                    {
                        dropped.Add(new { id = item.Id.ToString(), name = item.Name });
                    }
                }

                return dropped.ToArray();
            }),

            give = new Func<string, string, string, bool>((fromEntityId, toEntityId, keyword) =>
            {
                if (!Guid.TryParse(fromEntityId, out var fromId))
                {
                    return false;
                }

                if (!Guid.TryParse(toEntityId, out var toId))
                {
                    return false;
                }

                var from = _world.GetEntity(fromId);
                var to = _world.GetEntity(toId);
                if (from == null || to == null)
                {
                    return false;
                }

                var item = KeywordMatcher.FindByKeyword(from.Contents, keyword);
                if (item == null)
                {
                    return false;
                }

                return _inventoryManager.Give(from, to, item);
            }),

            findPlayerInRoom = new Func<string, string, object?>((entityId, name) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null || entity.LocationRoomId == null)
                {
                    return null;
                }

                var room = _world.GetRoom(entity.LocationRoomId);
                if (room == null)
                {
                    return null;
                }

                var player = room.Entities
                    .Where(e => e.Type == EntityTypes.Player && e.Id != eid)
                    .FirstOrDefault(e => e.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));

                if (player == null)
                {
                    return null;
                }

                return new { id = player.Id.ToString(), name = player.Name };
            }),

            transferAll = new Action<string, string>((from, to) =>
            {
                _transfer.TransferAllInventory(from, to);
            }),

            transferAllSilent = new Action<string, string>((from, to) =>
            {
                _transfer.TransferAllInventory(from, to, silent: true);
            }),

            getContainerContents = new Func<string, string, object?>((entityId, containerKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                var container = KeywordMatcher.FindByKeyword(
                    entity.Contents.Where(e => e.Type == EntityTypes.Container), containerKeyword);

                if (container == null && entity.LocationRoomId != null)
                {
                    var room = _world.GetRoom(entity.LocationRoomId);
                    if (room != null)
                    {
                        var roomContainers = room.Entities.Where(e => e.Type == EntityTypes.Container && e.Container == null);
                        container = KeywordMatcher.FindByKeyword(roomContainers, containerKeyword);
                    }
                }

                if (container == null)
                {
                    return null;
                }

                return new
                {
                    id = container.Id.ToString(),
                    name = container.Name,
                    items = container.Contents
                        .Select(i => (object)new { id = i.Id.ToString(), name = i.Name })
                        .ToArray()
                };
            }),

            getFromContainer = new Func<string, string, string, object?>((entityId, itemKeyword, containerKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                Entity? container = null;
                if (Guid.TryParse(containerKeyword, out var containerGuid))
                {
                    container = _world.GetEntity(containerGuid);
                }

                if (container == null)
                {
                    container = KeywordMatcher.FindByKeyword(
                        entity.Contents.Where(e => e.Type == EntityTypes.Container), containerKeyword);
                }

                if (container == null && entity.LocationRoomId != null)
                {
                    var room = _world.GetRoom(entity.LocationRoomId);
                    if (room != null)
                    {
                        var roomContainers = room.Entities.Where(e => e.Type == EntityTypes.Container && e.Container == null);
                        container = KeywordMatcher.FindByKeyword(roomContainers, containerKeyword);
                    }
                }

                if (container == null)
                {
                    return null;
                }

                var accessEvent = new GameEvent
                {
                    Type = "container.access.check",
                    SourceEntityId = eid,
                    TargetEntityId = container.Id,
                    RoomId = entity.LocationRoomId,
                    Data = { ["action"] = "get" }
                };
                _eventBus.Publish(accessEvent);
                if (accessEvent.Cancelled)
                {
                    return new { denied = true, name = (string?)null, id = (string?)null };
                }

                var item = KeywordMatcher.FindByKeyword(container.Contents, itemKeyword);
                if (item == null)
                {
                    return null;
                }

                _inventoryManager.TakeFrom(container, entity, item);

                return new { denied = false, name = item.Name, id = item.Id.ToString() };
            }),

            getAllFromContainer = new Func<string, string, object?>((entityId, containerKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                Entity? container = null;
                if (Guid.TryParse(containerKeyword, out var containerGuid))
                {
                    container = _world.GetEntity(containerGuid);
                }

                if (container == null)
                {
                    container = KeywordMatcher.FindByKeyword(
                        entity.Contents.Where(e => e.Type == EntityTypes.Container), containerKeyword);
                }

                if (container == null && entity.LocationRoomId != null)
                {
                    var room = _world.GetRoom(entity.LocationRoomId);
                    if (room != null)
                    {
                        var roomContainers = room.Entities.Where(e => e.Type == EntityTypes.Container && e.Container == null);
                        container = KeywordMatcher.FindByKeyword(roomContainers, containerKeyword);
                    }
                }

                if (container == null)
                {
                    return null;
                }

                var accessEvent = new GameEvent
                {
                    Type = "container.access.check",
                    SourceEntityId = eid,
                    TargetEntityId = container.Id,
                    RoomId = entity.LocationRoomId,
                    Data = { ["action"] = "get" }
                };
                _eventBus.Publish(accessEvent);
                if (accessEvent.Cancelled)
                {
                    return new { denied = true, items = Array.Empty<object>() };
                }

                var items = container.Contents.ToList();
                var taken = new List<object>();
                foreach (var item in items)
                {
                    _inventoryManager.TakeFrom(container, entity, item);
                    taken.Add(new { id = item.Id.ToString(), name = item.Name });
                }

                return new { denied = false, items = taken.ToArray() };
            }),

            putInContainer = new Func<string, string, string, object?>((entityId, itemKeyword, containerKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var actorId)) { return null; }
                var actor = _world.GetEntity(actorId);
                if (actor == null) { return null; }

                var room = actor.LocationRoomId != null ? _world.GetRoom(actor.LocationRoomId) : null;

                var item = KeywordMatcher.FindByKeyword(actor.Contents.Where(e => e.Type != EntityTypes.Container), itemKeyword);
                if (item == null)
                {
                    var isContainer = KeywordMatcher.FindByKeyword(actor.Contents.Where(e => e.Type == EntityTypes.Container), itemKeyword) != null;
                    var itemReason = isContainer ? "is_container" : "item_not_found";
                    return new { success = false, reason = itemReason, itemName = (string?)null, containerName = (string?)null };
                }

                // Accept GUID (donate.js) or keyword for container
                Entity? container = null;
                if (Guid.TryParse(containerKeyword, out var containerGuid))
                {
                    container = _world.GetEntity(containerGuid);
                }
                else
                {
                    container = KeywordMatcher.FindByKeyword(actor.Contents.Where(e => e.Type == EntityTypes.Container), containerKeyword);
                    if (container == null && room != null)
                    {
                        container = KeywordMatcher.FindByKeyword(
                            room.Entities.Where(e => e.Type == EntityTypes.Container && e.Container == null), containerKeyword);
                    }
                }
                if (container == null) { return new { success = false, reason = "container_not_found", itemName = (string?)null, containerName = (string?)null }; }

                var (success, failReason) = _inventoryManager.PutInContainer(actor, item, container);
                return new
                {
                    success,
                    reason = failReason ?? "success",
                    itemName = item.Name,
                    containerName = container.Name
                };
            }),

            putAllInContainer = new Func<string, string, object?>((entityId, containerKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var eid))
                {
                    return null;
                }

                var entity = _world.GetEntity(eid);
                if (entity == null)
                {
                    return null;
                }

                var container = KeywordMatcher.FindByKeyword(
                    entity.Contents.Where(e => e.Type == EntityTypes.Container), containerKeyword);

                if (container == null && entity.LocationRoomId != null)
                {
                    var room = _world.GetRoom(entity.LocationRoomId);
                    if (room != null)
                    {
                        var roomContainers = room.Entities.Where(e => e.Type == EntityTypes.Container && e.Container == null);
                        container = KeywordMatcher.FindByKeyword(roomContainers, containerKeyword);
                    }
                }

                if (container == null)
                {
                    return null;
                }

                var accessEvent = new GameEvent
                {
                    Type = "container.access.check",
                    SourceEntityId = eid,
                    TargetEntityId = container.Id,
                    RoomId = entity.LocationRoomId,
                    Data = { ["action"] = "put" }
                };
                _eventBus.Publish(accessEvent);
                if (accessEvent.Cancelled)
                {
                    return new { denied = true, items = Array.Empty<object>() };
                }

                var items = entity.Contents.Where(e => e.Type != EntityTypes.Container).ToList();
                var placed = new List<object>();
                var stopReason = (string?)null;
                foreach (var item in items)
                {
                    var (success, failReason) = _inventoryManager.PutInContainer(entity, item, container);
                    if (success)
                    {
                        placed.Add(new { id = item.Id.ToString(), name = item.Name });
                    }
                    else if (failReason == "full" || failReason == "too_heavy")
                    {
                        stopReason = failReason;
                        break;
                    }
                }

                return new { denied = false, items = placed.ToArray(), containerName = container.Name, stopReason };
            }),

            destroy = new Func<string, string, bool>((holderId, itemId) =>
            {
                if (!Guid.TryParse(holderId, out var hid) || !Guid.TryParse(itemId, out var iid))
                {
                    return false;
                }

                var holder = _world.GetEntity(hid);
                var item = _world.GetEntity(iid);
                if (holder == null || item == null)
                {
                    return false;
                }

                return _inventoryManager.Destroy(holder, item);
            }),

            fillItem = new Func<string, string, string, object?>((entityId, targetKeyword, sourceKeyword) =>
            {
                if (!Guid.TryParse(entityId, out var actorId)) { return null; }
                var actor = _world.GetEntity(actorId);
                if (actor == null) { return null; }
                var room = actor.LocationRoomId != null ? _world.GetRoom(actor.LocationRoomId) : null;

                // Target must be in inventory
                var target = KeywordMatcher.FindByKeyword(actor.Contents, targetKeyword);
                if (target == null) { return new { success = false, reason = "target_not_found", targetName = (string?)null, sourceName = (string?)null }; }

                // Source in room (fixture) or inventory
                Entity? source = null;
                if (room != null)
                {
                    source = KeywordMatcher.FindByKeyword(
                        room.Entities.Where(e => e.HasTag("fill_source") && e.Container == null), sourceKeyword);
                }
                source ??= KeywordMatcher.FindByKeyword(actor.Contents.Where(e => e.HasTag("fill_source")), sourceKeyword);
                if (source == null) { return new { success = false, reason = "source_not_found", targetName = (string?)null, sourceName = (string?)null }; }

                var (success, failReason) = _inventoryManager.FillItem(actor, target, source);
                return new
                {
                    success,
                    reason = failReason ?? "success",
                    targetName = target.Name,
                    sourceName = source.Name
                };
            })
        };
    }

    private Entity? FindEntity(string entityId)
    {
        return Guid.TryParse(entityId, out var id) ? _world.GetEntity(id) : null;
    }

    // Carried or worn by the holder. Nothing else counts as held.
    private static Entity? FindHeld(Entity holder, string itemId, out string location)
    {
        location = "inventory";
        if (!Guid.TryParse(itemId, out var id))
        {
            return null;
        }

        var carried = holder.Contents.FirstOrDefault(item => item.Id == id);
        if (carried != null)
        {
            return carried;
        }

        location = "equipped";
        return holder.Equipment.Values.FirstOrDefault(item => item.Id == id);
    }

    // Held, or loose on the floor of the holder's room: what examineItem can reach.
    private Entity? FindWithinReach(Entity holder, string itemId, out string location)
    {
        var held = FindHeld(holder, itemId, out location);
        if (held != null || holder.LocationRoomId == null || !Guid.TryParse(itemId, out var id))
        {
            return held;
        }

        location = "room";
        return _world.GetRoom(holder.LocationRoomId)?.Entities.FirstOrDefault(entity =>
            entity.Id == id
            && (entity.Type == EntityTypes.Item || entity.Type == EntityTypes.Container)
            && entity.Container == null);
    }

    // The one item report. examineItem, inspectItem, compareItems and identifyItem all
    // hand this back, so a renderer written for one reads the others.
    private object DescribeItem(Entity item, string location, object? identified)
    {
        var isContainer = item.Type == EntityTypes.Container;
        object[]? contents = null;
        if (isContainer)
        {
            contents = item.Contents
                .Select(i => (object)new { id = i.Id.ToString(), name = i.Name })
                .ToArray();
        }

        var slotName = item.GetProperty<string>(InventoryProperties.Slot);
        string? slotDisplay = null;
        if (slotName != null)
        {
            var slotDef = _slotRegistry.GetSlot(slotName);
            slotDisplay = slotDef?.Display;
        }

        var modifiers = item.GetProperty<List<StatModifier>>(InventoryProperties.Modifiers);
        object[]? modArray = null;
        if (modifiers != null)
        {
            modArray = modifiers
                .Select(m => (object)new { stat = m.Stat.ToString(), value = m.Value })
                .ToArray();
        }

        // The item's own dice through the getters combat uses. Null for anything that
        // is not a weapon. `type` is null when the item names no damage type.
        var weapon = ItemInspector.Damage(item);
        object? damage = null;
        if (weapon != null)
        {
            damage = new
            {
                dice = weapon.Dice,
                minimum = weapon.Minimum,
                maximum = weapon.Maximum,
                average = weapon.Average,
                type = weapon.Type
            };
        }

        return new
        {
            id = item.Id.ToString(),
            name = item.Name,
            slot = slotName,
            slotDisplay = slotDisplay,
            weight = item.GetProperty<int>(InventoryProperties.Weight),
            rarity = item.GetProperty<string>(ItemProperties.Rarity),
            modifiers = modArray,
            damage = damage,
            location = location,
            isContainer = isContainer,
            contents = contents,
            identified = identified
        };
    }
}
