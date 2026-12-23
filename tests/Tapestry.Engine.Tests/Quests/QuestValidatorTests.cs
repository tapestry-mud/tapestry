using FluentAssertions;
using Tapestry.Engine.Quests;

namespace Tapestry.Engine.Tests.Quests;

public class QuestValidatorTests
{
    private sealed class Catalog : IQuestReferenceCatalog
    {
        public HashSet<string> Mobs { get; } = ["village:garrick", "village:miller", "village:dummy"];
        public HashSet<string> Items { get; } = ["village:hoop", "village:sword"];
        public HashSet<string> Rooms { get; } = ["village:forge", "village:mill"];
        public HashSet<string> Abilities { get; } = ["kick", "bash"];
        public HashSet<string> Classes { get; } = ["fighter", "hunter"];

        public bool MobExists(string id) => Mobs.Contains(id);
        public bool ItemExists(string id) => Items.Contains(id);
        public bool RoomExists(string id) => Rooms.Contains(id);
        public bool AbilityExists(string id) => Abilities.Contains(id);
        public bool ClassExists(string id) => Classes.Contains(id);

        public HashSet<string> Tracks { get; } = ["combat", "main"];
        public Dictionary<string, string> Encounters { get; } = new() { ["village:dummy"] = "drill" };

        public bool TrackExists(string name) => Tracks.Contains(name);
        public string? MobEncounter(string id) => Encounters.GetValueOrDefault(id);
    }

    private readonly QuestBench _bench = new();
    private readonly QuestBootProblems _problems = new();
    private readonly Catalog _catalog = new();

    private List<string> Problems()
    {
        new QuestValidator(_bench.Quests, _bench.Choices, _bench.Lines, _bench.Rules, _catalog, _problems).Collect();
        return _problems.All.Select(p => p.Message).ToList();
    }

    private QuestDefinition Quest(string id, params QuestObjective[] objectives)
    {
        var quest = _bench.Add(new QuestDefinition
        {
            Id = "village:" + id,
            Name = id,
            PackName = "@test/village",
            SourceFile = $"quests/{id}.yaml",
            Stages = [QuestBench.Stage("only", objectives.Length > 0 ? objectives : [QuestBench.Milestone("step")])],
        });
        return quest;
    }

    [Fact]
    public void ACleanQuest_HasNoProblems()
    {
        var quest = Quest("wheel",
            new QuestObjective { Id = "hoop", Type = "respond", Npc = "village:miller", Say = "wheel", If = QuestBench.Block("lacks_item", "hoop"), Do = [QuestBench.Block("give_item", "hoop")] },
            new QuestObjective { Id = "home", Type = "deliver", Npc = "village:garrick", Target = "village:hoop" },
            new QuestObjective { Id = "walk", Type = "visit", Target = "village:mill" },
            new QuestObjective { Id = "act", Type = "act", Verb = "rub stone", Room = "village:mill" },
            new QuestObjective { Id = "spar", Type = "drill", Npc = "village:dummy" },
            new QuestObjective { Id = "bash", Type = "use", Ability = "bash", On = "village:garrick" });
        quest.Giver = "village:garrick";
        quest.Offer = new QuestOffer { Say = "work", Tell = "'Mill cart threw a wheel.'" };
        quest.OnAccept = [QuestBench.Block("class", "fighter"), QuestBench.Block("learn", QuestBench.YamlMap(("kick", "65")))];
        quest.Rewards = new QuestReward { Items = ["sword"], Xp = QuestBench.YamlMap(("combat", "105")) };

        Problems().Should().BeEmpty();
    }

    [Fact]
    public void AProblem_NamesThePackAndFile()
    {
        Quest("wheel").Giver = "village:nobody";

        Problems();

        var problem = _problems.All.Should().ContainSingle().Subject;
        problem.Pack.Should().Be("@test/village");
        problem.File.Should().Be("quests/wheel.yaml");
        problem.Message.Should().Contain("village:wheel").And.Contain("village:nobody");
    }

    [Fact]
    public void MissingIds_AreProblems()
    {
        var quest = Quest("wheel",
            new QuestObjective { Id = "a", Type = "kill", Target = "village:wolf" },
            new QuestObjective { Id = "b", Type = "collect", Target = "village:pelt" },
            new QuestObjective { Id = "c", Type = "visit", Target = "village:nowhere" },
            new QuestObjective { Id = "d", Type = "use", Ability = "heron" },
            new QuestObjective { Id = "e", Type = "check", If = QuestBench.Block("quest", QuestBench.YamlMap(("archery", "done"))) });
        quest.Prereqs.Class = "wizard";
        quest.Prereqs.QuestsCompleted = ["village:grain"];
        quest.Choice = "village:trade";
        quest.Offer = new QuestOffer { Enter = "village:gate" };
        quest.Rewards = new QuestReward { Items = ["crown"], Abilities = QuestBench.YamlMap(("fly", "10")) };
        quest.OnAccept = [QuestBench.Block("class", "bard")];

        var problems = string.Join("\n", Problems());

        foreach (var missing in new[]
                 {
                     "village:wolf", "village:pelt", "village:nowhere", "heron", "village:archery", "wizard",
                     "village:grain", "village:trade", "village:gate", "village:crown", "fly", "bard",
                 })
        {
            problems.Should().Contain(missing);
        }
    }

    [Fact]
    public void UnknownVocabulary_IsAProblem()
    {
        var quest = Quest("wheel", new QuestObjective { Id = "a", Type = "dance" });
        quest.Prereqs.If = QuestBench.Block("lacks_itme", "hoop");
        quest.OnAccept = [QuestBench.Block("giv_item", "hoop")];

        var problems = string.Join("\n", Problems());

        problems.Should().Contain("dance").And.Contain("lacks_itme").And.Contain("giv_item");
    }

    [Fact]
    public void ObjectivesMissingWhatTheirTypeNeeds_AreProblems()
    {
        Quest("wheel",
            new QuestObjective { Id = "a", Type = "respond", Npc = "village:miller" },
            new QuestObjective { Id = "b", Type = "act" },
            new QuestObjective { Id = "c", Type = "check" },
            new QuestObjective { Id = "d", Type = "use" },
            new QuestObjective { Id = "e", Type = "drill" });

        Problems().Should().HaveCount(5);
    }

    [Fact]
    public void AnOfferWord_NeedsAGiver()
    {
        Quest("wheel").Offer = new QuestOffer { Say = "work" };

        Problems().Should().ContainSingle().Which.Should().Contain("giver");
    }

    [Fact]
    public void TwoOffers_OnTheSameGiverAndWord_IsAProblem()
    {
        foreach (var id in new[] { "wheel", "grain" })
        {
            var quest = Quest(id);
            quest.Giver = "village:garrick";
            quest.Offer = new QuestOffer { Say = id == "wheel" ? "Work" : "work." };
        }

        Problems().Should().ContainSingle().Which.Should().Contain("village:wheel").And.Contain("village:grain");
    }

    [Fact]
    public void ACycleInQuestRequirements_IsAProblem()
    {
        Quest("a").Prereqs.QuestsCompleted = ["village:b"];
        Quest("b", new QuestObjective { Id = "wait", Type = "check", If = QuestBench.Block("quest", QuestBench.YamlMap(("c", "done"))) });
        Quest("c").Prereqs.If = QuestBench.Block("quest", QuestBench.YamlMap(("a", "done")));

        Problems().Should().ContainSingle().Which.Should().Contain("cycle");
    }

    [Fact]
    public void ALine_MustNameRealQuests_AndAQuestBelongsToOneLine()
    {
        Quest("ch1");
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1", "village:ch9"], PackName = "@test/village", SourceFile = "quests/main/line.yaml" });
        _bench.Lines.Register(new QuestLine { Id = "village:other", Chapters = ["village:ch1"], PackName = "@test/village", SourceFile = "quests/other/line.yaml" });

        var problems = Problems();

        problems.Should().HaveCount(2);
        string.Join("\n", problems).Should().Contain("village:ch9").And.Contain("village:other");
    }

    [Fact]
    public void AChoiceWithOneOption_IsOnlyAWarning()
    {
        _bench.Choices.Register(new QuestChoice { Id = "village:trade", PackName = "@test/village", SourceFile = "quests/trades/choice.yaml" });
        Quest("fighter").Choice = "village:trade";
        var validator = new QuestValidator(_bench.Quests, _bench.Choices, _bench.Lines, _bench.Rules, _catalog, _problems);

        validator.Collect();

        _problems.All.Should().BeEmpty();
        validator.Warnings.Should().ContainSingle().Which.Should().Contain("village:trade");
    }

    [Fact]
    public void PlayerText_MustBePlainAscii()
    {
        var quest = Quest("wheel");
        quest.Rewards = new QuestReward { Tell = "The last nail bends \u2014 just." };

        Problems().Should().ContainSingle().Which.Should().Contain("ASCII");
    }

    [Fact]
    public void Validate_Throws_ForAStrictPack_ListingEveryProblem()
    {
        Quest("wheel").Giver = "village:nobody";
        Quest("grain").Giver = "village:ghost";
        var validator = new QuestValidator(_bench.Quests, _bench.Choices, _bench.Lines, _bench.Rules, _catalog, _problems);

        var act = () => validator.Validate();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*village:nobody*").WithMessage("*village:ghost*").WithMessage("*quests/wheel.yaml*");
    }

    [Fact]
    public void Validate_OnlyWarns_ForALenientPack()
    {
        var quest = Quest("wheel");
        quest.Giver = "village:nobody";
        quest.Lenient = true;
        var validator = new QuestValidator(_bench.Quests, _bench.Choices, _bench.Lines, _bench.Rules, _catalog, _problems);

        var act = () => validator.Validate();

        act.Should().NotThrow();
        _problems.All.Should().ContainSingle();
    }

    private (List<string> Problems, IReadOnlyList<string> Warnings) Everything()
    {
        var validator = new QuestValidator(_bench.Quests, _bench.Choices, _bench.Lines, _bench.Rules, _catalog, _problems);
        validator.Collect();
        return (_problems.All.Select(p => p.Message).ToList(), validator.Warnings);
    }

    [Fact]
    public void ExperienceAndLevels_MustNameARealTrack()
    {
        var quest = Quest("wheel");
        quest.Rewards = new QuestReward { Xp = QuestBench.YamlMap(("combt", "105")) };
        quest.Prereqs.Level = new Dictionary<string, int> { ["majic"] = 5 };
        quest.Prereqs.If = QuestBench.Block("level", QuestBench.YamlMap(("stelth", "2")));

        var problems = string.Join("\n", Problems());

        problems.Should().Contain("combt").And.Contain("majic").And.Contain("stelth");
    }

    [Fact]
    public void ABareNumber_NeedsTheDefaultTrackToExist()
    {
        _catalog.Tracks.Remove("main");
        var quest = Quest("wheel");
        quest.Rewards = new QuestReward { Xp = "100" };
        quest.Prereqs.MinLevel = 3;

        var problems = Problems();

        problems.Should().HaveCount(2).And.OnlyContain(p => p.Contains("main"));
    }

    [Fact]
    public void RewardExperience_ThatIsNotANumber_IsAProblem()
    {
        Quest("wheel").Rewards = new QuestReward { Xp = QuestBench.YamlMap(("combat", "lots")) };

        Problems().Should().ContainSingle().Which.Should().Contain("xp");
    }

    [Fact]
    public void OlderObjectiveTypes_NeedTheirTarget()
    {
        Quest("wheel",
            new QuestObjective { Id = "a", Type = "kill" },
            new QuestObjective { Id = "b", Type = "collect" },
            new QuestObjective { Id = "c", Type = "visit" },
            new QuestObjective { Id = "d", Type = "deliver", Target = "village:hoop" },
            new QuestObjective { Id = "e", Type = "deliver", Npc = "village:garrick" });

        Problems().Should().HaveCount(5);
    }

    [Fact]
    public void ObjectiveIds_MustBeUniqueWithinAStage()
    {
        Quest("wheel", QuestBench.Milestone("step"), QuestBench.Milestone("other"), QuestBench.Milestone("step"));

        Problems().Should().ContainSingle().Which.Should().Contain("more than one objective 'step'");
    }

    [Fact]
    public void AMilestone_HappensOnce()
    {
        Quest("wheel", new QuestObjective { Id = "step", Type = "milestone", Count = 3 });

        Problems().Should().ContainSingle().Which.Should().Contain("count");
    }

    [Fact]
    public void AnOffer_NeedsAWordOrARoom()
    {
        var quest = Quest("wheel");
        quest.Giver = "village:garrick";
        quest.Offer = new QuestOffer { Tell = "'Mill cart threw a wheel.'" };

        Problems().Should().ContainSingle().Which.Should().Contain("say").And.Contain("enter");
    }

    [Fact]
    public void ADrill_NeedsADrillPartner_AndAnAbilityNeedsATargetThatTakesOne()
    {
        Quest("wheel",
            new QuestObjective { Id = "spar", Type = "drill", Npc = "village:garrick" },
            new QuestObjective { Id = "bash", Type = "use", Ability = "bash", On = "village:dummy" });

        var problems = Problems();

        problems.Should().HaveCount(2);
        problems.Should().Contain(p => p.Contains("spar") && p.Contains("village:garrick") && p.Contains("drill"));
        problems.Should().Contain(p => p.Contains("bash") && p.Contains("village:dummy"));
    }

    [Fact]
    public void WaitingForAQuestToOpen_IsNotACycle()
    {
        // A opens while B is active. B finishes when A is done. Nothing waits on itself.
        Quest("a").Prereqs.If = QuestBench.Block("quest", QuestBench.YamlMap(("b", "active")));
        Quest("b", new QuestObjective { Id = "wait", Type = "check", If = QuestBench.Block("quest", QuestBench.YamlMap(("a", "done"))) });

        Problems().Should().BeEmpty();
    }

    [Fact]
    public void GrantsAPlayerCouldFarm_AreWarnings()
    {
        var wheel = Quest("wheel",
            new QuestObjective { Id = "hoop", Type = "respond", Npc = "village:miller", Say = "wheel", Do = [QuestBench.Block("give_item", "hoop")] });
        wheel.OnAccept = [QuestBench.Block("gold", "50")];

        var (problems, warnings) = Everything();

        problems.Should().BeEmpty();
        warnings.Should().Contain(w => w.Contains("hoop") && w.Contains("if"));
        warnings.Should().Contain(w => w.Contains("on_accept") && w.Contains("abandon"));
    }

    [Fact]
    public void GuardedGrants_AndGrantsOnAQuestThatCannotBeDropped_AreQuiet()
    {
        var wheel = Quest("wheel",
            new QuestObjective { Id = "hoop", Type = "respond", Npc = "village:miller", Say = "wheel", If = QuestBench.Block("lacks_item", "hoop"), Do = [QuestBench.Block("give_item", "hoop")] });
        wheel.OnAccept = [QuestBench.Block("gold", "50")];
        wheel.Abandonable = false;

        Everything().Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Credit_IsSharedOrPersonal_AndOnlyAKillHasIt()
    {
        Quest("wheel",
            new QuestObjective { Id = "mine", Type = "kill", Target = "village:garrick", Credit = "personal" },
            new QuestObjective { Id = "ours", Type = "kill", Target = "village:garrick", Credit = "shared" },
            new QuestObjective { Id = "typo", Type = "kill", Target = "village:garrick", Credit = "solo" },
            new QuestObjective { Id = "walk", Type = "visit", Target = "village:mill", Credit = "personal" });

        var problems = Problems().ToList();

        problems.Should().HaveCount(2);
        problems.Should().Contain(p => p.Contains("'typo'") && p.Contains("solo") && p.Contains("shared") && p.Contains("personal"));
        problems.Should().Contain(p => p.Contains("'walk'") && p.Contains("credit"));
    }

    [Fact]
    public void ALootObjective_NeedsARealItem_AndARealMobIfItNamesOne()
    {
        Quest("wheel",
            new QuestObjective { Id = "fine", Type = "loot", Target = "village:hoop", From = "village:garrick" },
            new QuestObjective { Id = "any", Type = "loot", Target = "village:hoop" },
            new QuestObjective { Id = "bare", Type = "loot" },
            new QuestObjective { Id = "ghost", Type = "loot", Target = "village:hoop", From = "village:nobody" },
            new QuestObjective { Id = "held", Type = "collect", Target = "village:hoop", From = "village:garrick" });

        var problems = Problems().ToList();

        problems.Should().Contain(p => p.Contains("'bare'") && p.Contains("needs target"));
        problems.Should().Contain(p => p.Contains("'ghost'") && p.Contains("village:nobody"));
        problems.Should().Contain(p => p.Contains("'held'") && p.Contains("from") && p.Contains("loot"));
        problems.Should().NotContain(p => p.Contains("'fine'") || p.Contains("'any'"));
    }
}
