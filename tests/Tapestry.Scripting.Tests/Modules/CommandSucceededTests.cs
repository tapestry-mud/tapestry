using FluentAssertions;
using Tapestry.Engine;

namespace Tapestry.Scripting.Tests.Modules;

public class CommandSucceededTests
{
    private readonly InteractionScriptBench _bench = new();

    private const string Examine = @"
        tapestry.commands.register({
            name: 'examine',
            aliases: ['ex'],
            reportsSuccess: true,
            args: { target: { type: 'visible', required: true } },
            handler: function(actor, args) {
                if (args.target.name.indexOf('headstone') < 0) { actor.send('Nothing special.\r\n'); return; }
                actor.send('It reads: HERE LIES.\r\n');
                return true;
            }
        });";

    [Fact]
    public void ACommandThatReturnsTrue_AnnouncesItsSuccess_WithItsRealNameAndWhatItFound()
    {
        var stone = _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        _bench.Load(Examine);
        _bench.Seal();

        _bench.Type("exa stone");

        var announced = _bench.Succeeded.Should().ContainSingle().Subject;
        announced.SourceEntityId.Should().Be(_bench.Player.Id);
        announced.RoomId.Should().Be(_bench.Graves.Id);
        announced.Data["command"].Should().Be("examine", "the command's own name, not what was typed");
        ((IEnumerable<string>)announced.Data["targets"]!).Should().Equal(stone.Id.ToString());
    }

    [Fact]
    public void ACommandThatDoesNotReturnTrue_AnnouncesNothing()
    {
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:bench", "a stone bench", "bench");
        _bench.Load(Examine);
        _bench.Seal();

        _bench.Type("examine bench");
        _bench.Type("examine nothing-here");

        _bench.Heard.Should().Contain("Nothing special.");
        _bench.Succeeded.Should().BeEmpty();
    }

    [Theory]
    [InlineData("return 1;")]
    [InlineData("return 'yes';")]
    [InlineData("return {};")]
    public void OnlyTheValueTrue_Counts(string body)
    {
        _bench.Load("tapestry.commands.register({ name: 'nod', reportsSuccess: true, handler: function() { " + body + " } });");
        _bench.Seal();

        _bench.Type("nod");

        _bench.Succeeded.Should().BeEmpty();
    }

    [Fact]
    public void ACommandThatHasNotOptedIn_AnnouncesNothing_EvenWhenItReturnsTrue()
    {
        _bench.Load("tapestry.commands.register({ name: 'nod', handler: function() { return true; } });");
        _bench.Seal();

        _bench.Type("nod");

        _bench.Succeeded.Should().BeEmpty();
        _bench.Provider.GetService(typeof(CommandRegistry)).As<CommandRegistry>().Resolve("nod")!.ReportsSuccess.Should().BeFalse();
    }

    [Fact]
    public void TheRegistration_RecordsThatTheCommandReportsSuccess()
    {
        _bench.Load(Examine);
        _bench.Seal();

        _bench.Provider.GetService(typeof(CommandRegistry)).As<CommandRegistry>().Resolve("examine")!.ReportsSuccess.Should().BeTrue();
    }

    [Fact]
    public void AMobRunningTheCommand_AnnouncesNothing()
    {
        _bench.Load("tapestry.commands.register({ name: 'nod', roles: ['player', 'mob'], reportsSuccess: true, handler: function() { return true; } });");
        _bench.Seal();
        var crow = _bench.Put(_bench.Graves, EntityTypes.Npc, "village:crow", "a crow");

        _bench.Router.RouteForMob(crow.Id, "nod", _bench.Graves.Id, crow.Name);

        _bench.Succeeded.Should().BeEmpty();
    }
}
