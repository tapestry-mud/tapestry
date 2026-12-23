using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Scripting;
using Tapestry.Shared;
using Tapestry.Scripting.Tests;

namespace Tapestry.Scripting.Tests.Modules;

public class QuestModuleTests
{
    private (JintRuntime rt, World world, QuestRegistry registry, ServiceProvider provider) BuildRuntimeFull()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        var provider = services.BuildServiceProvider();
        var rt = provider.GetRequiredService<JintRuntime>();
        rt.Initialize();
        return (rt, provider.GetRequiredService<World>(), provider.GetRequiredService<QuestRegistry>(), provider);
    }

    private (JintRuntime rt, World world, QuestRegistry registry) BuildRuntime()
    {
        var (rt, world, registry, _) = BuildRuntimeFull();
        return (rt, world, registry);
    }

    private static QuestDefinition MakeQuest(string id, string? hint = null) =>
        new()
        {
            Id = id,
            Name = "Test Quest",
            Type = "side",
            Abandonable = true,
            Stages =
            [
                new QuestStage
                {
                    Id = "stage-0",
                    Hint = hint,
                    Objectives =
                    [
                        new QuestObjective
                        {
                            Id = "obj-0",
                            Type = "kill",
                            Target = "goblin",
                            Count = 1,
                            Description = "Kill a goblin",
                        }
                    ]
                }
            ]
        };

    [Fact]
    public void GetStatus_ReportsWhereAQuestStands()
    {
        var (rt, world, registry) = BuildRuntime();
        registry.RegisterForTest(MakeQuest("test-status"));
        var player = new Entity("player", "Asker");
        world.TrackEntity(player);
        var call = $"tapestry.quests.getStatus('{player.Id}', 'test-status')";

        EsmTest.Eval(rt, call).Should().Be("open");
        EsmTest.Eval(rt, $"tapestry.quests.offer('{player.Id}', 'test-status')");
        EsmTest.Eval(rt, call).Should().Be("active");
        EsmTest.Eval(rt, call.Replace("test-status", "no-such-quest")).Should().Be("unknown");
    }

    [Fact]
    public void GetChoice_ListsOptionsWithTheirState()
    {
        var (rt, world, registry) = BuildRuntime();
        foreach (var id in new[] { "fighter", "hunter" })
        {
            var option = MakeQuest(id);
            option.Choice = "trade";
            registry.RegisterForTest(option);
        }
        var player = new Entity("player", "Chooser");
        world.TrackEntity(player);
        EsmTest.Eval(rt, $"tapestry.quests.offer('{player.Id}', 'fighter')");

        var summary = EsmTest.Eval(rt,
            $"tapestry.quests.getChoice('{player.Id}', 'trade').map(o => o.id + '=' + o.status).sort().join(',')");

        summary.Should().Be("fighter=active,hunter=closed");
    }

    [Fact]
    public void RegisterCheck_AddsAPackCheck_ThatReceivesItsYamlArgument()
    {
        var (rt, world, _, provider) = BuildRuntimeFull();
        var player = new Entity("player", "Checker");
        world.TrackEntity(player);
        EsmTest.Eval(rt, "tapestry.quests.registerCheck('name_is', (entityId, arg) => tapestry.world.getEntity(entityId).name === arg.name)");
        provider.GetRequiredService<Tapestry.Engine.Registration.RegistrationPolicy>().Resolve();
        var rules = provider.GetRequiredService<Tapestry.Engine.Rules.RuleEngine>();
        var context = new Tapestry.Engine.Rules.RuleContext(player);

        Dictionary<string, object?> Block(string name) =>
            new() { ["name_is"] = new Dictionary<object, object> { ["name"] = name } };

        rules.Passes(context, Block("Checker")).Should().BeTrue();
        rules.Passes(context, Block("Somebody")).Should().BeFalse();
    }

    [Fact]
    public void RegisterEffect_AddsAPackEffect()
    {
        var (rt, world, _, provider) = BuildRuntimeFull();
        var player = new Entity("player", "Doer");
        world.TrackEntity(player);
        EsmTest.Eval(rt, "tapestry.quests.registerEffect('mark', (entityId, arg) => tapestry.world.setProperty(entityId, 'marked', arg))");
        provider.GetRequiredService<Tapestry.Engine.Registration.RegistrationPolicy>().Resolve();
        var rules = provider.GetRequiredService<Tapestry.Engine.Rules.RuleEngine>();

        rules.Run(new Tapestry.Engine.Rules.RuleContext(player), [new Dictionary<string, object?> { ["mark"] = "yes" }], Tapestry.Engine.Rules.EffectMode.Overflow);

        player.GetProperty<string>("marked").Should().Be("yes");
    }

    [Fact]
    public void RecordMilestone_OnlyCreditsActiveStoryGoalsOnce()
    {
        var (rt, world, registry) = BuildRuntime();
        var quest = MakeQuest("test-story");
        quest.Stages[0].Objectives.Add(new QuestObjective { Id = "song", Type = "milestone" });
        registry.RegisterForTest(quest);
        var player = new Entity("player", "Singer");
        world.TrackEntity(player);
        var call = $"tapestry.quests.recordMilestone('{player.Id}', 'test-story', 'song')";
        EsmTest.Eval(rt, call).Should().Be(false);
        EsmTest.Eval(rt, $"tapestry.quests.offer('{player.Id}', 'test-story')");
        EsmTest.Eval(rt, call.Replace("'song'", "'obj-0'")).Should().Be(false);
        EsmTest.Eval(rt, call).Should().Be(true);
        EsmTest.Eval(rt, call).Should().Be(false);
    }

    [Fact]
    public void IsActive_ReturnsFalse_WhenQuestNotStarted()
    {
        var (rt, world, _) = BuildRuntime();

        var player = new Entity("player", "Rand");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        var result = EsmTest.Eval(rt, $"tapestry.quests.isActive('{playerId}', 'some-quest')");

        result.Should().Be(false);
    }

    [Fact]
    public void IsActive_ReturnsTrue_WhenQuestIsActive()
    {
        var (rt, world, registry) = BuildRuntime();

        var questDef = MakeQuest("test-quest-active");
        registry.RegisterForTest(questDef);

        var player = new Entity("player", "Rand");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'test-quest-active')");

        var result = EsmTest.Eval(rt, $"tapestry.quests.isActive('{playerId}', 'test-quest-active')");

        result.Should().Be(true);
    }

    [Fact]
    public void Offer_AcceptsQuest_WhenPrereqsMet()
    {
        var (rt, world, registry) = BuildRuntime();

        var questDef = MakeQuest("test-quest-offer");
        registry.RegisterForTest(questDef);

        var player = new Entity("player", "Mat");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'test-quest-offer')");

        var result = EsmTest.Eval(rt, $"tapestry.quests.isActive('{playerId}', 'test-quest-offer')");
        result.Should().Be(true);
    }

    [Fact]
    public void GetHint_ReturnsCurrentStageHint_WhenQuestIsActive()
    {
        var (rt, world, registry) = BuildRuntime();

        var questDef = MakeQuest("test-quest-gethint", hint: "check the old ruins");
        registry.RegisterForTest(questDef);

        var player = new Entity("player", "Perrin");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'test-quest-gethint')");

        var result = EsmTest.Eval(rt, $"tapestry.quests.getHint('{playerId}', 'test-quest-gethint')");

        result.Should().Be("check the old ruins");
    }

    [Fact]
    public void GetHint_ReturnsNull_WhenQuestIsNotActive()
    {
        var (rt, world, _) = BuildRuntime();

        var player = new Entity("player", "Egwene");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        var result = EsmTest.Eval(rt, $"tapestry.quests.getHint('{playerId}', 'nonexistent-quest')");

        result.Should().BeNull();
    }

    [Fact]
    public void GetActiveHints_ReturnsAllActiveQuestHints()
    {
        var (rt, world, registry) = BuildRuntime();

        var q1 = MakeQuest("hint-quest-1", hint: "first hint");
        var q2 = MakeQuest("hint-quest-2", hint: "second hint");
        registry.RegisterForTest(q1);
        registry.RegisterForTest(q2);

        var player = new Entity("player", "Moiraine");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'hint-quest-1')");
        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'hint-quest-2')");

        var result = EsmTest.Eval(rt, $"tapestry.quests.getActiveHints('{playerId}').length");

        result.Should().Be(2);
    }

    [Fact]
    public void Offer_WithSilentOption_DoesNotIncludeBannerTextInEvent()
    {
        var (rt, world, registry, provider) = BuildRuntimeFull();
        var eventBus = provider.GetRequiredService<EventBus>();

        var questDef = MakeQuest("silent-quest");
        registry.RegisterForTest(questDef);

        var player = new Entity("player", "Lan");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        GameEvent? capturedEvent = null;
        eventBus.Subscribe("quest.started", evt => { capturedEvent = evt; });

        EsmTest.Eval(rt, $"tapestry.quests.offer('{playerId}', 'silent-quest', {{ silent: true }})");

        capturedEvent.Should().NotBeNull();
        capturedEvent!.Data.ContainsKey("bannerText").Should().BeFalse();
    }

    [Fact]
    public void HasQuestMarker_ReturnsFalse_WhenNoMarkerSet()
    {
        var (rt, world, _) = BuildRuntime();

        var player = new Entity("player", "Nynaeve");
        world.TrackEntity(player);
        var playerId = player.Id.ToString();

        var result = EsmTest.Eval(rt, $"tapestry.quests.hasQuestMarker('{playerId}', 'some-template')");

        result.Should().Be(false);
    }

    [Fact]
    public void GetState_SaysWhichQuestIsAChapterOfALine()
    {
        var (rt, world, registry, provider) = BuildRuntimeFull();
        registry.RegisterForTest(MakeQuest("test-chapter"));
        registry.RegisterForTest(MakeQuest("test-errand"));
        provider.GetRequiredService<QuestLineRegistry>().Register(new QuestLine { Id = "test-main", Chapters = ["test-chapter"] });
        var player = new Entity("player", "Asker");
        world.TrackEntity(player);
        EsmTest.Eval(rt, $"tapestry.quests.offer('{player.Id}', 'test-chapter')");
        EsmTest.Eval(rt, $"tapestry.quests.offer('{player.Id}', 'test-errand')");

        var chapters = EsmTest.Eval(rt,
            $"tapestry.quests.getState('{player.Id}').active.filter(q => q.chapter).map(q => q.questId).join(',')");

        chapters.Should().Be("test-chapter");
    }

    [Fact]
    public void CreditKill_CountsTheKillForEveryoneThePackNames()
    {
        // MakeQuest is "kill a goblin", one needed.
        var (rt, world, registry) = BuildRuntime();
        registry.RegisterForTest(MakeQuest("test-hunt"));
        var killer = new Entity("player", "Killer");
        var friend = new Entity("player", "Friend");
        var goblin = new Entity("npc", "a goblin");
        goblin.SetProperty(CommonProperties.TemplateId, "goblin");
        world.TrackEntity(killer);
        world.TrackEntity(friend);
        world.TrackEntity(goblin);
        EsmTest.Eval(rt, $"tapestry.quests.offer('{killer.Id}', 'test-hunt')");
        EsmTest.Eval(rt, $"tapestry.quests.offer('{friend.Id}', 'test-hunt')");

        var counted = EsmTest.Eval(rt, $"tapestry.quests.creditKill('{goblin.Id}', '{killer.Id}', ['{killer.Id}', '{friend.Id}'])");

        counted.Should().Be(true);
        EsmTest.Eval(rt, $"tapestry.quests.getStatus('{killer.Id}', 'test-hunt')").Should().Be("done");
        EsmTest.Eval(rt, $"tapestry.quests.getStatus('{friend.Id}', 'test-hunt')").Should().Be("done");
        EsmTest.Eval(rt, $"tapestry.quests.creditKill('{goblin.Id}', '{killer.Id}', ['{killer.Id}'])").Should().Be(false, "one kill is credited once");
    }

    [Fact]
    public void CreditKill_OnSomethingThatIsNotAMob_DoesNothing()
    {
        var (rt, world, _) = BuildRuntime();
        var killer = new Entity("player", "Killer");
        var victim = new Entity("player", "Victim");
        world.TrackEntity(killer);
        world.TrackEntity(victim);

        EsmTest.Eval(rt, $"tapestry.quests.creditKill('{victim.Id}', '{killer.Id}', ['{killer.Id}'])").Should().Be(false);
        EsmTest.Eval(rt, $"tapestry.quests.creditKill('not-an-id', '{killer.Id}', [])").Should().Be(false);
    }
}
