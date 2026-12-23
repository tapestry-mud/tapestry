using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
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
    private readonly InteractionRegistry _actions = new();
    private readonly CommandRegistry _commands = new();
    private readonly CommandRouter _router;
    private readonly InteractionService _listed;

    public QuestInteractionsTests()
    {
        _bench.World.AddRoom(_forge);
        _bench.World.AddRoom(_mill);
        PlaceNpc(_forge, "village:garrick");
        PlaceNpc(_mill, "village:miller");
        _forge.AddEntity(Player);

        _interactions = new QuestInteractions(_bench.Service, _bench.Quests, _bench.Choices, _bench.World, _bench.Bus, _bench.Fakes.Messenger);
        _interactions.Start();

        var service = new InteractionService(_actions, _bench.World, _bench.Bus, _bench.Fakes.Messenger);
        service.Start();
        _router = new CommandRouter(_commands, new SessionManager(), _bench.World, interactions: service);
        _listed = service;
    }

    /// <summary>Registers what a quest lets a player do, as the pack loader does at the seal.</summary>
    private QuestDefinition Seal(QuestDefinition quest)
    {
        foreach (var interaction in _interactions.InteractionsOf(quest))
        {
            _actions.Register(interaction);
        }
        return quest;
    }

    /// <summary>Types a line the way a player does, through the router.</summary>
    private void Type(string input)
    {
        foreach (var context in _router.ParseInput(Player.Id, input))
        {
            _router.Route(context);
        }
    }

    private Entity PlaceItem(Room room, string templateId, string name, params string[] keywords)
    {
        var item = new Entity(EntityTypes.Item, name);
        item.SetProperty(CommonProperties.TemplateId, templateId);
        foreach (var keyword in keywords)
        {
            item.AddKeyword(keyword);
        }
        _bench.World.TrackEntity(item);
        room.AddEntity(item);
        return item;
    }

    private void Succeeded(string command, params Entity[] targets)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "command.succeeded",
            SourceEntityId = Player.Id,
            RoomId = Player.LocationRoomId,
            Data = { ["command"] = command, ["targets"] = targets.Select(t => t.Id.ToString()).ToList() },
        });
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
        Seal(quest);
        _commands.Resolve("lift").Should().BeNull("a quest word is not a command");
        WalkTo(_mill);
        Type("lift sack");
        Player.Contents.Should().BeEmpty();
        WalkTo(_forge);
        Type("lift rail");
        Player.Contents.Should().BeEmpty();
        Type("LIFT sack");
        Player.Contents.Should().HaveCount(1);
        Say("work");
        Type("lift sack");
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
        Seal(_bench.Add(new QuestDefinition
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
        }));
        _bench.Service.AcceptQuest(Player, "village:letter");

        _commands.Resolve("rub").Should().BeNull("a quest word is not a command");
        Type("rub stone");
        _bench.Fakes.Items.Grants.Should().BeEmpty("the stone is at the mill");

        _mill.AddEntity(Player);
        Type("rub bread");
        _bench.Fakes.Items.Grants.Should().BeEmpty();
        Type("RUB  Stone");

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
        Seal(_bench.Add(new QuestDefinition { Id = id, Name = "Pie",
            Stages = [QuestBench.Stage("errand", pick, QuestBench.Milestone("home"))] }));
        void Pick() => Type("pick apples");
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
    public void AQuestVerb_InAChain_IsRoutedOnItsOwn_AndElsewhereSaysNotHere()
    {
        var nods = 0;
        _commands.Register("nod", _ => nods++, packName: "core");
        Seal(_bench.Add(new QuestDefinition
        {
            Id = "village:letter",
            Name = "Letter",
            Stages = [QuestBench.Stage("errand",
                new QuestObjective { Id = "rubbing", Type = "act", Verb = "rub stone", Room = "village:mill", Do = [QuestBench.Block("tell", "Charcoal takes the old letters.")] },
                QuestBench.Milestone("home"))],
        }));
        _bench.Service.AcceptQuest(Player, "village:letter");

        Type("rub stone");
        _bench.Heard.Should().Contain(InteractionService.NotHere, "the stone is at the mill");

        _mill.AddEntity(Player);
        Type("nod;rub stone;nod");
        _bench.Heard.Should().Contain("Charcoal takes the old letters.");
        nods.Should().Be(2);
    }

    private QuestDefinition Act(string id, QuestObjective objective)
    {
        objective.Id = "step";
        objective.Type = "act";
        return Seal(_bench.Add(new QuestDefinition
        {
            Id = "village:" + id,
            Name = id,
            Stages = [QuestBench.Stage("only", objective, QuestBench.Milestone("home"))],
        }));
    }

    private bool Done(string id) =>
        _bench.Service.GetState(Player.Id)!.Active.Single(q => q.QuestId == "village:" + id)
            .Objectives.Single(o => o.ObjectiveId == "step").Complete;

    [Fact]
    public void AnAct_OnAnNpc_WorksWhereverThatNpcStands()
    {
        Act("greet", new QuestObjective { Verb = "salute", Npc = "village:miller" });
        _bench.Service.AcceptQuest(Player, "village:greet");

        Type("salute miller");
        Done("greet").Should().BeFalse("the miller is at the mill");

        WalkTo(_mill);
        Type("salute miller");
        Done("greet").Should().BeTrue();
    }

    [Fact]
    public void AnAct_OnAnItem_TakesItsNounFromTheItem_OnTheFloorOrInThePack()
    {
        Act("letter", new QuestObjective { Verb = "rub", Item = "village:headstone" });
        _bench.Service.AcceptQuest(Player, "village:letter");
        var stone = PlaceItem(_mill, "village:headstone", "a weathered headstone", "stone");

        Type("rub stone");
        Done("letter").Should().BeFalse("the stone is at the mill");

        _mill.RemoveEntity(stone);
        Player.AddToContents(stone);
        Type("ru headstone");
        Done("letter").Should().BeTrue();
    }

    [Fact]
    public void AnAct_CanCountAnExistingCommand_OnTheRightThing()
    {
        Act("letter", new QuestObjective { Command = "examine", Item = "village:headstone" });
        var stone = PlaceItem(_forge, "village:headstone", "a weathered headstone", "stone");
        var bench = PlaceItem(_forge, "village:bench", "a stone bench", "bench");

        Succeeded("examine", stone);
        _bench.Service.IsActive(Player.Id, "village:letter").Should().BeFalse("watching is not taking");

        _bench.Service.AcceptQuest(Player, "village:letter");
        Succeeded("examine", bench);
        Succeeded("read", stone);
        Done("letter").Should().BeFalse();

        Succeeded("EXAMINE", stone);
        Done("letter").Should().BeTrue();
    }

    [Fact]
    public void AnAct_ThatWatchesACommand_IsNotSomethingToType()
    {
        Act("letter", new QuestObjective { Command = "examine", Item = "village:headstone" });
        PlaceItem(_forge, "village:headstone", "a weathered headstone", "stone");
        _bench.Service.AcceptQuest(Player, "village:letter");

        Type("examine stone");

        Done("letter").Should().BeFalse("no examine command ran, so nothing succeeded");
    }

    [Fact]
    public void AnOffer_CanBeACommandOnAnItem()
    {
        var quest = _bench.Add(new QuestDefinition
        {
            Id = "village:echo",
            Name = "Echo",
            Offer = new QuestOffer { Command = "read", Item = "village:book", Tell = "The page turns itself." },
            Stages = [QuestBench.Stage("only", QuestBench.Milestone("step"))],
        });
        Seal(quest);
        var book = PlaceItem(_forge, "village:book", "an old book", "book");

        Succeeded("read", book);

        _bench.Service.IsActive(Player.Id, "village:echo").Should().BeTrue();
        _bench.Heard.Should().Contain("The page turns itself.");
    }

    [Fact]
    public void TwoQuests_WantingTheSameAct_AreNotBothPaidByOneInput()
    {
        // One input, one effect. The one not yet done goes first, so neither starves.
        Act("first", new QuestObjective { Verb = "rub stone", Room = "village:forge", Do = [QuestBench.Block("tell", "first")] });
        Act("second", new QuestObjective { Verb = "rub stone", Room = "village:forge", Do = [QuestBench.Block("tell", "second")] });
        _bench.Service.AcceptQuest(Player, "village:first");
        _bench.Service.AcceptQuest(Player, "village:second");

        Type("rub stone");
        (Done("first"), Done("second")).Should().Be((true, false));

        Type("rub stone");
        (Done("first"), Done("second")).Should().Be((true, true));
    }

    [Fact]
    public void AnActsPaceAndHint_ComeFromItsFile()
    {
        var quest = Act("pies", new QuestObjective { Verb = "pick apples", Room = "village:forge", Pace = "calm", Hint = "never" });

        var built = _interactions.InteractionsOf(quest).Single();

        built.Pace.Should().Be(InteractionPace.Calm);
        built.Hidden.Should().BeTrue();
        built.Owner.Should().Be("village");
    }

    [Fact]
    public void WhatAQuestLetsAPlayerDo_IsListedWithItsQuest_AsAnOfferOrAnObjective()
    {
        Seal(_bench.Add(new QuestDefinition
        {
            Id = "village:sack",
            Name = "Half a Sack",
            Giver = "village:garrick",
            Offer = new QuestOffer { Verb = "lift sack" },
            Stages = [QuestBench.Stage("only",
                new QuestObjective { Id = "step", Type = "act", Verb = "pick apples", Room = _forge.Id },
                QuestBench.Milestone("home"))],
        }));

        _listed.ListFor(Player).Should().Equal(
            new InteractionListing("lift sack", "village:garrick", "npc", "village:sack", "offer", "Half a Sack"));

        Type("lift sack");

        _listed.ListFor(Player).Should().Equal(
            new InteractionListing("pick apples", null, "room", "village:sack", "objective", "Half a Sack"));
    }

    [Fact]
    public void AnActDoneOnce_WhoseConditionPassesAgain_IsARecovery_AndStaysListed()
    {
        // The apples were picked, then lost. The tree would give them again, so it says so.
        Act("pies", new QuestObjective
        {
            Verb = "pick apples", Room = _forge.Id,
            If = QuestBench.Block("lacks_item", "hoop"),
            Do = [QuestBench.Block("give_item", "hoop")],
        });
        string?[] Roles() => _listed.ListFor(Player).Select(l => l.QuestRole).ToArray();
        Roles().Should().BeEmpty("the quest is not taken yet");

        _bench.Service.AcceptQuest(Player, "village:pies");
        Roles().Should().Equal(["objective"], "it has never been done");

        Type("pick apples");
        Roles().Should().BeEmpty("the player is carrying what it gives");

        Player.RemoveFromContents(Player.Contents.Single());
        Roles().Should().Equal(["recovery"], "it is done, and would give the lost thing again");

        Type("pick apples");
        Player.Contents.Should().HaveCount(1);
        Roles().Should().BeEmpty();

        Player.RemoveFromContents(Player.Contents.Single());
        _bench.Service.AdvanceObjective(Player.Id, "village:pies", "home", 1);
        Roles().Should().BeEmpty("the quest is over");
    }

    [Fact]
    public void AnActDoneOnce_WithNoCondition_IsOnlyARepeat_AndIsNotListed()
    {
        Act("letter", new QuestObjective { Verb = "rub stone", Room = _forge.Id, Do = [QuestBench.Block("tell", "Charcoal.")] });
        _bench.Service.AcceptQuest(Player, "village:letter");
        _listed.ListFor(Player).Should().ContainSingle();

        Type("rub stone");

        Done("letter").Should().BeTrue();
        _listed.ListFor(Player).Should().BeEmpty("doing it again would only say the same thing");
    }

    [Fact]
    public void BadlyFormedActs_AreLeftToTheBootCheck_AndNeverReachTheSeal()
    {
        // Two acts with one id would be two registrations with one name: a seal error that
        // names no quest. A verb with no words would be refused by the registry the same way.
        var quest = _bench.Add(new QuestDefinition
        {
            Id = "village:letter",
            Name = "Letter",
            Stages = [QuestBench.Stage("errand",
                new QuestObjective { Id = "same", Type = "act", Verb = "rub stone", Room = "village:mill" },
                new QuestObjective { Id = "same", Type = "act", Verb = "part flowers", Room = "village:mill" },
                new QuestObjective { Id = "blank", Type = "act", Verb = "?!", Room = "village:mill" })],
        });

        var built = _interactions.InteractionsOf(quest).ToList();

        built.Should().ContainSingle().Which.Verb.Should().Be("rub stone");
        built.Single().Source.Should().Be("quest");
    }
}
