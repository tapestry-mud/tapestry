using FluentAssertions;
using Tapestry.Engine.Interactions;

namespace Tapestry.Engine.Tests.Interactions;

public class CommandRouterInteractionTests
{
    [Fact]
    public void ARecovery_IsListed_ButStillWaitsBehindSomethingNeverDone()
    {
        _bench.Add("lost", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples", check: _ => InteractionCheck.Recover);
        _bench.Add("seen", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone", check: _ => InteractionCheck.Again);

        _bench.Service.ListFor(_bench.Player).Select(l => l.Command).Should().Equal(["pick apples"], "a plain repeat is not worth listing");
        _bench.Service.ListFor(_bench.Player).Single().QuestRole.Should().BeNull("no quest declared it, so it is not marked");

        _bench.Add("fresh", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples");
        _bench.Type("pick apples");

        _bench.Ran.Should().Equal(["fresh"], "one input, one effect, and the one never done goes first");
    }

    [Fact]
    public void ABareVerb_AtARecovery_AsksWhat()
    {
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub", check: _ => InteractionCheck.Recover);

        _bench.Type("rub");

        _bench.Heard.Should().Contain("Rub what?\r\n");
    }

    private readonly InteractionBench _bench = new();
    private readonly List<string> _commandsRun = new();

    private void Command(string keyword, string[]? aliases = null, string[]? roles = null)
    {
        _bench.Commands.Register(keyword, ctx => _commandsRun.Add(keyword + ":" + string.Join(" ", ctx.RawArgs)),
            aliases: aliases, packName: "core", roles: roles);
    }

    [Fact]
    public void AnInteractionThatApplies_Runs_AndNoCommandDoes()
    {
        Command("pick");
        _bench.Add("apples", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples");

        _bench.Type("pick apples");

        _bench.Ran.Should().Equal("apples");
        _commandsRun.Should().BeEmpty();
    }

    [Fact]
    public void TheSameWord_GoesToTheCommand_WhenThePhraseOrThePlaceIsNotTheInteractions()
    {
        Command("pick");
        _bench.Add("apples", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples");

        _bench.Type("pick lock");
        _bench.WalkTo(_bench.Orchard);
        _bench.Type("pick apples");

        _bench.Ran.Should().BeEmpty();
        _commandsRun.Should().Equal("pick:lock", "pick:apples");
    }

    [Fact]
    public void AnInteractionThatDoesNotApply_LeavesTheCommandToRun()
    {
        Command("pick");
        _bench.Add("apples", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples",
            check: _ => InteractionCheck.Say("The apples are not ripe."));

        _bench.Type("pick apples");

        _commandsRun.Should().Equal("pick:apples");
        _bench.Heard.Should().NotContain("not ripe", "a real command answers before an interaction's excuse");
    }

    [Fact]
    public void WithNoCommand_AnInteractionThatDoesNotApply_SaysItsLine()
    {
        _bench.Add("apples", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples",
            check: _ => InteractionCheck.Say("The apples are not ripe."));

        _bench.Type("pick apples");

        _bench.Heard.Should().Contain("The apples are not ripe.").And.NotContain("Huh?");
        _bench.BadInput.GetEntries().Should().BeEmpty();
    }

    [Fact]
    public void AKnownVerb_InTheWrongPlace_SaysSo_AndIsNotLoggedAsBadInput()
    {
        _bench.Add("apples", InteractionPlace.Room, _bench.Orchard.Id, verb: "pick apples");

        _bench.Type("pick apples");

        _bench.Heard.Should().Contain(InteractionService.NotHere).And.NotContain("Huh?");
        _bench.BadInput.GetEntries().Should().BeEmpty();
    }

    [Fact]
    public void AnUnknownWord_IsStillHuh_AndStillLogged()
    {
        _bench.Add("apples", InteractionPlace.Room, _bench.Orchard.Id, verb: "pick apples");

        _bench.Type("xyzzy");

        _bench.Heard.Should().Contain("Huh?");
        _bench.BadInput.GetEntries().Should().ContainSingle().Which.Verb.Should().Be("xyzzy");
    }

    [Fact]
    public void WithNoInteractionsAnywhere_ACommandRoutesExactlyAsBefore()
    {
        Command("say", aliases: ["'"]);

        _bench.Type("say hello there");
        _bench.Type("sa again");
        _bench.Type("'quoted");

        _commandsRun.Should().Equal("say:hello there", "say:again", "say:quoted");
        _bench.Heard.Should().BeEmpty();
    }

    [Fact]
    public void OneInput_RunsOneInteraction_EvenWhenSeveralApply()
    {
        _bench.Add("first", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");
        _bench.Add("second", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");

        _bench.Type("rub stone");

        _bench.Ran.Should().Equal("first");
    }

    [Fact]
    public void TheFirstInOrderThatApplies_IsTheOneThatRuns()
    {
        _bench.Add("spent", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone", check: _ => InteractionCheck.None);
        _bench.Add("ready", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");

        _bench.Type("rub stone");

        _bench.Ran.Should().Equal("ready");
    }

    [Fact]
    public void AnAbbreviatedInteraction_YieldsToACommandsExactWord_ButNotToACommandsPrefix()
    {
        Command("train");
        Command("tell", aliases: ["t"]);
        _bench.Add("track", InteractionPlace.Room, _bench.Graves.Id, verb: "track");

        _bench.Type("t");
        _bench.Type("tr");
        _bench.Type("track");

        _commandsRun.Should().Equal("tell:");
        _bench.Ran.Should().Equal("track", "track");
    }

    [Fact]
    public void AWholeVerb_BeatsACommandOfTheSameWord()
    {
        Command("track");
        _bench.Add("trail", InteractionPlace.Room, _bench.Graves.Id, verb: "track");

        _bench.Type("track");

        _bench.Ran.Should().Equal("trail");
        _commandsRun.Should().BeEmpty();
    }

    [Fact]
    public void AnAdminCommand_StaysHiddenFromAPlayer_AndTheInteractionStillAnswers()
    {
        Command("purge", roles: ["admin"]);
        _bench.Add("rope", InteractionPlace.Room, _bench.Graves.Id, verb: "pull rope",
            check: _ => InteractionCheck.Say("The rope is frozen."));

        _bench.Type("pu rope");

        _commandsRun.Should().BeEmpty();
        _bench.Heard.Should().Contain("The rope is frozen.");
    }

    [Fact]
    public void EachCommandInAChain_IsRoutedOnItsOwn()
    {
        Command("say");
        _bench.Add("stone", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");

        _bench.Type("say hi;rub stone;say bye");

        _commandsRun.Should().Equal("say:hi", "say:bye");
        _bench.Ran.Should().Equal("stone");
    }

    [Fact]
    public void AMob_NeverReachesAnInteraction()
    {
        _bench.Add("stone", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");
        var crow = _bench.Put(_bench.Graves, EntityTypes.Npc, "village:crow", "a crow");

        _bench.Router.RouteForMob(crow.Id, "rub stone", _bench.Graves.Id, crow.Name);

        _bench.Ran.Should().BeEmpty();
    }

    [Fact]
    public void AnInteractionOnAThing_IsHandedThatThing()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");

        _bench.Type("rub stone");

        _bench.Ran.Should().Equal("rub>a weathered headstone");
    }

    [Fact]
    public void ACalmInteraction_IsRefusedInAFight_AndTheInputGoesNoFurther()
    {
        var fighting = true;
        var bench = new InteractionBench(inCombat: _ => fighting);
        var ran = new List<string>();
        bench.Commands.Register("pick", _ => ran.Add("command"), packName: "core");
        bench.Add("apples", InteractionPlace.Room, bench.Graves.Id, verb: "pick apples", pace: InteractionPace.Calm);

        bench.Type("pick apples");

        bench.Ran.Should().BeEmpty();
        ran.Should().BeEmpty("the player meant the apples, not the command");
        bench.Heard.Should().Contain(InteractionService.NotWhileFighting);

        fighting = false;
        bench.Type("pick apples");
        bench.Ran.Should().Equal("apples");
    }

    [Fact]
    public void AFreeInteraction_RunsInAFight()
    {
        var bench = new InteractionBench(inCombat: _ => true);
        bench.Add("knock", InteractionPlace.Room, bench.Graves.Id, verb: "knock");

        bench.Type("knock");

        bench.Ran.Should().Equal("knock");
    }

    [Fact]
    public void ABattleInteraction_IsHeldWhileASwellIsOpen_LikeABattleCommand()
    {
        var swell = true;
        var bench = new InteractionBench(inSwell: _ => swell, inCombat: _ => true);
        bench.Add("haul", InteractionPlace.Room, bench.Graves.Id, verb: "haul rope", pace: InteractionPace.Battle);

        bench.Type("haul rope");

        bench.Ran.Should().BeEmpty();
        bench.Heard.Should().Contain(InteractionService.SwellOpen);

        swell = false;
        bench.Type("haul rope");
        bench.Ran.Should().Equal(["haul"], "a battle interaction still runs in an ordinary fight");
    }

    [Fact]
    public void AFreeInteraction_RunsWhileASwellIsOpen()
    {
        var bench = new InteractionBench(inSwell: _ => true, inCombat: _ => true);
        bench.Add("knock", InteractionPlace.Room, bench.Graves.Id, verb: "knock");

        bench.Type("knock");

        bench.Ran.Should().Equal("knock");
    }

    [Fact]
    public void AnAdminsOwnCommandWord_GoesToTheCommandForAnAdmin_AndToTheInteractionForAPlayer()
    {
        Command("pu", roles: ["admin"]);
        _bench.Add("rope", InteractionPlace.Room, _bench.Graves.Id, verb: "pull rope");

        _bench.Type("pu rope");
        _bench.Ran.Should().Equal(["rope"], "to a player there is no PU command, so the abbreviation is theirs");
        _commandsRun.Should().BeEmpty();

        _bench.Player.AddRole("admin");
        _bench.Type("pu rope");
        _commandsRun.Should().Equal("pu:rope");
        _bench.Ran.Should().HaveCount(1, "an abbreviation never beats a command's own word");
    }

    [Fact]
    public void AVerbAlone_AtTheThing_AsksWhat()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");

        _bench.Type("rub");

        _bench.Ran.Should().BeEmpty();
        _bench.Heard.Should().Contain("Rub what?\r\n").And.NotContain(InteractionService.NotHere);
    }

    [Fact]
    public void AVerbAlone_AsksNothing_WhenItWouldDoNothingForThisPlayer()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub", check: _ => InteractionCheck.None);
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");

        _bench.Type("rub");

        _bench.Heard.Should().Contain(InteractionService.NotHere).And.NotContain("what?");
    }

    [Fact]
    public void AKnownVerb_WithAStopAfterIt_IsStillKnown()
    {
        _bench.Add("track", InteractionPlace.Room, _bench.Orchard.Id, verb: "track");

        _bench.Type("track.");

        _bench.Heard.Should().Contain(InteractionService.NotHere);
        _bench.BadInput.GetEntries().Should().BeEmpty();
    }
}
