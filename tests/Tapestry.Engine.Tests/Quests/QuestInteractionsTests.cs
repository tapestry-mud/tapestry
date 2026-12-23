using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

public class QuestInteractionsTests
{
    private readonly QuestBench _bench = new();
    private readonly QuestInteractions _interactions;
    private readonly Room _forge = new("village:forge", "The Forge", "Hot.");
    private readonly Room _mill = new("village:mill", "The Mill", "Dusty.");

    public QuestInteractionsTests()
    {
        _bench.World.AddRoom(_forge);
        _bench.World.AddRoom(_mill);
        PlaceNpc(_forge, "village:garrick");
        PlaceNpc(_mill, "village:miller");
        _forge.AddEntity(Player);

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

    private void WalkTo(Room room)
    {
        room.AddEntity(Player);
        _bench.Bus.Publish(new GameEvent
        {
            Type = "player.moved",
            SourceEntityId = Player.Id,
            Data = { ["new_room_id"] = room.Id },
        });
    }

    private QuestDefinition Wheel()
    {
        var stage = QuestBench.Stage("errand",
            new QuestObjective
            {
                Id = "hoop",
                Type = "respond",
                Npc = "village:miller",
                Say = "wheel",
                If = QuestBench.Block("lacks_item", "hoop"),
                Do = [QuestBench.Block("give_item", "hoop")],
            },
            QuestBench.Milestone("home"));
        stage.Hint = "The miller has the hoop.";
        return _bench.Add(new QuestDefinition
        {
            Id = "village:wheel",
            Name = "A Crooked Nail",
            Giver = "village:garrick",
            Offer = new QuestOffer { Say = "work", Tell = "'Mill cart threw a wheel.'", After = "'No more work today.'" },
            Stages = [stage],
        });
    }

    [Fact]
    public void OfferVerb_RequiresTheGiverAndSharesProgressWithSpeech()
    {
        var quest = Wheel();
        quest.Offer!.Verb = "lift sack";
        quest.OnAccept = [QuestBench.Block("give_item", "hoop")];
        _interactions.VerbWords().Should().Contain("lift");
        WalkTo(_mill);
        _interactions.RunVerbCommand(Player.Id, "lift", ["sack"]);
        Player.Contents.Should().BeEmpty();
        WalkTo(_forge);
        _interactions.RunVerbCommand(Player.Id, "lift", ["rail"]);
        Player.Contents.Should().BeEmpty();
        _interactions.RunVerbCommand(Player.Id, "LIFT", ["sack"]);
        Player.Contents.Should().HaveCount(1);
        Say("work");
        _interactions.RunVerbCommand(Player.Id, "lift", ["sack"]);
        Player.Contents.Should().HaveCount(1);
        _bench.Heard.Should().Contain("The miller has the hoop.");
    }

    [Fact]
    public void SayingTheWord_InTheGiversRoom_AcceptsTheQuest_AndSendsTheOfferLine()
    {
        Wheel();

        Say("work");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue();
        _bench.Heard.Should().Contain("Mill cart threw a wheel.");
    }

    [Theory]
    [InlineData("Work")]
    [InlineData("  work.  ")]
    [InlineData("WORK!")]
    public void TheWord_IgnoresCaseSpacingAndEndPunctuation(string spoken)
    {
        Wheel();

        Say(spoken);

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue();
    }

    [Fact]
    public void SayingTheWord_AwayFromTheGiver_DoesNothing()
    {
        Wheel();
        _mill.AddEntity(Player);

        Say("work");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
        _bench.Heard.Should().BeEmpty();
    }

    [Fact]
    public void AWordInsideALongerSentence_IsNotTheWord()
    {
        Wheel();

        Say("I do not want work");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
    }

    [Fact]
    public void ALockedQuest_AnswersWithItsRefuseLine()
    {
        var quest = Wheel();
        quest.Prereqs.Level["combat"] = 5;
        quest.Prereqs.Refuse = "'Come back when you can lift a hammer.'";

        Say("work");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
        _bench.Heard.Should().Contain("lift a hammer");
    }

    [Fact]
    public void AnActiveQuest_AnswersWithTheCurrentStageHint()
    {
        Wheel();
        Say("work");
        _bench.Fakes.Messenger.Sent.Clear();

        Say("work");

        _bench.Heard.Should().Contain("The miller has the hoop.");
    }

    [Fact]
    public void ADoneQuest_AnswersWithItsAfterLine()
    {
        Wheel();
        Say("work");
        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "hoop", 1);
        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "home", 1);
        _bench.Fakes.Messenger.Sent.Clear();

        Say("work");

        _bench.Heard.Should().Contain("No more work today.");
    }

    [Fact]
    public void AQuestClosedByAChoice_AnswersWithTheChoicesTakenLine()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade", Taken = "You have a trade already." });
        foreach (var trade in new[] { "fighter", "hunter" })
        {
            _bench.Add(new QuestDefinition
            {
                Id = "village:" + trade,
                Name = trade,
                Giver = "village:garrick",
                Choice = "village:trade",
                Offer = new QuestOffer { Say = "accept " + trade },
                Stages = [QuestBench.Stage("lesson", QuestBench.Milestone("step"))],
            });
        }

        Say("accept fighter");
        Say("accept hunter");

        _bench.Service.IsActive(Player.Id, "village:hunter").Should().BeFalse();
        _bench.Heard.Should().Contain("You have a trade already.");
    }

    [Fact]
    public void AnAcceptThatWillNotFit_TellsThePlayerWhy()
    {
        var quest = Wheel();
        quest.OnAccept = [QuestBench.Block("give_item", "anvil")];
        _bench.Fakes.Items.TooHeavy.Add("village:anvil");

        Say("work");

        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeFalse();
        _bench.Heard.Should().Contain(BuiltinRules.PackTooHeavy).And.NotContain("Mill cart");
    }

    [Fact]
    public void EnteringARoom_OffersItsQuest()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:arrive",
            Name = "Arrive",
            Offer = new QuestOffer { Enter = "village:mill", Tell = "Flour hangs in the air." },
            Stages = [QuestBench.Stage("only", QuestBench.Milestone("step"))],
        });

        WalkTo(_mill);

        _bench.Service.IsActive(Player.Id, "village:arrive").Should().BeTrue();
        _bench.Heard.Should().Contain("Flour hangs in the air.");
    }

    [Fact]
    public void ARespondObjective_FiresWhenThePlayerSaysItsWordToItsNpc()
    {
        Wheel();
        Say("work");

        Say("wheel");
        _bench.Fakes.Items.Grants.Should().BeEmpty("the miller is not in the forge");

        _mill.AddEntity(Player);
        Say("wheel");

        _bench.Fakes.Items.Grants.Should().ContainSingle().Which.TemplateId.Should().Be("village:hoop");
    }

    [Fact]
    public void AnActObjective_FiresOnItsVerb_InItsRoom()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:letter",
            Name = "Letter",
            Stages =
            [
                QuestBench.Stage("errand",
                    new QuestObjective
                    {
                        Id = "rubbing",
                        Type = "act",
                        Verb = "rub stone",
                        Room = "village:mill",
                        Do = [QuestBench.Block("give_item", "rubbing"), QuestBench.Block("tell", "Charcoal takes the old letters.")],
                    },
                    QuestBench.Milestone("home")),
            ],
        });
        _bench.Service.AcceptQuest(Player, "village:letter");

        _interactions.VerbWords().Should().BeEquivalentTo("rub");
        _interactions.HandleVerb(Player, "rub stone").Should().BeFalse("the stone is at the mill");

        _mill.AddEntity(Player);
        _interactions.HandleVerb(Player, "rub bread").Should().BeFalse();
        _interactions.HandleVerb(Player, "RUB  Stone").Should().BeTrue();

        _bench.Fakes.Items.Grants.Should().ContainSingle().Which.TemplateId.Should().Be("village:rubbing");
        _bench.Heard.Should().Contain("Charcoal takes the old letters.");
    }

    [Fact]
    public void AnNpcWalkingIn_OrSayingTheWord_StartsNothing()
    {
        var quest = Wheel();
        quest.Offer = new QuestOffer { Say = "work", Enter = "village:mill" };
        quest.OnAccept = [QuestBench.Block("give_item", "hoop")];
        var hound = new Entity(EntityTypes.Npc, "a hound");
        _bench.World.TrackEntity(hound);
        _forge.AddEntity(hound);

        _bench.Bus.Publish(new GameEvent
        {
            Type = "player.say",
            Data = { ["playerId"] = hound.Id.ToString(), ["playerName"] = hound.Name, ["roomId"] = _forge.Id, ["text"] = "work" },
        });
        _mill.AddEntity(hound);
        _bench.Bus.Publish(new GameEvent { Type = "player.moved", SourceEntityId = hound.Id, Data = { ["new_room_id"] = _mill.Id } });

        hound.Contents.Should().BeEmpty();
        _bench.States.Get(hound.Id).Should().BeNull();
        _bench.Persistence.SaveCallCount.Should().Be(0);
    }

    [Fact]
    public void EnteringARoom_WithAFullQuestLog_SaysSo()
    {
        _bench.Config.ActiveCap = 1;
        _bench.Add(new QuestDefinition { Id = "village:other", Name = "other", Stages = [QuestBench.Stage("only", QuestBench.Milestone("step"))] });
        _bench.Service.AcceptQuest(Player, "village:other");
        var quest = Wheel();
        quest.Offer = new QuestOffer { Enter = "village:mill" };

        WalkTo(_mill);

        _bench.Service.IsActive(Player.Id, quest.Id).Should().BeFalse();
        _bench.Heard.Should().Contain("quest log is full");
    }

    [Fact]
    public void ActFeedback_FollowsThePlayersErrandAndAllowsReplacement()
    {
        var pick = new QuestObjective
        {
            Id = "pick", Type = "act", Verb = "pick apples", Room = _mill.Id,
            If = QuestBench.Block("lacks_item", "hoop"),
            Do = [QuestBench.Block("give_item", "hoop")],
            Feedback = new ActFeedback { Before = "Ask Pip.", Blocked = "Pack full of apples.", After = "Bare branches." }
        };
        const string id = "village:pies";
        _bench.Add(new QuestDefinition { Id = id, Name = "Pie",
            Stages = [QuestBench.Stage("errand", pick, QuestBench.Milestone("home"))] });
        void Pick() => _interactions.RunVerbCommand(Player.Id, "pick", ["apples"]);
        Pick();
        _bench.Heard.Should().NotContain("Ask Pip.");
        WalkTo(_mill);
        Pick();
        _bench.Heard.Should().Contain("Ask Pip.");
        _bench.Service.AcceptQuest(Player, id);
        Pick();
        _bench.Heard.Should().NotContain("Pack full of apples.");
        Pick();
        Player.Contents.Should().HaveCount(1);
        _bench.Heard.Should().Contain("Pack full of apples.");
        Player.RemoveFromContents(Player.Contents.Single());
        Pick();
        Player.Contents.Should().HaveCount(1);
        _bench.Service.AdvanceObjective(Player.Id, id, "home", 1);
        Pick();
        _bench.Heard.Should().Contain("Bare branches.");
    }

    [Fact]
    public void AVerbCommand_ReadsItsOwnWordAndArguments_AndSaysSoWhenNothingHappens()
    {
        // In "n;rub stone" the router hands each command its own word and arguments.
        // The whole typed line is not the verb.
        _bench.Add(new QuestDefinition
        {
            Id = "village:letter",
            Name = "Letter",
            Stages = [QuestBench.Stage("errand",
                new QuestObjective { Id = "rubbing", Type = "act", Verb = "rub stone", Room = "village:mill", Do = [QuestBench.Block("tell", "Charcoal takes the old letters.")] },
                QuestBench.Milestone("home"))],
        });
        _bench.Service.AcceptQuest(Player, "village:letter");

        _interactions.RunVerbCommand(Player.Id, "rub", ["stone"]);
        _bench.Heard.Should().Contain(QuestInteractions.NothingHappens, "the stone is at the mill");

        _mill.AddEntity(Player);
        _interactions.RunVerbCommand(Player.Id, "rub", ["stone"]);
        _bench.Heard.Should().Contain("Charcoal takes the old letters.");
    }
}
