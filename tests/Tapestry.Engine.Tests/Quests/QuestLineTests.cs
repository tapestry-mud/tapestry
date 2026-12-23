using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Progression;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Rules;
using Tapestry.Engine.Tests.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>Builds a quest service on the real rule engine, with fakes at the edges.</summary>
internal sealed class QuestBench
{
    public RuleFakes Fakes { get; } = new();
    public World World { get; } = new();
    public EventBus Bus { get; } = new();
    public QuestRegistry Quests { get; } = new();
    public QuestChoiceRegistry Choices { get; } = new();
    public QuestLineRegistry Lines { get; } = new();
    public QuestStateRepository States { get; } = new();
    public QuestConfig Config { get; } = new();
    public FakePersistence Persistence { get; } = new();
    public RuleEngine Rules { get; }
    public QuestService Service { get; private set; }
    public Entity Player { get; }

    public QuestBench()
    {
        Rules = Fakes.BuildEngine();
        Service = BuildService();
        Player = new Entity("player", "Alice");
        World.TrackEntity(Player);
    }

    /// <summary>A second service over the same saved state, as after a server restart.</summary>
    public QuestService Restart()
    {
        Service = BuildService();
        return Service;
    }

    private QuestService BuildService()
    {
        return new QuestService(Quests, States, Bus, Config, null, new QuestRewardDispatcher(Rules), Persistence,
            rules: Rules, world: World, choices: Choices, lines: Lines);
    }

    public QuestDefinition Add(QuestDefinition quest)
    {
        quest.PackNamespace ??= "village";
        Quests.Register(quest);
        return quest;
    }

    public static QuestStage Stage(string id, params QuestObjective[] objectives) =>
        new() { Id = id, Description = id, Objectives = objectives.ToList() };

    public static QuestObjective Milestone(string id) => new() { Id = id, Type = "milestone" };

    public static Dictionary<string, object?> Block(string key, object? value) => new() { [key] = value };

    public static Dictionary<object, object> YamlMap(params (string Key, object Value)[] entries) =>
        entries.ToDictionary(e => (object)e.Key, e => e.Value);

    public string Heard => Fakes.Messenger.AllText;
}

public class QuestLineTests
{
    private readonly QuestBench _bench = new();

    private Entity Player => _bench.Player;

    private QuestDefinition Simple(string id, QuestReward? rewards = null) => _bench.Add(new QuestDefinition
    {
        Id = id,
        Name = id,
        Stages = [QuestBench.Stage("only", QuestBench.Milestone("step"))],
        Rewards = rewards ?? new QuestReward(),
    });

    [Fact]
    public void Rewards_ArePaid_WhenTheQuestWasAcceptedBeforeARestart()
    {
        Simple("village:wheel", new QuestReward { Gold = 5 });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        var afterRestart = _bench.Restart();
        afterRestart.AdvanceObjective(Player.Id, "village:wheel", "step", 1);

        afterRestart.IsCompleted(Player.Id, "village:wheel").Should().BeTrue();
        _bench.Fakes.Currency.Adds.Should().ContainSingle().Which.Delta.Should().Be(5);
    }

    [Fact]
    public void Rewards_GrantXpOnTheNamedTrack_AndAbilitiesAtTheStatedProficiency()
    {
        Simple("village:wheel", new QuestReward
        {
            Xp = QuestBench.YamlMap(("combat", "105")),
            Abilities = QuestBench.YamlMap(("kick", "65")),
        });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "step", 1);

        _bench.Fakes.Progression.Grants.Should().ContainSingle().Which.Track.Should().Be("combat");
        _bench.Fakes.Proficiency.Known[(Player.Id, "kick")].Should().Be(65);
    }

    [Fact]
    public void Rewards_ResolveBareItemIdsAgainstTheQuestsPack()
    {
        Simple("village:wheel", new QuestReward { Items = ["sword"] });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "step", 1);

        _bench.Fakes.Items.Grants.Should().ContainSingle().Which.TemplateId.Should().Be("village:sword");
    }

    [Fact]
    public void MinLevel_ReadsTheConfiguredDefaultTrack()
    {
        var quest = Simple("village:trade");
        quest.Prereqs.MinLevel = 5;
        Player.SetProperty(ProgressionProperties.Level, new Dictionary<string, int> { ["combat"] = 5 });

        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.PrereqNotMet);

        _bench.Fakes.Config.DefaultTrack = "combat";
        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.Accepted);
    }

    [Fact]
    public void LevelPrereq_NamesItsTrack()
    {
        var quest = Simple("village:trade");
        quest.Prereqs.Level["combat"] = 5;

        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.PrereqNotMet);

        Player.SetProperty(ProgressionProperties.Level, new Dictionary<string, int> { ["combat"] = 5 });
        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.Accepted);
    }

    [Fact]
    public void IfPrereq_UsesTheSharedChecks()
    {
        var quest = Simple("village:trade");
        quest.Prereqs.If = QuestBench.Block("has_ability", "kick");

        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.PrereqNotMet);

        _bench.Fakes.Proficiency.Learn(Player.Id, "kick", 1);
        _bench.Service.AcceptQuest(Player, "village:trade").Should().Be(AcceptQuestResult.Accepted);
    }

    [Fact]
    public void OnAccept_RunsItsEffectsOnce()
    {
        var quest = Simple("village:fighter");
        quest.OnAccept = [QuestBench.Block("class", "fighter"), QuestBench.Block("learn", QuestBench.YamlMap(("bash", "72")))];

        _bench.Service.AcceptQuest(Player, "village:fighter");

        Player.GetProperty<string>(CommonProperties.Class).Should().Be("fighter");
        _bench.Fakes.Proficiency.Known[(Player.Id, "bash")].Should().Be(72);
    }

    [Fact]
    public void Accept_IsRefusedWhole_WhenAnAcceptGrantWillNotFit()
    {
        var quest = Simple("village:letter");
        quest.OnAccept = [QuestBench.Block("class", "fighter"), QuestBench.Block("give_item", "anvil")];
        _bench.Fakes.Items.TooHeavy.Add("village:anvil");

        var result = _bench.Service.TryAccept(Player, "village:letter", out var refusal);

        result.Should().Be(AcceptQuestResult.Refused);
        refusal.Should().Be(BuiltinRules.PackTooHeavy);
        _bench.Service.IsActive(Player.Id, "village:letter").Should().BeFalse();
        Player.GetProperty<string>(CommonProperties.Class).Should().BeNull();
    }

    [Fact]
    public void AQuestWithNoStages_CompletesOnAccept()
    {
        _bench.Add(new QuestDefinition { Id = "village:oath", Name = "Oath", Rewards = new QuestReward { Gold = 2 } });

        _bench.Service.AcceptQuest(Player, "village:oath").Should().Be(AcceptQuestResult.Accepted);

        _bench.Service.IsCompleted(Player.Id, "village:oath").Should().BeTrue();
        _bench.Service.IsActive(Player.Id, "village:oath").Should().BeFalse();
        _bench.Fakes.Currency.Adds.Should().ContainSingle();
    }

    [Fact]
    public void StageTell_IsSentWhenEachStageBegins()
    {
        var first = QuestBench.Stage("guard", QuestBench.Milestone("a"));
        first.Tell = "Show me your guard.";
        var second = QuestBench.Stage("shoulder", QuestBench.Milestone("b"));
        second.Tell = "Now drive through me.";
        _bench.Add(new QuestDefinition { Id = "village:fighter", Name = "Fighter", Stages = [first, second] });

        _bench.Service.AcceptQuest(Player, "village:fighter");
        _bench.Heard.Should().Contain("Show me your guard.").And.NotContain("drive through");

        _bench.Service.AdvanceObjective(Player.Id, "village:fighter", "a", 1);
        _bench.Heard.Should().Contain("Now drive through me.");
    }

    [Fact]
    public void RewardTell_IsSentOnCompletion()
    {
        Simple("village:wheel", new QuestReward { Tell = "The last nail bends." });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "step", 1);

        _bench.Heard.Should().Contain("The last nail bends.");
    }

    [Fact]
    public void Choice_TakingOneOptionClosesTheOthers()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade", Taken = "You have a trade already." });
        Simple("village:fighter").Choice = "village:trade";
        Simple("village:hunter").Choice = "village:trade";

        _bench.Service.GetStatus(Player, "village:hunter").Should().Be(QuestStatus.Open);
        _bench.Service.AcceptQuest(Player, "village:fighter");

        _bench.Service.GetStatus(Player, "village:hunter").Should().Be(QuestStatus.Closed);
        _bench.Service.AcceptQuest(Player, "village:hunter").Should().Be(AcceptQuestResult.ChoiceTaken);
    }

    [Fact]
    public void GetChoice_ListsEveryOptionWithItsState()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade" });
        Simple("village:fighter").Choice = "village:trade";
        Simple("village:hunter").Choice = "village:trade";
        _bench.Service.AcceptQuest(Player, "village:fighter");

        var options = _bench.Service.GetChoice(Player, "village:trade");

        options.Select(o => (o.Quest.Id, o.Status)).Should().BeEquivalentTo(new[]
        {
            ("village:fighter", QuestStatus.Active),
            ("village:hunter", QuestStatus.Closed),
        });
    }

    [Fact]
    public void GetStatus_WorksOutLockedOpenActiveAndDone()
    {
        var quest = Simple("village:trade");
        quest.Prereqs.QuestsCompleted = ["village:wheel"];
        Simple("village:wheel");

        _bench.Service.GetStatus(Player, "village:nothing").Should().Be(QuestStatus.Unknown);
        _bench.Service.GetStatus(Player, "village:trade").Should().Be(QuestStatus.Locked);

        _bench.Service.AcceptQuest(Player, "village:wheel");
        _bench.Service.GetStatus(Player, "village:wheel").Should().Be(QuestStatus.Active);

        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "step", 1);
        _bench.Service.GetStatus(Player, "village:wheel").Should().Be(QuestStatus.Done);
        _bench.Service.GetStatus(Player, "village:trade").Should().Be(QuestStatus.Open);
    }

    [Fact]
    public void QuestCheck_AsksAboutAnotherQuest()
    {
        Simple("village:wheel");
        var ctx = new RuleContext(Player, "village");
        bool Is(string state) => _bench.Rules.Passes(ctx, QuestBench.Block("quest", QuestBench.YamlMap(("wheel", state))));

        Is("open").Should().BeTrue();
        Is("done").Should().BeFalse();

        _bench.Service.AcceptQuest(Player, "village:wheel");
        Is("active").Should().BeTrue();

        _bench.Service.AdvanceObjective(Player.Id, "village:wheel", "step", 1);
        Is("done").Should().BeTrue();
        Is("active").Should().BeFalse();
    }

    [Fact]
    public void ChoiceCheck_TellsTakenFromDone()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade" });
        Simple("village:fighter").Choice = "village:trade";
        Simple("village:hunter").Choice = "village:trade";
        var ctx = new RuleContext(Player, "village");
        bool Is(string state) => _bench.Rules.Passes(ctx, QuestBench.Block("choice", QuestBench.YamlMap(("trade", state))));

        Is("taken").Should().BeFalse();

        _bench.Service.AcceptQuest(Player, "village:fighter");
        Is("taken").Should().BeTrue();
        Is("done").Should().BeFalse();

        _bench.Service.AdvanceObjective(Player.Id, "village:fighter", "step", 1);
        Is("done").Should().BeTrue();
    }

    [Fact]
    public void CheckObjective_CompletesWhenItsBlockPasses()
    {
        Simple("village:archery");
        _bench.Add(new QuestDefinition
        {
            Id = "village:dance",
            Name = "First Dance",
            Stages =
            [
                QuestBench.Stage("ready", new QuestObjective
                {
                    Id = "archery",
                    Type = "check",
                    If = QuestBench.Block("quest", QuestBench.YamlMap(("archery", "done"))),
                }),
            ],
        });
        _bench.Service.AcceptQuest(Player, "village:dance");
        _bench.Service.AcceptQuest(Player, "village:archery");
        _bench.Service.IsActive(Player.Id, "village:dance").Should().BeTrue();

        _bench.Service.AdvanceObjective(Player.Id, "village:archery", "step", 1);

        _bench.Service.IsCompleted(Player.Id, "village:dance").Should().BeTrue("finishing archery is a state change that re-checks the chapter");
    }

    [Fact]
    public void CheckObjective_AlreadyTrueAtAccept_CompletesStraightAway()
    {
        _bench.Fakes.Proficiency.Learn(Player.Id, "kick", 10);
        _bench.Add(new QuestDefinition
        {
            Id = "village:kicker",
            Name = "Kicker",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "knows", Type = "check", If = QuestBench.Block("has_ability", "kick") })],
        });

        _bench.Service.AcceptQuest(Player, "village:kicker");

        _bench.Service.IsCompleted(Player.Id, "village:kicker").Should().BeTrue();
    }

    [Fact]
    public void ReevaluateChecks_PicksUpAChangeTheQuestSystemDidNotMake()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:kicker",
            Name = "Kicker",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "knows", Type = "check", If = QuestBench.Block("has_ability", "kick") })],
        });
        _bench.Service.AcceptQuest(Player, "village:kicker");
        _bench.Fakes.Proficiency.Learn(Player.Id, "kick", 10);

        _bench.Service.ReevaluateChecks(Player);

        _bench.Service.IsCompleted(Player.Id, "village:kicker").Should().BeTrue();
    }

    [Fact]
    public void Line_OffersTheFirstChapter_ThenTheNextWhenOneCompletes()
    {
        Simple("village:ch1");
        Simple("village:ch2");
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1", "village:ch2"] });

        _bench.Service.AdvanceLines(Player);
        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeTrue();
        _bench.Service.IsActive(Player.Id, "village:ch2").Should().BeFalse();

        _bench.Service.AdvanceObjective(Player.Id, "village:ch1", "step", 1);
        _bench.Service.IsActive(Player.Id, "village:ch2").Should().BeTrue();
    }

    [Fact]
    public void Line_ChaptersCannotBeAbandoned_AndIgnoreTheActiveCap()
    {
        _bench.Config.ActiveCap = 0;
        Simple("village:ch1");
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1"] });

        _bench.Service.AdvanceLines(Player);
        _bench.Service.AbandonQuest(Player.Id, "village:ch1");

        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeTrue();
    }

    [Fact]
    public void Trigger_RunsItsEffects_AndAdvancesTheObjective()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:wheel",
            Name = "Wheel",
            Stages =
            [
                QuestBench.Stage("errand",
                    new QuestObjective
                    {
                        Id = "hoop",
                        Type = "respond",
                        Npc = "village:miller",
                        Say = "wheel",
                        If = QuestBench.Block("lacks_item", "hoop"),
                        Do = [QuestBench.Block("give_item", "hoop")],
                    },
                    QuestBench.Milestone("home")),
            ],
        });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        _bench.Service.FireTrigger(Player, "village:wheel", "hoop", out _).Should().Be(TriggerOutcome.Fired);

        _bench.Fakes.Items.Grants.Should().ContainSingle().Which.TemplateId.Should().Be("village:hoop");
        _bench.Service.GetState(Player.Id)!.Active[0].Objectives.Single(o => o.ObjectiveId == "hoop").Complete.Should().BeTrue();

        _bench.Service.FireTrigger(Player, "village:wheel", "hoop", out _).Should().Be(TriggerOutcome.NoMatch, "the player still holds the hoop");

        Player.RemoveFromContents(Player.Contents[0]);
        _bench.Service.FireTrigger(Player, "village:wheel", "hoop", out _).Should().Be(TriggerOutcome.Fired, "a lost hoop can be fetched again while the stage is current");
        _bench.Fakes.Items.Grants.Should().HaveCount(2);
    }

    [Fact]
    public void Trigger_IsRefusedWhole_WhenItsItemWillNotFit()
    {
        _bench.Fakes.Items.TooHeavy.Add("village:hoop");
        _bench.Add(new QuestDefinition
        {
            Id = "village:wheel",
            Name = "Wheel",
            Stages = [QuestBench.Stage("errand", new QuestObjective { Id = "hoop", Type = "respond", Do = [QuestBench.Block("give_item", "hoop")] })],
        });
        _bench.Service.AcceptQuest(Player, "village:wheel");

        _bench.Service.FireTrigger(Player, "village:wheel", "hoop", out var refusal).Should().Be(TriggerOutcome.Refused);

        refusal.Should().Be(BuiltinRules.PackTooHeavy);
        _bench.Service.IsActive(Player.Id, "village:wheel").Should().BeTrue();
    }

    [Fact]
    public void OfferEffect_OffersAnotherQuest()
    {
        Simple("village:next");
        Simple("village:first", new QuestReward { Do = [QuestBench.Block("offer", "next")] });
        _bench.Service.AcceptQuest(Player, "village:first");

        _bench.Service.AdvanceObjective(Player.Id, "village:first", "step", 1);

        _bench.Service.IsActive(Player.Id, "village:next").Should().BeTrue();
    }

    [Fact]
    public void OnAccept_RunsExactlyOnce_EvenWhenAGrantFinishesAnotherQuest()
    {
        // The chapter's accept hands out a gift quest with no stages. That gift completes at
        // once, completion offers the line again, and the chapter is not yet marked active.
        var chapter = Simple("village:ch1");
        chapter.OnAccept = [QuestBench.Block("xp", QuestBench.YamlMap(("combat", "10"))), QuestBench.Block("offer", "gift")];
        _bench.Add(new QuestDefinition { Id = "village:gift", Name = "gift" });
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1"] });

        _bench.Service.AcceptQuest(Player, "village:ch1").Should().Be(AcceptQuestResult.Accepted);

        _bench.Fakes.Progression.Grants.Should().ContainSingle();
        _bench.States.Get(Player.Id)!.Active.Count(q => q.QuestId == "village:ch1").Should().Be(1);
    }

    [Fact]
    public void OnlyAPlayer_CanAcceptAQuest()
    {
        Simple("village:wheel").OnAccept = [QuestBench.Block("give_item", "hoop")];
        var wolf = new Entity(EntityTypes.Npc, "a wolf");
        _bench.World.TrackEntity(wolf);

        _bench.Service.AcceptQuest(wolf, "village:wheel").Should().Be(AcceptQuestResult.PrereqNotMet);

        wolf.Contents.Should().BeEmpty();
        _bench.States.Get(wolf.Id).Should().BeNull();
        _bench.Persistence.SaveCallCount.Should().Be(0);
    }

    [Fact]
    public void AChoiceOption_CannotBeAbandoned_SoAPlayerCannotTakeTwo()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade" });
        var fighter = Simple("village:fighter");
        fighter.Choice = "village:trade";
        Simple("village:hunter").Choice = "village:trade";
        _bench.Service.AcceptQuest(Player, "village:fighter");

        _bench.Service.AbandonQuest(Player.Id, "village:fighter");

        _bench.Service.IsActive(Player.Id, "village:fighter").Should().BeTrue();
        _bench.Service.AcceptQuest(Player, "village:hunter").Should().Be(AcceptQuestResult.ChoiceTaken);
    }
}
