using FluentAssertions;
using Tapestry.Engine.Interactions;

namespace Tapestry.Engine.Tests.Interactions;

public class InteractionReachTests
{
    private readonly InteractionBench _bench = new();

    private IReadOnlyList<string> Found(string input)
    {
        return _bench.Service.Find(_bench.Player, input.Split(' '))
            .Select(match => match.Interaction.Name)
            .ToList();
    }

    [Fact]
    public void ARoomInteraction_IsInReach_OnlyInItsRoom()
    {
        _bench.Add("pick", InteractionPlace.Room, _bench.Orchard.Id, verb: "pick apples");

        Found("pick apples").Should().BeEmpty("the player is at the graves");

        _bench.WalkTo(_bench.Orchard);
        Found("pick apples").Should().Equal("pick");
    }

    [Fact]
    public void AnNpcInteraction_IsInReach_WhileThatNpcIsInTheRoom()
    {
        _bench.Add("lift", InteractionPlace.Npc, "village:miller", verb: "lift sack");

        Found("lift sack").Should().BeEmpty();

        _bench.Put(_bench.Graves, EntityTypes.Npc, "village:miller", "Merrin the miller", "merrin", "miller");
        Found("lift sack").Should().Equal("lift");
    }

    [Fact]
    public void AnItemInteraction_IsInReach_OnTheFloorOrInThePack()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub stone");
        Found("rub stone").Should().BeEmpty();

        var stone = _bench.Put(_bench.Orchard, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        Found("rub stone").Should().BeEmpty("the stone is in another room");

        _bench.Orchard.RemoveEntity(stone);
        _bench.Player.AddToContents(stone);
        Found("rub stone").Should().Equal("rub");
    }

    [Fact]
    public void AVerbAlone_OnAThing_TakesItsNounFromThatThingsKeywords()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone", "headstone");

        Found("rub stone").Should().Equal("rub");
        Found("rub headstone").Should().Equal("rub");
        Found("rub weathered").Should().Equal(["rub"], "a word of its name finds it, as for any command");
        Found("rub bread").Should().BeEmpty();
        Found("rub").Should().BeEmpty("a verb on a thing needs the thing named");
    }

    [Fact]
    public void AnOrdinal_PicksAmongThingsOfTheSameKind()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        var second = _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a leaning headstone", "stone");

        var match = _bench.Service.Find(_bench.Player, ["rub", "2.stone"]).Single();

        match.Target.Should().BeSameAs(second);
        Found("rub 3.stone").Should().BeEmpty();
    }

    [Fact]
    public void AWholePhrase_MatchesWordForWord_AndNothingElse()
    {
        _bench.Add("pick", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples");

        Found("pick apples").Should().Equal("pick");
        Found("pick").Should().BeEmpty();
        Found("pick apples now").Should().BeEmpty();
        Found("pick pears").Should().BeEmpty();
    }

    [Fact]
    public void EachWord_MayBeAbbreviated_AndTheMatchSaysWhetherTheVerbWasWhole()
    {
        _bench.Add("pick", InteractionPlace.Room, _bench.Graves.Id, verb: "pick apples");

        _bench.Service.Find(_bench.Player, ["pick", "app"]).Single().ExactVerb.Should().BeTrue();
        _bench.Service.Find(_bench.Player, ["pi", "apples"]).Single().ExactVerb.Should().BeFalse();
        Found("pi app").Should().Equal("pick");
        Found("pix apples").Should().BeEmpty();
    }

    [Fact]
    public void TypingIsNotCaseSensitive_AndATrailingStopIsIgnored()
    {
        _bench.Add("pick", InteractionPlace.Room, _bench.Graves.Id, verb: "Pick  Apples");

        Found("PICK Apples.").Should().Equal("pick");
    }

    [Fact]
    public void TwoPacks_CanUseTheSameVerb_InDifferentPlaces()
    {
        _bench.Add("village-rub", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone", owner: "village");
        _bench.Add("harbor-rub", InteractionPlace.Room, _bench.Orchard.Id, verb: "rub stone", owner: "harbor");

        Found("rub stone").Should().Equal("village-rub");

        _bench.WalkTo(_bench.Orchard);
        Found("rub stone").Should().Equal("harbor-rub");
    }

    [Fact]
    public void Matches_ComeInOneFixedOrder()
    {
        // What the player holds, then what lies in the room, then who stands in it, then the
        // room itself. Within one of those, the higher priority, then the earlier registered.
        _bench.Add("room", InteractionPlace.Room, _bench.Graves.Id, verb: "rub stone");
        _bench.Add("npc", InteractionPlace.Npc, "village:mason", verb: "rub stone");
        _bench.Add("floor", InteractionPlace.Item, "village:headstone", verb: "rub stone");
        _bench.Add("held-late", InteractionPlace.Item, "village:pebble", verb: "rub stone");
        _bench.Add("held-urgent", InteractionPlace.Item, "village:pebble", verb: "rub stone", priority: 5);
        _bench.Put(_bench.Graves, EntityTypes.Npc, "village:mason", "a mason");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a headstone");
        _bench.Carry("village:pebble", "a pebble");

        Found("rub stone").Should().Equal("held-urgent", "held-late", "floor", "npc", "room");
    }

    [Fact]
    public void AWholeVerb_SortsAheadOfAnAbbreviatedOne()
    {
        _bench.Add("part", InteractionPlace.Room, _bench.Graves.Id, verb: "part flowers", priority: 9);
        _bench.Add("pa", InteractionPlace.Room, _bench.Graves.Id, verb: "pa flowers");

        Found("pa flowers").Should().Equal("pa", "part");
    }

    [Fact]
    public void TheRegistry_KnowsWhichVerbsExistAnywhere()
    {
        _bench.Add("pick", InteractionPlace.Room, _bench.Orchard.Id, verb: "pick apples");
        _bench.Add("look", InteractionPlace.Room, _bench.Orchard.Id, command: "examine");

        _bench.Registry.KnowsVerb("pick").Should().BeTrue();
        _bench.Registry.KnowsVerb("PICK").Should().BeTrue();
        _bench.Registry.KnowsVerb("pi").Should().BeFalse("a typo should still read as a typo");
        _bench.Registry.KnowsVerb("apples").Should().BeFalse();
        _bench.Registry.KnowsVerb("examine").Should().BeFalse("a watched command is not an interaction verb");
    }

    [Fact]
    public void AnInteraction_NeedsAVerbOrACommand_NotBoth()
    {
        var both = () => _bench.Add("x", InteractionPlace.Room, _bench.Graves.Id, verb: "rub", command: "examine");
        var neither = () => _bench.Add("y", InteractionPlace.Room, _bench.Graves.Id);

        both.Should().Throw<ArgumentException>();
        neither.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AnOrdinal_CountsEveryThingOfThatName_TheWayCommandsDo()
    {
        // LOOK 2.STONE and RUB 2.STONE must mean the same stone.
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:pebble", "a mossy stone", "stone");
        var headstone = _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");

        _bench.Service.Find(_bench.Player, ["rub", "2.stone"]).Single().Target.Should().BeSameAs(headstone);
        Found("rub 1.stone").Should().BeEmpty("the first stone is the mossy one, and it cannot be rubbed");
        _bench.Service.Find(_bench.Player, ["rub", "stone"]).Single().Target.Should().BeSameAs(headstone,
            "with no number the player means the one that can be rubbed");
    }

    [Fact]
    public void AnOrdinal_CountsWhatIsHeldBeforeWhatIsOnTheFloor()
    {
        _bench.Add("rub", InteractionPlace.Item, "village:headstone", verb: "rub");
        _bench.Put(_bench.Graves, EntityTypes.Item, "village:headstone", "a weathered headstone", "stone");
        var held = _bench.Carry("village:headstone", "a chip of headstone", "stone");

        _bench.Service.Find(_bench.Player, ["rub", "1.stone"]).Single().Target.Should().BeSameAs(held);
    }

    [Theory]
    [InlineData("?")]
    [InlineData("...")]
    [InlineData("  ")]
    public void AVerbWithNoWords_IsRefused(string verb)
    {
        var add = () => _bench.Add("x", InteractionPlace.Room, _bench.Graves.Id, verb: verb);

        add.Should().Throw<ArgumentException>();
    }
}
