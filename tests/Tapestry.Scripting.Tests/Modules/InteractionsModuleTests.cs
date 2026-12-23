using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;

namespace Tapestry.Scripting.Tests.Modules;

public class InteractionsModuleTests
{
    private readonly InteractionScriptBench _bench = new();

    private const string Push = "globalThis.ran = globalThis.ran || [];";

    [Fact]
    public void AScriptInteraction_RunsInItsRoom_AndIsNoCommand()
    {
        _bench.Load(Push + @"
            tapestry.interactions.register({
                verb: 'knock', room: 'village:graves',
                handler: function(actor) { globalThis.ran.push(actor.name + '@' + actor.roomId); actor.send('Knock knock.\r\n'); }
            });");
        _bench.Seal();

        _bench.Type("knock");

        _bench.Ran.Should().Be("Alice@village:graves");
        _bench.Heard.Should().Contain("Knock knock.");
        _bench.Provider.GetService(typeof(CommandRegistry)).As<CommandRegistry>().Resolve("knock").Should().BeNull();
    }

    [Fact]
    public void ElsewhereItSaysNotHere()
    {
        _bench.Load(Push + "tapestry.interactions.register({ verb: 'knock', room: 'village:orchard', handler: function() { globalThis.ran.push('x'); } });");
        _bench.Seal();

        _bench.Type("knock");

        _bench.Ran.Should().BeEmpty();
        _bench.Heard.Should().Contain(InteractionService.NotHere);
    }

    [Fact]
    public void When_DecidesWhetherItApplies_AndAStringIsItsExcuse()
    {
        _bench.Load(Push + @"
            globalThis.mood = 'no';
            tapestry.interactions.register({
                verb: 'knock', room: 'village:graves',
                when: function(actor) { return globalThis.mood === 'yes' ? true : (globalThis.mood === 'why' ? 'Nobody is listening.\r\n' : false); },
                handler: function() { globalThis.ran.push('knock'); }
            });");
        _bench.Seal();

        _bench.Type("knock");
        _bench.Ran.Should().BeEmpty();

        EsmTest.Eval(_bench.Runtime, "globalThis.mood = 'why'");
        _bench.Type("knock");
        _bench.Heard.Should().Contain("Nobody is listening.");

        EsmTest.Eval(_bench.Runtime, "globalThis.mood = 'yes'");
        _bench.Type("knock");
        _bench.Ran.Should().Be("knock");
    }

    [Fact]
    public void OnAThing_TheHandlerIsHandedThatThing()
    {
        var stone = _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        _bench.Load(Push + @"
            tapestry.interactions.register({
                verb: 'rub', item: 'village:headstone',
                handler: function(actor, target) { globalThis.ran.push(target.id + '/' + target.name + '/' + target.templateId); }
            });");
        _bench.Seal();

        _bench.Type("rub stone");

        _bench.Ran.Should().Be(stone.Id + "/a weathered headstone/village:headstone");
    }

    [Fact]
    public void ItCanWatchACommand_AndRunsAfterThatCommandSucceeds()
    {
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:bench", "a stone bench", "bench");
        _bench.Load(Push + @"
            tapestry.commands.register({
                name: 'examine', reportsSuccess: true,
                args: { target: { type: 'visible', required: true } },
                handler: function(actor, args) { globalThis.ran.push('examine'); return true; }
            });
            tapestry.interactions.register({
                command: 'examine', item: 'village:headstone',
                handler: function() { globalThis.ran.push('noticed'); }
            });");
        _bench.Seal();

        _bench.Type("examine bench");
        _bench.Type("exa headstone");

        _bench.Ran.Should().Be("examine,examine,noticed");
    }

    [Fact]
    public void ListFor_GivesWhatCanBeDoneHere_AndNeverAHiddenOne()
    {
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone", "headstone");
        _bench.Load(@"
            tapestry.interactions.register({ verb: 'rub', item: 'village:headstone', handler: function() {} });
            tapestry.interactions.register({ verb: 'pick apples', room: 'village:graves', handler: function() {} });
            tapestry.interactions.register({ verb: 'slide bolt', room: 'village:graves', hint: 'never', handler: function() {} });
            tapestry.interactions.register({ verb: 'ring bell', room: 'village:graves', when: function() { return false; }, handler: function() {} });
            tapestry.interactions.register({ verb: 'climb tree', room: 'village:orchard', handler: function() {} });");
        _bench.Seal();

        var listed = EsmTest.Eval(_bench.Runtime,
            $"tapestry.interactions.listFor('{_bench.Player.Id}').map(a => a.command + '|' + a.on + '|' + a.kind).join(';')");

        listed.Should().Be("rub headstone|a weathered headstone|item;pick apples|null|room");
    }

    [Fact]
    public void ListFor_SaysWhichQuestAnActionBelongsTo_AndLeavesTheRestUnmarked()
    {
        _bench.Load("tapestry.interactions.register({ verb: 'pet dog', room: 'village:graves', handler: function() {} });");
        _bench.Seal();
        _bench.Provider.GetService(typeof(InteractionRegistry)).As<InteractionRegistry>().Register(new Interaction
        {
            Name = "pies", Owner = "village", Verb = "pick apples", Place = InteractionPlace.Room, PlaceId = "village:graves",
            QuestId = "village:pies", QuestName = "Pie", QuestRole = "objective",
            Check = (_, _) => InteractionCheck.Live, Run = (_, _) => { },
        });

        var listed = EsmTest.Eval(_bench.Runtime,
            $"tapestry.interactions.listFor('{_bench.Player.Id}').map(a => [a.command, a.questId, a.questRole, a.questName].join('|')).join(';')");

        listed.Should().Be("pet dog|||;pick apples|village:pies|objective|Pie");
    }

    [Fact]
    public void Pace_IsReadFromTheScript_AndABadOneIsRefused()
    {
        _bench.Load("tapestry.interactions.register({ verb: 'pick apples', room: 'village:graves', pace: 'calm', handler: function() {} });");
        _bench.Seal();

        _bench.Provider.GetService(typeof(InteractionRegistry)).As<InteractionRegistry>().All.Single().Pace.Should().Be(InteractionPace.Calm);

        var bad = () => new InteractionScriptBench().Load(
            "tapestry.interactions.register({ verb: 'pick apples', room: 'village:graves', pace: 'slow', handler: function() {} });");
        bad.Should().Throw<Exception>().Where(e => e.ToString().Contains("pace"));
    }

    [Theory]
    [InlineData("{ room: 'village:graves', handler: function() {} }", "verb or a command")]
    [InlineData("{ verb: 'knock', handler: function() {} }", "room, an npc or an item")]
    [InlineData("{ verb: 'knock', room: 'a', npc: 'b', handler: function() {} }", "room, an npc or an item")]
    [InlineData("{ verb: 'knock', room: 'village:graves' }", "handler")]
    [InlineData("{ verb: 'knock', room: 'village:graves', hint: 'sometimes', handler: function() {} }", "hint")]
    public void ABadRegistration_IsRefusedWhereItIsWritten(string definition, string says)
    {
        var bad = () => _bench.Load("tapestry.interactions.register(" + definition + ");");

        bad.Should().Throw<Exception>().Where(e => e.ToString().Contains(says));
    }

    [Fact]
    public void TwoPacks_RegisterTheSameVerb_WithoutASealError()
    {
        _bench.Load(Push + "tapestry.interactions.register({ verb: 'knock', room: 'village:graves', handler: function() { globalThis.ran.push('village'); } });", "village");
        _bench.Load(Push + "tapestry.interactions.register({ verb: 'knock', room: 'village:orchard', handler: function() { globalThis.ran.push('harbor'); } });", "harbor");

        _bench.Seal();
        _bench.Type("knock");

        _bench.Ran.Should().Be("village");
        _bench.Policy.GetRegistrations("interaction").Should().HaveCount(2);
    }

    [Fact]
    public void AScriptInteraction_CarriesItsPacksLeniency_AndSaysItCameFromAScript()
    {
        _bench.Provider.GetService(typeof(PackContext)).As<PackContext>().LenientPacks.Add("loose");
        _bench.Load("tapestry.interactions.register({ verb: 'knock', room: 'village:graves', handler: function() {} });", pack: "loose");
        _bench.Load("tapestry.interactions.register({ verb: 'tap', room: 'village:graves', handler: function() {} });");
        _bench.Seal();

        var all = _bench.Provider.GetService(typeof(InteractionRegistry)).As<InteractionRegistry>().All;
        all.Single(a => a.Verb == "knock").Lenient.Should().BeTrue();
        all.Single(a => a.Verb == "tap").Lenient.Should().BeFalse();
        all.Should().OnlyContain(a => a.Source == "script");
    }

    [Fact]
    public void AWhenLine_EndsItsLine_EvenIfTheScriptForgot()
    {
        _bench.Load("tapestry.interactions.register({ verb: 'knock', room: 'village:graves', when: function() { return 'The door is gone.'; }, handler: function() {} });");
        _bench.Seal();

        _bench.Type("knock");

        _bench.Heard.Should().Contain("The door is gone.\r\n");
    }

    [Fact]
    public void AVerbWithNoWords_IsALocatedScriptError()
    {
        var load = () => _bench.Load("tapestry.interactions.register({ verb: '?', room: 'village:graves', handler: function() {} });");

        load.Should().Throw<Exception>().Which.ToString().Should().Contain("has no words");
    }
}
