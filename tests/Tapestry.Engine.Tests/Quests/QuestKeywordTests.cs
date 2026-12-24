using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>
/// Keywords: a respond objective or an offer that hears its word anywhere in a spoken
/// sentence, beside the exact phrases of say.
/// </summary>
public class QuestKeywordTests
{
    private readonly QuestBench _bench = new();
    private readonly QuestInteractions _interactions;
    private readonly Room _forge = new("village:forge", "The Forge", "Hot.");
    private readonly Room _mill = new("village:mill", "The Mill", "Dusty.");

    public QuestKeywordTests()
    {
        _bench.World.AddRoom(_forge);
        _bench.World.AddRoom(_mill);
        PlaceNpc(_forge, "village:garrick");
        PlaceNpc(_mill, "village:miller");
        _mill.AddEntity(Player);

        _interactions = new QuestInteractions(_bench.Service, _bench.Quests, _bench.Choices, _bench.World, _bench.Bus, _bench.Fakes.Messenger);
        _interactions.Start();
    }

    private Entity Player => _bench.Player;

    private void PlaceNpc(Room room, string templateId)
    {
        var npc = new Entity("npc", templateId);
        npc.SetProperty(CommonProperties.TemplateId, templateId);
        _bench.World.TrackEntity(npc);
        room.AddEntity(npc);
    }

    private void Say(string text)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "player.say",
            Data =
            {
                ["playerId"] = Player.Id.ToString(),
                ["playerName"] = Player.Name,
                ["roomId"] = Player.LocationRoomId,
                ["text"] = text,
            },
        });
    }

    private static QuestObjective Answer(string id, string line, string[]? keywords = null, string? say = null, string npc = "village:miller") => new()
    {
        Id = id,
        Type = "respond",
        Npc = npc,
        Say = say,
        Keywords = keywords?.ToList(),
        Do = [QuestBench.Block("tell", line)],
    };

    /// <summary>An active quest whose one stage holds these answers and never finishes on its own.</summary>
    private QuestDefinition Active(string id, params QuestObjective[] answers)
    {
        var quest = _bench.Add(new QuestDefinition
        {
            Id = "village:" + id,
            Name = id,
            Stages = [QuestBench.Stage("talk", [.. answers, QuestBench.Milestone("home")])],
        });
        _bench.Service.AcceptQuest(Player, quest.Id);
        _bench.Fakes.Messenger.Sent.Clear();
        return quest;
    }

    private bool IsDone(string questId, string objectiveId) =>
        _bench.Service.GetState(Player.Id)!.Active.Single(q => q.QuestId == "village:" + questId)
            .Objectives.Single(o => o.ObjectiveId == objectiveId).Complete;

    private QuestDefinition Crossing() =>
        Active("crossing", Answer("boat", "'Take the skiff.'", ["boat", "ferry", "crossing"]));

    [Theory]
    [InlineData("boat")]
    [InlineData("I need a boat.")]
    [InlineData("Where is the ferry?")]
    [InlineData("Tell me about the crossing")]
    [InlineData("BOAT PLEASE!")]
    [InlineData("the boat's ready?")]
    [InlineData("(boat)")]
    [InlineData("boat,ferry")]
    public void AKeyword_IsHeardAnywhereInTheSentence(string spoken)
    {
        Crossing();

        Say(spoken);

        IsDone("crossing", "boat").Should().BeTrue();
        _bench.Heard.Should().Contain("Take the skiff.");
    }

    [Theory]
    [InlineData("I found a boathouse")]
    [InlineData("two boats")]
    [InlineData("a rowboat")]
    [InlineData("?!")]
    public void AKeyword_IsAWholeWord(string spoken)
    {
        Crossing();

        Say(spoken);

        IsDone("crossing", "boat").Should().BeFalse();
        _bench.Heard.Should().BeEmpty();
    }

    [Theory]
    [InlineData("When is the last crossing?", true)]
    [InlineData("LAST   CROSSING", true)]
    [InlineData("the last, crossing", true)]
    [InlineData("the crossing was last week", false)]
    [InlineData("last crossings", false)]
    [InlineData("the last river crossing", false)]
    public void AKeywordOfSeveralWords_IsHeardAsOneRunOfWholeWords(string spoken, bool heard)
    {
        Active("night", Answer("last", "'At dusk.'", ["last crossing"]));

        Say(spoken);

        IsDone("night", "last").Should().Be(heard);
    }

    [Fact]
    public void AKeyword_NeedsItsNpcInTheRoom()
    {
        Crossing();
        _forge.AddEntity(Player);

        Say("I need a boat.");

        IsDone("crossing", "boat").Should().BeFalse();
        _bench.Heard.Should().BeEmpty();
    }

    [Fact]
    public void AKeyword_IsOnlyHeardWhileItsStageIsCurrent()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:crossing",
            Name = "crossing",
            Stages =
            [
                QuestBench.Stage("first", QuestBench.Milestone("walk")),
                QuestBench.Stage("talk", Answer("boat", "'Take the skiff.'", ["boat"]), QuestBench.Milestone("home")),
            ],
        });

        Say("boat");
        _bench.Heard.Should().BeEmpty("the quest has not been taken");

        _bench.Service.AcceptQuest(Player, "village:crossing");
        _bench.Fakes.Messenger.Sent.Clear();
        Say("boat");
        _bench.Heard.Should().BeEmpty("the talk is a later stage");

        _bench.Service.AdvanceObjective(Player.Id, "village:crossing", "walk", 1);
        _bench.Fakes.Messenger.Sent.Clear();
        Say("boat");
        _bench.Heard.Should().Contain("Take the skiff.");
    }

    [Fact]
    public void AKeyword_RespectsTheObjectivesCondition()
    {
        var answer = Answer("boat", "'Take the skiff.'", ["boat"]);
        answer.If = QuestBench.Block("lacks_item", "oar");
        answer.Do = [QuestBench.Block("give_item", "oar")];
        Active("crossing", answer);

        Say("a boat, please");
        Say("a boat, please");

        _bench.Fakes.Items.Grants.Should().ContainSingle("the second time the oar is already held");
    }

    [Fact]
    public void OneSentence_AdvancesAtMostOneAnswer()
    {
        Active("crossing", Answer("boat", "'Take the skiff.'", ["boat"]));
        Active("toll", Answer("fare", "'Two coppers.'", ["boat", "fare"]));

        Say("I need a boat.");

        IsDone("crossing", "boat").Should().BeTrue("the quest taken first is asked first");
        IsDone("toll", "fare").Should().BeFalse();

        Say("I need a boat.");

        IsDone("toll", "fare").Should().BeTrue("an answer still owed comes before one already given");
    }

    [Fact]
    public void OneSentence_AdvancesAtMostOneExactAnswer()
    {
        Active("crossing", Answer("boat", "'Take the skiff.'", say: "boat"));
        Active("toll", Answer("fare", "'Two coppers.'", say: "boat"));

        Say("boat");

        IsDone("crossing", "boat").Should().BeTrue();
        IsDone("toll", "fare").Should().BeFalse();
    }

    [Fact]
    public void AnExactPhrase_ComesBeforeAKeyword()
    {
        Active("crossing", Answer("boat", "'Take the skiff.'", ["boat"]));
        Active("word", Answer("pass", "'Pass, friend.'", say: "boat"));

        Say("Boat!");

        IsDone("word", "pass").Should().BeTrue();
        IsDone("crossing", "boat").Should().BeFalse();

        Say("a boat");

        IsDone("crossing", "boat").Should().BeTrue();
    }

    [Fact]
    public void AnExactPhrase_IsStillTheWholeSentence()
    {
        Active("word", Answer("pass", "'Pass, friend.'", say: "boat"));

        Say("I need a boat.");

        IsDone("word", "pass").Should().BeFalse();
    }

    [Fact]
    public void TheLongerKeyword_Wins()
    {
        Active("crossing", Answer("any", "'It runs all day.'", ["crossing"]), Answer("last", "'At dusk.'", ["last crossing"]));

        Say("When is the last crossing?");

        IsDone("crossing", "last").Should().BeTrue();
        IsDone("crossing", "any").Should().BeFalse();
    }

    [Fact]
    public void AnAnswerThatCannotFire_LetsTheNextOneHear()
    {
        var shut = Answer("boat", "'Take the skiff.'", ["boat"]);
        shut.If = QuestBench.Block("has_item", "token");
        Active("crossing", shut);
        Active("toll", Answer("fare", "'Two coppers.'", ["boat"]));

        Say("boat");

        IsDone("crossing", "boat").Should().BeFalse();
        IsDone("toll", "fare").Should().BeTrue();
    }

    private QuestDefinition Work(string id = "wheel", string[]? keywords = null, string? say = null, string giver = "village:garrick") => _bench.Add(new QuestDefinition
    {
        Id = "village:" + id,
        Name = id,
        Giver = giver,
        Offer = new QuestOffer
        {
            Say = say,
            Keywords = (keywords ?? ["work", "job"]).ToList(),
            Tell = $"'Here is the {id}.'",
            After = $"'No more {id} today.'",
        },
        Stages = [QuestBench.Stage("errand", QuestBench.Milestone("home"))],
    });

    [Theory]
    [InlineData("Do you have any work for me?")]
    [InlineData("JOB?")]
    public void AnOfferKeyword_InTheGiversRoom_AcceptsTheQuest(string spoken)
    {
        Work();
        _forge.AddEntity(Player);

        Say(spoken);

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue();
        _bench.Heard.Should().Contain("Here is the wheel.");
    }

    [Fact]
    public void AnOfferKeyword_AwayFromTheGiver_DoesNothing()
    {
        Work();

        Say("any work?");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
        _bench.Heard.Should().BeEmpty();
    }

    [Fact]
    public void AnOfferKeyword_OnALockedQuest_AnswersWithItsRefuseLine()
    {
        var quest = Work();
        quest.Prereqs.Level["combat"] = 5;
        quest.Prereqs.Refuse = "'Come back when you can lift a hammer.'";
        _forge.AddEntity(Player);

        Say("any work?");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
        _bench.Heard.Should().Contain("lift a hammer");
    }

    [Fact]
    public void AnOfferKeyword_OnADoneQuest_AnswersWithItsAfterLine()
    {
        Work();
        _forge.AddEntity(Player);
        Say("work");
        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "home", 1);
        _bench.Fakes.Messenger.Sent.Clear();

        Say("more work?");

        _bench.Heard.Should().Contain("No more wheel today.");
    }

    [Fact]
    public void OneSentence_StartsAtMostOneOffer_AndTheOpenOneFirst()
    {
        PlaceNpc(_forge, "village:smith");
        Work("anvil");
        Work("wheel", giver: "village:smith");
        _forge.AddEntity(Player);

        Say("any work?");

        _bench.Service.IsActive(Player.Id, "village:anvil").Should().BeTrue("offers are asked in the order of their ids");
        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();

        Say("any work?");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue("an offer that would start comes before one that only has a line");
    }

    [Fact]
    public void OneSentence_StartsAtMostOneExactOffer()
    {
        PlaceNpc(_forge, "village:smith");
        Work("anvil", keywords: [], say: "work");
        Work("wheel", keywords: [], say: "work", giver: "village:smith");
        _forge.AddEntity(Player);

        Say("Work.");

        _bench.Service.IsActive(Player.Id, "village:anvil").Should().BeTrue();
        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();

        Say("Work.");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue();
    }

    [Fact]
    public void ADoneAnswer_DoesNotStandInFrontOfAnOffer()
    {
        _forge.AddEntity(Player);
        Active("trades", Answer("ask", "'There is always work.'", ["work"], npc: "village:garrick"));
        Work();
        Say("any work?");

        Say("any work?");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue("repeating a line is not worth more than starting a quest");
    }

    [Fact]
    public void ADoneExactAnswer_DoesNotStandInFrontOfAKeywordStillOwed()
    {
        Active("word", Answer("pass", "'Pass, friend.'", say: "boat"));
        Active("crossing", Answer("boat", "'Take the skiff.'", ["boat"]));
        Say("boat");
        IsDone("word", "pass").Should().BeTrue();
        IsDone("crossing", "boat").Should().BeFalse();

        Say("boat");

        IsDone("crossing", "boat").Should().BeTrue();
    }

    [Fact]
    public void WhenNothingWouldAdvance_ADoneAnswerIsGivenAgain()
    {
        Crossing();
        Say("boat");
        _bench.Fakes.Messenger.Sent.Clear();

        Say("the boat?");

        _bench.Heard.Should().Contain("Take the skiff.");
    }

    [Fact]
    public void AnAnswerThatIsRefused_StillEndsTheSentence()
    {
        var heavy = Answer("boat", "'Take the skiff.'", ["boat"]);
        heavy.Do = [QuestBench.Block("give_item", "anvil")];
        _bench.Fakes.Items.TooHeavy.Add("village:anvil");
        Active("crossing", heavy);
        Active("toll", Answer("fare", "'Two coppers.'", ["boat"]));

        Say("boat");

        _bench.Heard.Should().Contain(Tapestry.Engine.Rules.BuiltinRules.PackTooHeavy);
        IsDone("toll", "fare").Should().BeFalse("the player was told why the first one did not happen");
    }

    [Fact]
    public void TwoAnswersHeardAlike_GoInTheOrderTheyAreWritten()
    {
        Active("crossing", Answer("first", "'Take the skiff.'", ["boat"]), Answer("second", "'It runs all day.'", ["ferry"]));

        Say("boat or ferry?");

        IsDone("crossing", "first").Should().BeTrue();
        IsDone("crossing", "second").Should().BeFalse();

        Say("boat or ferry?");

        IsDone("crossing", "second").Should().BeTrue();
    }

    [Fact]
    public void AKeywordWithNoWords_IsNeverHeard()
    {
        QuestInteractions.Heard(["i", "need", "a", "boat"], ["?!", "", "   "]).Should().Be(0);
        QuestInteractions.Heard([], ["?!"]).Should().Be(0);
    }

    [Fact]
    public void AnExactOffer_ComesBeforeAKeywordAnswer()
    {
        _forge.AddEntity(Player);
        Active("trades", Answer("ask", "'A fighter swings. A hunter waits.'", ["fighter"], npc: "village:garrick"));
        Work("fighter", keywords: [], say: "accept fighter");

        Say("Accept fighter.");

        _bench.Service.IsActive(Player.Id, "village:fighter").Should().BeTrue();
        IsDone("trades", "ask").Should().BeFalse();
    }

    [Fact]
    public void AKeywordAnswer_ComesBeforeAKeywordOffer()
    {
        _forge.AddEntity(Player);
        Active("trades", Answer("ask", "'There is always work.'", ["work"], npc: "village:garrick"));
        Work();

        Say("any work?");

        IsDone("trades", "ask").Should().BeTrue();
        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
    }

    [Theory]
    [InlineData("I need a boat.", "i", "need", "a", "boat")]
    [InlineData("  BOAT's   (ferry)-crossing ", "boat", "s", "ferry", "crossing")]
    [InlineData("?!", new string[0])]
    [InlineData(null, new string[0])]
    public void SpokenWords_AreLowerCaseRunsOfLettersAndDigits(string? text, params string[] words)
    {
        QuestInteractions.SpokenWords(text).Should().Equal(words);
    }
}
