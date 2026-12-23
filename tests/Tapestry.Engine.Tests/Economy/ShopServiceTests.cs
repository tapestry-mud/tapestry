using Tapestry.Engine.Economy;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;

namespace Tapestry.Engine.Tests.Economy;

public class ShopServiceTests
{
    private World _world = null!;
    private EventBus _eventBus = null!;
    private EconomyConfig _economyConfig = null!;
    private CurrencyService _currency = null!;
    private ItemRegistry _itemRegistry = null!;
    private EquipmentManager _equipmentManager = null!;
    private ShopService _shop = null!;

    private void Setup()
    {
        _world = new World();
        _eventBus = new EventBus();
        _economyConfig = new EconomyConfig();
        _economyConfig.Configure(1.2, 0.5);
        _currency = new CurrencyService(_world, _eventBus);
        _itemRegistry = new ItemRegistry();
        _equipmentManager = new EquipmentManager(new SlotRegistry(), _eventBus);
        _shop = new ShopService(_world, _eventBus, _currency, _economyConfig, _itemRegistry, _equipmentManager);

        _itemRegistry.Register(new ItemTemplate
        {
            Id = "core:short-sword",
            Name = "a short sword",
            Type = "item",
            Properties = { ["value"] = 50 }
        });
        _itemRegistry.Register(new ItemTemplate
        {
            Id = "core:leather-cap",
            Name = "a leather cap",
            Type = "item",
            Properties = { ["value"] = 5 }
        });
    }

    private Entity CreateShopkeeper(double? markupOverride = null, double? discountOverride = null)
    {
        var npc = new Entity("npc", "the test vendor");
        npc.AddTag(ShopProperties.ShopTag);
        npc.ShopConfig = new ShopConfig(
            new List<string> { "core:short-sword", "core:leather-cap" },
            markupOverride ?? 0.0,
            discountOverride ?? 0.0
        );
        _world.TrackEntity(npc);
        return npc;
    }

    private Entity CreatePlayer(int startGold = 0)
    {
        var p = new Entity("player", "TestPlayer");
        p.SetProperty(CurrencyProperties.Gold, startGold);
        _world.TrackEntity(p);
        return p;
    }

    [Fact]
    public void IsShop_ReturnsTrueForShopTaggedEntity()
    {
        Setup();
        var npc = CreateShopkeeper();
        Assert.True(_shop.IsShop(npc));
    }

    [Fact]
    public void IsShop_ReturnsFalseForNonShopEntity()
    {
        Setup();
        var npc = new Entity("npc", "a guard");
        _world.TrackEntity(npc);
        Assert.False(_shop.IsShop(npc));
    }

    [Fact]
    public void ComputeBuyPrice_UsesPerShopOverride_WhenPresent()
    {
        Setup();
        var npc = CreateShopkeeper(markupOverride: 1.4);
        var price = _shop.ComputeBuyPrice(npc, 100);
        Assert.Equal(140, price);
    }

    [Fact]
    public void ComputeBuyPrice_FallsBackToServerDefault_WhenNoOverride()
    {
        Setup();
        var npc = CreateShopkeeper();
        var price = _shop.ComputeBuyPrice(npc, 100);
        Assert.Equal(120, price);
    }

    [Fact]
    public void ComputeSellPrice_UsesPerShopOverride_WhenPresent()
    {
        Setup();
        var npc = CreateShopkeeper(discountOverride: 0.4);
        var price = _shop.ComputeSellPrice(npc, 100);
        Assert.Equal(40, price);
    }

    [Fact]
    public void Buy_ReturnsInsufficientGold_WhenPlayerCannotAfford()
    {
        Setup();
        var player = CreatePlayer(startGold: 0);
        var npc = CreateShopkeeper();
        var result = _shop.Buy(player, npc, "short-sword");
        Assert.Equal(ShopReason.InsufficientGold, result.Reason);
    }

    [Fact]
    public void OfferAndSale_UseKeywordsAndRejectAmbiguousOrStaleSelections()
    {
        Setup();
        var player = CreatePlayer();
        var npc = CreateShopkeeper();
        var sword = _itemRegistry.CreateItem("core:short-sword")!;
        sword.AddKeyword("blade");
        player.AddToContents(sword);
        Assert.Equal(25, _shop.Value(player, npc, "blade").Price);
        Assert.Equal(25, _shop.Value(player, npc, "sword").Price);
        var other = _itemRegistry.CreateItem("core:short-sword")!;
        player.AddToContents(other);
        Assert.Equal(ShopReason.AmbiguousItem, _shop.Sell(player, npc, "sword").Reason);
        Assert.Equal(ShopReason.Ok, _shop.Sell(player, npc, other.Id.ToString()).Reason);
        Assert.Equal(ShopReason.ItemNotInInventory, _shop.Sell(player, npc, other.Id.ToString()).Reason);
        Assert.Same(sword, Assert.Single(player.Contents));
    }

    [Fact]
    public void Sell_RejectsNoSellItem()
    {
        Setup();
        var player = CreatePlayer(startGold: 0);
        var npc = CreateShopkeeper();
        var item = new Entity("item", "a cursed ring");
        item.AddTag(CurrencyProperties.NoSellTag);
        item.SetProperty(CurrencyProperties.Value, 50);
        player.AddToContents(item);
        _world.TrackEntity(item);

        var result = _shop.Sell(player, npc, "cursed ring");
        Assert.Equal(ShopReason.ItemIsNoSell, result.Reason);
    }

    [Fact]
    public void Sell_RejectsZeroValueItem()
    {
        Setup();
        var player = CreatePlayer();
        var npc = CreateShopkeeper();
        var item = new Entity("item", "a pebble");
        item.SetProperty(CurrencyProperties.Value, 0);
        player.AddToContents(item);
        _world.TrackEntity(item);

        var result = _shop.Sell(player, npc, "pebble");
        Assert.Equal(ShopReason.ItemValueZero, result.Reason);
    }

    [Fact]
    public void ABoughtItem_RemembersTheShopkeeper()
    {
        Setup();
        var player = CreatePlayer(startGold: 500);
        var npc = CreateShopkeeper();
        npc.SetProperty(CommonProperties.TemplateId, "core:vendor");

        var result = _shop.Buy(player, npc, "short-sword");

        Assert.Equal(ShopReason.Ok, result.Reason);
        var record = ItemProvenance.Read(player.Contents.Single());
        Assert.Equal(ItemProvenance.Shop, record.SourceKind);
        Assert.Equal("core:vendor", record.SourceId);
    }
}
