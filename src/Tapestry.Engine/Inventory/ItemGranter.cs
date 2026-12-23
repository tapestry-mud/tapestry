using Tapestry.Engine.Items;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Inventory;

/// <summary>
/// Creates an item from a template and hands it to a holder, honoring carry weight.
/// Silent: no pickup event, so a granted item never counts as a collected one.
/// </summary>
public sealed class ItemGranter : IItemGranter
{
    private readonly ItemRegistry _items;
    private readonly World _world;

    public ItemGranter(ItemRegistry items, World world)
    {
        _items = items;
        _world = world;
    }

    public bool Exists(string templateId)
    {
        return _items.HasTemplate(templateId);
    }

    public bool WouldFit(Entity holder, string templateId)
    {
        return WouldFitAll(holder, [templateId]);
    }

    public bool WouldFitAll(Entity holder, IReadOnlyList<string> templateIds)
    {
        // Measure throwaway copies. They are never tracked, so nothing leaks.
        var weight = 0;
        foreach (var templateId in templateIds)
        {
            var sample = _items.CreateItem(templateId);
            if (sample == null)
            {
                return false;
            }
            weight += sample.GetProperty<int>(InventoryProperties.Weight);
        }

        var maxWeight = holder.GetProperty<int>(InventoryProperties.MaxCarryWeight);
        return maxWeight <= 0 || InventoryManager.GetCarryWeight(holder) + weight <= maxWeight;
    }

    public GrantOutcome Grant(Entity holder, string templateId, bool floorIfFull, out string itemName)
    {
        itemName = "";
        var item = _items.CreateItem(templateId);
        if (item == null)
        {
            return GrantOutcome.Failed;
        }
        itemName = item.Name;
        ItemProvenance.StampSource(item, ItemProvenance.Grant);

        if (Fits(holder, item))
        {
            _world.TrackEntity(item);
            holder.AddToContents(item);
            return GrantOutcome.Carried;
        }

        if (!floorIfFull)
        {
            return GrantOutcome.Failed;
        }

        _world.TrackEntity(item);
        var room = holder.LocationRoomId != null ? _world.GetRoom(holder.LocationRoomId) : null;
        if (room == null)
        {
            // Nowhere to put it down. Overloading the holder beats losing a reward.
            holder.AddToContents(item);
            return GrantOutcome.Carried;
        }

        room.AddEntity(item);
        return GrantOutcome.Floor;
    }

    private static bool Fits(Entity holder, Entity item)
    {
        var maxWeight = holder.GetProperty<int>(InventoryProperties.MaxCarryWeight);
        if (maxWeight <= 0)
        {
            return true;
        }
        var itemWeight = item.GetProperty<int>(InventoryProperties.Weight);
        return InventoryManager.GetCarryWeight(holder) + itemWeight <= maxWeight;
    }
}
