using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Quests;

/// <summary>The objective kinds a lesson is built from: winning a drill, and using an ability.</summary>
public class QuestWatcherLessonTests
{
    private readonly QuestBench _bench = new();
    private readonly Entity _dummy = new("npc", "a practice dummy");

    public QuestWatcherLessonTests()
    {
        _dummy.SetProperty(CommonProperties.TemplateId, "village:dummy");
        _bench.World.TrackEntity(_dummy);
        new QuestObjectiveWatcher(_bench.Service, _bench.States, _bench.Bus, _bench.World).Start();
    }

    private Entity Player => _bench.Player;

    private void Lesson(params QuestObjective[] objectives)
    {
        _bench.Add(new QuestDefinition { Id = "village:lesson", Name = "Lesson", Stages = [QuestBench.Stage("only", objectives)] });
        _bench.Service.AcceptQuest(Player, "village:lesson");
    }

    private void FinishDrill(bool success, string templateId = "village:dummy")
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "combat.drill.finished",
            SourceEntityId = Player.Id,
            TargetEntityId = _dummy.Id,
            Data = { ["success"] = success, ["templateId"] = templateId },
        });
    }

    private void Use(string abilityId, Guid? target = null)
    {
        _bench.Bus.Publish(new GameEvent
        {
            Type = "ability.used",
            SourceEntityId = Player.Id,
            TargetEntityId = target,
            Data = { ["abilityId"] = abilityId },
        });
    }

    [Fact]
    public void ADrillObjective_CompletesOnAWin_NotOnAMiss()
    {
        Lesson(new QuestObjective { Id = "counter", Type = "drill", Npc = "village:dummy" });

        FinishDrill(success: false);
        _bench.Service.IsActive(Player.Id, "village:lesson").Should().BeTrue();

        FinishDrill(success: true, templateId: "village:other");
        _bench.Service.IsActive(Player.Id, "village:lesson").Should().BeTrue();

        FinishDrill(success: true);
        _bench.Service.IsCompleted(Player.Id, "village:lesson").Should().BeTrue();
    }

    [Fact]
    public void AUseObjective_CompletesWhenTheAbilityIsUsed()
    {
        Lesson(new QuestObjective { Id = "bash", Type = "use", Ability = "bash" });

        Use("kick");
        _bench.Service.IsActive(Player.Id, "village:lesson").Should().BeTrue();

        Use("bash");
        _bench.Service.IsCompleted(Player.Id, "village:lesson").Should().BeTrue();
    }

    [Fact]
    public void AUseObjective_WithATarget_NeedsThatTarget()
    {
        Lesson(new QuestObjective { Id = "bash", Type = "use", Ability = "bash", On = "village:dummy" });

        Use("bash");
        _bench.Service.IsActive(Player.Id, "village:lesson").Should().BeTrue();

        Use("bash", _dummy.Id);
        _bench.Service.IsCompleted(Player.Id, "village:lesson").Should().BeTrue();
    }

    [Fact]
    public void Login_OffersTheLine_AndReadsChecksAgain()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:ch1",
            Name = "Chapter One",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "knows", Type = "check", If = QuestBench.Block("has_ability", "kick") })],
        });
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1"] });

        _bench.Bus.Publish(new GameEvent { Type = "player.login", SourceEntityId = Player.Id });
        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeTrue();

        // The world changed while the player was away, with no event to say so.
        _bench.Fakes.Proficiency.Learn(Player.Id, "kick", 1);
        _bench.Bus.Publish(new GameEvent { Type = "player.login", SourceEntityId = Player.Id });

        _bench.Service.IsCompleted(Player.Id, "village:ch1").Should().BeTrue();
    }

    [Fact]
    public void ANewCharacter_IsOfferedTheLine_WithoutLoggingIn()
    {
        // Character creation promotes the player in place. It never publishes player.login.
        _bench.Add(new QuestDefinition
        {
            Id = "village:ch1",
            Name = "Chapter One",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "reel", Type = "milestone" })],
        });
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1"] });

        _bench.Bus.Publish(new GameEvent { Type = "character.created", SourceEntityId = Player.Id });

        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeTrue();
    }

    [Fact]
    public void Collect_CountsWhatThePlayerHolds_NotHowOftenTheyPickItUp()
    {
        _bench.Add(new QuestDefinition
        {
            Id = "village:pelts",
            Name = "Pelts",
            Stages = [QuestBench.Stage("only", new QuestObjective { Id = "pelts", Type = "collect", Target = "village:pelt", Count = 2 })],
        });
        _bench.Service.AcceptQuest(Player, "village:pelts");
        var pelt = new Entity("item", "a pelt");
        pelt.SetProperty(CommonProperties.TemplateId, "village:pelt");
        Player.AddToContents(pelt);

        void PickUp() => _bench.Bus.Publish(new GameEvent
        {
            Type = "entity.item.picked_up",
            SourceEntityId = Player.Id,
            TargetEntityId = pelt.Id,
            Data = { ["templateId"] = "village:pelt" },
        });
        PickUp();
        PickUp();

        _bench.Service.IsCompleted(Player.Id, "village:pelts").Should().BeFalse();

        var second = new Entity("item", "a pelt");
        second.SetProperty(CommonProperties.TemplateId, "village:pelt");
        Player.AddToContents(second);
        PickUp();

        _bench.Service.IsCompleted(Player.Id, "village:pelts").Should().BeTrue();
    }

    [Fact]
    public void AChapterThatWasLocked_IsOfferedWhenItsRequirementComesTrue()
    {
        var chapter = _bench.Add(new QuestDefinition
        {
            Id = "village:ch1",
            Name = "Chapter One",
            Stages = [QuestBench.Stage("only", QuestBench.Milestone("reel"))],
        });
        chapter.Prereqs.If = QuestBench.Block("has_ability", "kick");
        _bench.Lines.Register(new QuestLine { Id = "village:main", Chapters = ["village:ch1"] });
        _bench.Bus.Publish(new GameEvent { Type = "player.login", SourceEntityId = Player.Id });
        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeFalse();

        _bench.Fakes.Proficiency.Learn(Player.Id, "kick", 1);
        _bench.Bus.Publish(new GameEvent { Type = "progression.level.up", SourceEntityId = Player.Id });

        _bench.Service.IsActive(Player.Id, "village:ch1").Should().BeTrue();
    }
}
