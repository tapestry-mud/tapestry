using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Consumables;
using Tapestry.Engine.Stats;
using Tapestry.Scripting;

namespace Tapestry.Scripting.Tests.Modules;

/// <summary>
/// What a pack needs from the engine to apply an instant consumable effect such as a
/// healing draught: the item's `effect_data` on the item.consumed event, readable by a
/// key held in a variable, and vitals it can read before and after to say how much
/// really went in. The core pack's handler has this shape.
/// </summary>
public class ConsumedEffectDataTests
{
    private const string Handler = """
        tapestry.events.on('item.consumed', function(evt) {
            var amountKey = 'heal_hp';
            var amount = Math.floor(Number(evt.data.effectData[amountKey]));
            var entityId = evt.data.entityId;
            var before = Number(tapestry.stats.get(entityId).hp);
            tapestry.stats.addVital(entityId, 'hp', amount);
            var after = Number(tapestry.stats.get(entityId).hp);
            tapestry.world.setProperty(entityId, 'test_amount', amount);
            tapestry.world.setProperty(entityId, 'test_restored', after - before);
        });
    """;

    public static TheoryData<object> AuthoredAmounts => new() { 25, "25" };

    [Theory]
    [MemberData(nameof(AuthoredAmounts))]
    public void AScriptReadsTheAmountByKey_AndMeasuresWhatTheVitalTook(object authoredAmount)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        var provider = services.BuildServiceProvider();
        var rt = provider.GetRequiredService<JintRuntime>();
        var world = provider.GetRequiredService<World>();
        rt.Initialize();

        var drinker = new Entity("player", "Drinker");
        world.TrackEntity(drinker);
        drinker.Stats.BaseMaxHp = 100;
        drinker.Stats.Invalidate();
        provider.GetRequiredService<VitalsService>().Set(drinker, VitalKind.Hp, 90, "test");

        // effect_data the way the content loader stores it: an untyped map.
        var draught = new Entity("item", "a draught");
        draught.SetProperty(ConsumableProperties.ConsumeMethod, "quaff");
        draught.SetProperty(ConsumableProperties.EffectId, "core:instant-heal");
        draught.SetProperty(ConsumableProperties.EffectData, new Dictionary<string, object?> { ["heal_hp"] = authoredAmount });
        world.TrackEntity(draught);
        drinker.AddToContents(draught);

        EsmTest.Load(rt, "@tapestry/core", Handler);

        var result = provider.GetRequiredService<ConsumableService>().Consume(drinker.Id, draught.Id);

        result.Success.Should().BeTrue();
        drinker.Stats.Hp.Should().Be(100);
        Convert.ToInt32(drinker.GetProperty<object>("test_amount")).Should().Be(25);
        Convert.ToInt32(drinker.GetProperty<object>("test_restored")).Should().Be(10);
    }
}
