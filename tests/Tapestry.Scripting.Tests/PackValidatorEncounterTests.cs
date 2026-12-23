using Microsoft.Extensions.Logging.Abstractions;
using Tapestry.Engine;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Distribution;
using Tapestry.Engine.Inventory;
using Tapestry.Engine.Items;
using Tapestry.Engine.Mobs;
using Tapestry.Engine.Persistence;
using Tapestry.Engine.Tags;
using Tapestry.Scripting;
using Tapestry.Scripting.Interop;
using Tapestry.Shared;

namespace Tapestry.Scripting.Tests;

public class PackValidatorEncounterTests
{
    private static PackValidator ValidatorFor(string? encounter)
    {
        var world = new World();
        var items = new ItemRegistry();
        var spawner = new SpawnManager(world, new EventBus(), new LootTableResolver(), items);
        var template = new MobTemplate { Id = "village:dummy", Name = "a practice dummy" };
        if (encounter != null)
        {
            template.Properties["encounter"] = encounter;
        }
        spawner.RegisterTemplate(template);

        var properties = new PropertyRegistry();
        CommonProperties.Register(properties);
        InventoryProperties.Register(properties);
        MobProperties.Register(properties);
        return new PackValidator(
            spawner,
            items,
            world,
            NullLogger<PackValidator>.Instance,
            new AbilityRegistry(),
            new CommandRegistry(),
            new TagRegistry(),
            new NoPacks(),
            properties,
            new PackDependencyGraph());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("drill")]
    public void AKnownEncounter_OrNone_Boots(string? encounter)
    {
        ValidatorFor(encounter).Validate();
    }

    [Fact]
    public void AMisspelledEncounter_StopsTheBoot_BecauseItWouldBeARealFight()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ValidatorFor("dril").Validate());

        Assert.Contains("village:dummy", error.Message);
        Assert.Contains("dril", error.Message);
        Assert.Contains("drill", error.Message);
    }
}

file sealed class NoPacks : IPackManifestProvider
{
    public IReadOnlyList<PackManifest> LoadedPacks => new List<PackManifest>();
}
