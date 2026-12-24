using FluentAssertions;
using Tapestry.Engine.Quests;

namespace Tapestry.Engine.Tests.Quests;

public class QuestFileLoaderTests
{
    private readonly QuestRegistry _quests = new();
    private readonly QuestChoiceRegistry _choices = new();
    private readonly QuestLineRegistry _lines = new();
    private readonly QuestBootProblems _problems = new();

    private void Load(string yaml, bool lenient = false, string file = "quests/test.yaml")
    {
        new QuestFileLoader(_quests, _choices, _lines, _problems)
            .LoadFile(file, yaml, new QuestPackInfo("C:/packs/village", "@test/village", "village", lenient));
    }

    private const string Wheel = """
        id: wheel
        name: A Crooked Nail
        giver: garrick
        offer:
          say: work
          tell: "'Mill cart threw a wheel.'"
        prereqs:
          level: { combat: 2 }
          quests_completed: [grain]
          refuse: "Not yet."
        on_accept:
          - tell: "He hands you a list."
        stages:
          - id: errand
            tell: "Off you go."
            objectives:
              - id: hoop
                type: respond
                npc: miller
                say: wheel
                if: { lacks_item: hoop }
                do: [ { give_item: hoop } ]
              - id: home
                type: deliver
                npc: garrick
                target: hoop
              - id: far
                type: visit
                target: "other:crossroads"
        rewards:
          gold: 5
          items: [sword]
          xp: { combat: 105 }
          abilities: { kick: 65 }
          tell: "The last nail bends."
        """;

    [Fact]
    public void AQuestFile_LoadsWithItsNewFields()
    {
        Load(Wheel);

        _problems.All.Should().BeEmpty();
        var quest = _quests.Get("village:wheel")!;
        quest.Offer!.Say.Should().Be("work");
        quest.Prereqs.Level.Should().Contain("combat", 2);
        quest.OnAccept.Should().ContainSingle().Which.Should().ContainKey("tell");
        quest.Stages[0].Tell.Should().Be("Off you go.");
        quest.Stages[0].Objectives[0].If.Should().ContainKey("lacks_item");
        quest.Stages[0].Objectives[0].Do.Should().ContainSingle();
        quest.Rewards.TotalXp().Should().Be(105);
        quest.Rewards.AbilityIds().Should().Equal("kick");
        quest.PackNamespace.Should().Be("village");
        quest.PackDirectory.Should().Be("C:/packs/village");
        quest.SourceFile.Should().Be("quests/test.yaml");
    }

    [Fact]
    public void BareIds_GetThePackPrefix_AndFullIdsAreLeftAlone()
    {
        Load(Wheel);

        var quest = _quests.Get("village:wheel")!;
        quest.Giver.Should().Be("village:garrick");
        quest.Prereqs.QuestsCompleted.Should().Equal("village:grain");
        quest.Stages[0].Objectives[0].Npc.Should().Be("village:miller");
        quest.Stages[0].Objectives[1].Target.Should().Be("village:hoop");
        quest.Stages[0].Objectives[2].Target.Should().Be("other:crossroads");
    }

    [Fact]
    public void AnOldStyleQuestFile_StillLoads()
    {
        Load("""
            id: 'village:wheel'
            name: A Crooked Nail
            type: side
            giver: 'village:garrick'
            repeatable: false
            stages:
              - id: errand
                description: Go.
                objectives:
                  - id: home
                    type: deliver
                    npc: 'village:garrick'
                    target: 'village:hoop'
            rewards:
              xp: 100
              gold: 5
              abilities: [dodge]
            """);

        _problems.All.Should().BeEmpty();
        var quest = _quests.Get("village:wheel")!;
        quest.Rewards.TotalXp().Should().Be(100);
        quest.Rewards.AbilityIds().Should().Equal("dodge");
    }

    [Fact]
    public void AChoiceFile_RegistersAChoice()
    {
        Load("""
            kind: choice
            id: apprenticeship
            pick: one
            taken: "You've already taken an apprenticeship."
            """);

        _choices.Get("village:apprenticeship")!.Taken.Should().Be("You've already taken an apprenticeship.");
        _quests.All().Should().BeEmpty();
    }

    [Fact]
    public void ALineFile_RegistersALine()
    {
        Load("""
            kind: line
            id: main
            chapters: [first-dance, second-dance]
            """);

        _lines.Get("village:main")!.Chapters.Should().Equal("village:first-dance", "village:second-dance");
    }

    [Fact]
    public void ABrokenFile_IsAProblem_NotASilentSkip()
    {
        Load("id: wheel\nstages: [ this is not", file: "quests/errands/wheel/quest.yaml");

        _quests.All().Should().BeEmpty();
        var problem = _problems.All.Should().ContainSingle().Subject;
        problem.File.Should().Be("quests/errands/wheel/quest.yaml");
        problem.Lenient.Should().BeFalse();
    }

    [Fact]
    public void AMisspelledKey_IsAProblem()
    {
        Load("id: wheel\nname: Wheel\nofer: { say: work }\n");

        _problems.All.Should().ContainSingle().Which.Message.Should().Contain("ofer");
    }

    [Fact]
    public void AFileWithNoId_IsAProblem()
    {
        Load("name: Wheel\n");

        _problems.All.Should().ContainSingle().Which.Message.Should().Contain("id");
    }

    [Fact]
    public void TwoFilesWithTheSameId_IsAProblem()
    {
        Load("id: wheel\nname: One\n", file: "quests/a.yaml");
        Load("id: wheel\nname: Two\n", file: "quests/b.yaml");

        _problems.All.Should().ContainSingle().Which.Message.Should().Contain("quests/a.yaml");
    }

    [Fact]
    public void AnUnknownKind_IsAProblem()
    {
        Load("kind: saga\nid: main\n");

        _problems.All.Should().ContainSingle().Which.Message.Should().Contain("saga");
    }

    [Fact]
    public void ALenientPack_MarksItsProblemsLenient()
    {
        Load("name: Wheel\n", lenient: true);

        _problems.All.Should().ContainSingle().Which.Lenient.Should().BeTrue();
    }

    [Fact]
    public void KeysLeftBlank_LoadAsEmpty_NotAsNull()
    {
        Load("""
            id: wheel
            name: Wheel
            prereqs:
            on_accept:
            rewards:
            stages:
              - id: only
                description: Do it.
                objectives:
                  - id: step
                    type: milestone
                    do:
            """);

        _problems.All.Should().BeEmpty();
        var quest = _quests.Get("village:wheel")!;
        quest.Prereqs.Should().NotBeNull();
        quest.OnAccept.Should().BeEmpty();
        quest.Rewards.ToEffects().Should().BeEmpty();
        quest.Stages[0].Objectives[0].Do.Should().BeEmpty();
    }

    [Fact]
    public void AKillObjective_CanAskForPersonalCredit()
    {
        Load("""
            id: duel
            name: Duel
            stages:
              - id: only
                objectives:
                  - id: wolf
                    type: kill
                    target: wolf
                    credit: personal
            """);

        _quests.Get("village:duel")!.Stages[0].Objectives[0].IsPersonal.Should().BeTrue();
    }

    [Fact]
    public void ALootObjective_NamesItsItemAndItsMob_InPackShortIds()
    {
        Load("""
            id: proof
            name: Proof
            stages:
              - id: only
                objectives:
                  - id: pelt
                    type: loot
                    target: pelt
                    from: wolf
            """);

        var objective = _quests.Get("village:proof")!.Stages[0].Objectives[0];
        objective.Target.Should().Be("village:pelt");
        objective.From.Should().Be("village:wolf");
    }

    [Fact]
    public void Keywords_LoadOnAnOfferAndOnARespond()
    {
        Load("""
            id: crossing
            name: Crossing
            giver: miller
            offer:
              keywords: [river, far bank]
            stages:
              - id: only
                objectives:
                  - id: boat
                    type: respond
                    npc: miller
                    keywords: [boat, ferry, last crossing]
                    description: Ask the miller about the boat.
            """);

        _problems.All.Should().BeEmpty();
        var quest = _quests.Get("village:crossing")!;
        quest.Offer!.Keywords.Should().Equal("river", "far bank");
        quest.Stages[0].Objectives[0].Keywords.Should().Equal("boat", "ferry", "last crossing");
        quest.Stages[0].Objectives[0].Say.Should().BeNull();
    }

    [Fact]
    public void Keywords_WrittenAsOneWordAndNotAList_DoNotParse()
    {
        Load("""
            id: crossing
            name: Crossing
            stages:
              - id: only
                objectives:
                  - id: boat
                    type: respond
                    npc: miller
                    keywords: boat
            """);

        _problems.All.Should().ContainSingle().Which.Message.Should().Contain("does not parse");
        _quests.Get("village:crossing").Should().BeNull();
    }
}
