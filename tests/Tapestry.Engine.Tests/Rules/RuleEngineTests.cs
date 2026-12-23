using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Tests.Rules;

public class RuleEngineTests
{
    private static RuleContext Ctx(string? pack = null) => new(new Entity("player", "Alice"), pack);

    private static Dictionary<string, object?> Block(params (string Key, object? Value)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Value);

    [Fact]
    public void Passes_IsTrue_WhenBlockIsNullOrEmpty()
    {
        var engine = new RuleEngine(new RuleRegistry());

        engine.Passes(Ctx(), null).Should().BeTrue();
        engine.Passes(Ctx(), Block()).Should().BeTrue();
    }

    [Fact]
    public void Passes_RequiresEveryCheckInTheBlock()
    {
        var registry = new RuleRegistry();
        registry.RegisterCheck("yes", (_, _) => true);
        registry.RegisterCheck("no", (_, _) => false);
        var engine = new RuleEngine(registry);

        engine.Passes(Ctx(), Block(("yes", null))).Should().BeTrue();
        engine.Passes(Ctx(), Block(("yes", null), ("no", null))).Should().BeFalse();
    }

    [Fact]
    public void Passes_HandsTheYamlArgumentToTheCheck()
    {
        var registry = new RuleRegistry();
        object? seen = null;
        registry.RegisterCheck("echo", (_, arg) => { seen = arg; return true; });
        var engine = new RuleEngine(registry);

        engine.Passes(Ctx(), Block(("echo", "hoop")));

        seen.Should().Be("hoop");
    }

    [Fact]
    public void Passes_IsFalse_ForACheckNobodyRegistered()
    {
        var engine = new RuleEngine(new RuleRegistry());

        engine.Passes(Ctx(), Block(("made_up", "x"))).Should().BeFalse();
    }

    [Fact]
    public void Run_AppliesEffectsInListOrder()
    {
        var registry = new RuleRegistry();
        var log = new List<string>();
        registry.RegisterEffect("note", new EffectDefinition { Apply = (_, arg, _) => log.Add((string)arg!) });
        var engine = new RuleEngine(registry);

        engine.Run(Ctx(), [Block(("note", "first")), Block(("note", "second"))], EffectMode.Overflow);

        log.Should().Equal("first", "second");
    }

    [Fact]
    public void TryRun_AppliesNothing_WhenAnyEffectIsBlocked()
    {
        var registry = new RuleRegistry();
        var applied = 0;
        registry.RegisterEffect("free", new EffectDefinition { Apply = (_, _, _) => applied++ });
        registry.RegisterEffect("stuck", new EffectDefinition
        {
            Apply = (_, _, _) => applied++,
            Blocker = (_, _) => "Make some room first.",
        });
        var engine = new RuleEngine(registry);

        var ran = engine.TryRun(Ctx(), [Block(("free", null)), Block(("stuck", null))], out var refusal);

        ran.Should().BeFalse();
        refusal.Should().Be("Make some room first.");
        applied.Should().Be(0);
    }

    [Fact]
    public void TryRun_AppliesEverything_WhenNothingIsBlocked()
    {
        var registry = new RuleRegistry();
        var modes = new List<EffectMode>();
        registry.RegisterEffect("free", new EffectDefinition { Apply = (_, _, mode) => modes.Add(mode) });
        var engine = new RuleEngine(registry);

        var ran = engine.TryRun(Ctx(), [Block(("free", null)), Block(("free", null))], out var refusal);

        ran.Should().BeTrue();
        refusal.Should().BeNull();
        modes.Should().Equal(EffectMode.Refuse, EffectMode.Refuse);
    }

    [Fact]
    public void Validate_NamesUnknownChecksAndEffects()
    {
        var registry = new RuleRegistry();
        registry.RegisterCheck("known", (_, _) => true);
        registry.RegisterEffect("known", new EffectDefinition { Apply = (_, _, _) => { } });
        var engine = new RuleEngine(registry);

        engine.ValidateChecks(Block(("known", null), ("lacks_itme", "x")))
            .Should().ContainSingle().Which.Should().Contain("lacks_itme");
        engine.ValidateEffects([Block(("known", null)), Block(("giv_item", "x"))])
            .Should().ContainSingle().Which.Should().Contain("giv_item");
    }

    [Fact]
    public void Validate_ReportsWhatAHandlerSaysIsWrongWithItsArgument()
    {
        var registry = new RuleRegistry();
        registry.RegisterCheck("level", (_, _) => true, arg => arg is string ? "level needs a map of track to number" : null);
        var engine = new RuleEngine(registry);

        engine.ValidateChecks(Block(("level", "5"))).Should().ContainSingle()
            .Which.Should().Contain("level needs a map");
    }

    [Fact]
    public void RegisterCheck_Twice_Throws_SoADuplicateCannotSilentlyWin()
    {
        var registry = new RuleRegistry();
        registry.RegisterCheck("same", (_, _) => true);

        var act = () => registry.RegisterCheck("same", (_, _) => false);

        act.Should().Throw<InvalidOperationException>().WithMessage("*same*");
    }

    [Fact]
    public void Ref_AddsThePackPrefix_OnlyToBareIds()
    {
        Ctx("village").Ref("hoop").Should().Be("village:hoop");
        Ctx("village").Ref("other:hoop").Should().Be("other:hoop");
        Ctx().Ref("hoop").Should().Be("hoop");
    }
}
