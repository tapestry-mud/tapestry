using Tapestry.Engine.Persistence;
using Tapestry.Engine;

namespace Tapestry.Engine.Items;

public static class ItemProperties
{
    public const string Rarity = "rarity";
    public const string Essence = "essence";
    public const string DistributedFrom = "distributed_from";

    /// <summary>
    /// Lines an author writes about an item that looking at it does not show and
    /// identifying it does. Plain sentences, shown as written.
    /// </summary>
    public const string Identify = "identify";

    public static void Register(PropertyRegistry registry)
    {
        registry.RegisterEngineProperty(ItemProvenance.Property,
            "Where this item instance came from and who first took it. Written by the engine only; see ItemProvenance.",
            PropertyValueType.MapString, appliesTo: new[] { EntityTypes.Item, EntityTypes.Container });
        registry.RegisterEngineProperty(Rarity, "Item rarity tier", PropertyValueType.String, appliesTo: new[] { EntityTypes.Item });
        registry.RegisterEngineProperty(Essence, "Magical essence type", PropertyValueType.String, appliesTo: new[] { EntityTypes.Item });
        registry.RegisterEngineProperty(Identify,
            "Lines revealed when the item is identified, shown as written",
            PropertyValueType.ListString, appliesTo: new[] { EntityTypes.Item, EntityTypes.Container });
        registry.RegisterEngineProperty(DistributedFrom, "Template id this distributed item instance was spawned from; used for replenish top-up counting", PropertyValueType.String, appliesTo: new[] { EntityTypes.Item }, settable: false);
    }
}
