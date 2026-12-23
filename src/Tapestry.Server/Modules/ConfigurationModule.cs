using Tapestry.Contracts;
using Tapestry.Data;
using Tapestry.Engine;
using Tapestry.Engine.Persistence;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Containers;
using Tapestry.Engine.Economy;
using Tapestry.Engine.Flow;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Progression;
using Tapestry.Engine.Prompt;
using Tapestry.Engine.Rest;
using Tapestry.Engine.Tags;
using Tapestry.Engine.Training;

namespace Tapestry.Server.Modules;

public class ConfigurationModule : IGameModule
{
    private readonly ServerConfig _config;
    private readonly TrainingConfig _trainingConfig;
    private readonly EconomyConfig _economyConfig;
    private readonly PropertyRegistry _propertyRegistry;
    private readonly TagRegistry _tagRegistry;
    private readonly FlowEngine _flowEngine;

    public string Name => "Configuration";

    public ConfigurationModule(
        ServerConfig config,
        TrainingConfig trainingConfig,
        EconomyConfig economyConfig,
        PropertyRegistry propertyRegistry,
        TagRegistry tagRegistry,
        FlowEngine flowEngine)
    {
        _config = config;
        _trainingConfig = trainingConfig;
        _economyConfig = economyConfig;
        _propertyRegistry = propertyRegistry;
        _tagRegistry = tagRegistry;
        _flowEngine = flowEngine;
    }

    public void Configure()
    {
        _trainingConfig.Configure(
            _config.Training.RequireSafeRoomForStats,
            _config.Training.TrainableStats,
            _config.Training.CatchUpBoost);

        // Where a brand-new character wakes up. Unset, this is the core recall room, whose
        // description is written to engine builders ("use the `link` command..."), so a world
        // that ships its own opening room must claim this or every fresh player reads that
        // copy before anything else.
        _flowEngine.DefaultSpawnRoomId = _config.Game.SpawnRoom;
        _flowEngine.LookOnCreation = _config.Game.LookOnCreation;

        _economyConfig.Configure(
            _config.Economy.ShopBuyMarkup,
            _config.Economy.ShopSellDiscount);

        CommonProperties.Register(_propertyRegistry);
        RoomProperties.Register(_propertyRegistry);
        CombatProperties.Register(_propertyRegistry);
        InventoryProperties.Register(_propertyRegistry);
        ItemProperties.Register(_propertyRegistry);
        MobProperties.Register(_propertyRegistry);
        ProgressionProperties.Register(_propertyRegistry);
        PromptProperties.Register(_propertyRegistry);
        AbilityProperties.Register(_propertyRegistry);
        TrainingProperties.Register(_propertyRegistry);
        CurrencyProperties.Register(_propertyRegistry);
        ConsumableProperties.Register(_propertyRegistry);
        ContainerProperties.Register(_propertyRegistry);
        RestProperties.Register(_propertyRegistry);

        EngineTags.Register(_tagRegistry);
    }
}
