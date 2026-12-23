using FluentAssertions;
using Tapestry.Engine;
using Tapestry.Engine.Progression;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Tests.Rules;

public class BuiltinRulesTests
{
    private readonly RuleFakes _fakes = new();
    private readonly Entity _player = new("player", "Alice");

    private RuleContext Ctx => new(_player, "village");

    private static Dictionary<string, object?> Block(string key, object? value) => new() { [key] = value };

    // YAML hands nested maps over keyed by object, never by string.
    private static Dictionary<object, object> YamlMap(params (string Key, object Value)[] entries) =>
        entries.ToDictionary(e => (object)e.Key, e => e.Value);

    private bool Passes(string check, object? argument) => _fakes.BuildEngine().Passes(Ctx, Block(check, argument));

    private void Run(string effect, object? argument, EffectMode mode = EffectMode.Overflow) =>
        _fakes.BuildEngine().Run(Ctx, [Block(effect, argument)], mode);

    private void Carry(string templateId)
    {
        var item = new Entity("item", templateId);
        item.SetProperty(CommonProperties.TemplateId, templateId);
        _player.AddToContents(item);
    }

    [Fact]
    public void Class_MatchesThePlayersClass()
    {
        _player.SetProperty(CommonProperties.Class, "fighter");

        Passes("class", "fighter").Should().BeTrue();
        Passes("class", "hunter").Should().BeFalse();
        Passes("class_not", "villager").Should().BeTrue();
        Passes("class_not", "fighter").Should().BeFalse();
    }

    [Fact]
    public void Class_AcceptsAListOfClasses()
    {
        _player.SetProperty(CommonProperties.Class, "hunter");

        Passes("class", new List<object> { "fighter", "hunter" }).Should().BeTrue();
    }

    [Fact]
    public void Level_ReadsTheNamedTrack()
    {
        _player.SetProperty(ProgressionProperties.Level, new Dictionary<string, int> { ["combat"] = 5, ["main"] = 1 });

        Passes("level", YamlMap(("combat", "5"))).Should().BeTrue();
        Passes("level", YamlMap(("combat", "6"))).Should().BeFalse();
    }

    [Fact]
    public void Level_BareNumber_UsesTheConfiguredDefaultTrack()
    {
        _player.SetProperty(ProgressionProperties.Level, new Dictionary<string, int> { ["combat"] = 5 });
        Passes("level", "5").Should().BeFalse("the default track is main and the player is level 1 there");

        _fakes.Config.DefaultTrack = "combat";

        Passes("level", "5").Should().BeTrue();
    }

    [Fact]
    public void Level_TreatsAPlayerWithNoRecordedLevelAsLevelOne()
    {
        Passes("level", YamlMap(("combat", "1"))).Should().BeTrue();
        Passes("level", YamlMap(("combat", "2"))).Should().BeFalse();
    }

    [Fact]
    public void Ability_ChecksReadWhatThePlayerKnows()
    {
        _fakes.Proficiency.Learn(_player.Id, "kick", 65);

        Passes("has_ability", "kick").Should().BeTrue();
        Passes("lacks_ability", "kick").Should().BeFalse();
        Passes("has_ability", "bash").Should().BeFalse();
        Passes("lacks_ability", "bash").Should().BeTrue();
    }

    [Fact]
    public void Item_Checks_ResolveBareIdsAgainstThePack()
    {
        Carry("village:hoop");

        Passes("has_item", "hoop").Should().BeTrue();
        Passes("lacks_item", "hoop").Should().BeFalse();
        Passes("has_item", "other:hoop").Should().BeFalse();
        Passes("lacks_item", "sword").Should().BeTrue();
    }

    [Fact]
    public void HasItem_SeesWornGear()
    {
        var sword = new Entity("item", "a sword");
        sword.SetProperty(CommonProperties.TemplateId, "village:sword");
        _player.SetEquipment("wield", sword);

        Passes("has_item", "sword").Should().BeTrue();
    }

    [Fact]
    public void GiveItem_PutsTheItemWithThePlayer()
    {
        Run("give_item", "hoop");

        _fakes.Items.Grants.Should().ContainSingle()
            .Which.Should().Be((_player.Id, "village:hoop", GrantOutcome.Carried));
    }

    [Fact]
    public void GiveItem_Blocks_WhenTheItemWillNotFit()
    {
        _fakes.Items.TooHeavy.Add("village:anvil");
        var engine = _fakes.BuildEngine();

        var ran = engine.TryRun(Ctx, [Block("tell", "You take it."), Block("give_item", "anvil")], out var refusal);

        ran.Should().BeFalse();
        refusal.Should().Be(BuiltinRules.PackTooHeavy);
        _fakes.Items.Grants.Should().BeEmpty();
        _fakes.Messenger.Sent.Should().BeEmpty("a refused list applies none of its effects");
    }

    [Fact]
    public void GiveItem_InOverflowMode_DropsToTheFloorAndSaysSo()
    {
        _fakes.Items.TooHeavy.Add("village:anvil");

        Run("give_item", "anvil", EffectMode.Overflow);

        _fakes.Items.Grants.Should().ContainSingle().Which.Outcome.Should().Be(GrantOutcome.Floor);
        _fakes.Messenger.AllText.Should().Contain("lands at your feet");
    }

    [Fact]
    public void Xp_GrantsOnTheNamedTrack()
    {
        Run("xp", YamlMap(("combat", "105")));

        _fakes.Progression.Grants.Should().ContainSingle()
            .Which.Should().Be((_player.Id, 105, "combat", "quest"));
    }

    [Fact]
    public void Xp_BareNumber_GoesToTheDefaultTrack()
    {
        Run("xp", "250");

        _fakes.Progression.Grants.Should().ContainSingle().Which.Track.Should().Be("main");
    }

    [Fact]
    public void Gold_AddsGold()
    {
        Run("gold", "5");

        _fakes.Currency.Adds.Should().ContainSingle().Which.Should().Be((_player.Id, 5, "quest_reward"));
    }

    [Fact]
    public void Learn_TeachesAtTheStatedProficiency()
    {
        Run("learn", YamlMap(("bash", "72"), ("parry", "55")));

        _fakes.Proficiency.Known[(_player.Id, "bash")].Should().Be(72);
        _fakes.Proficiency.Known[(_player.Id, "parry")].Should().Be(55);
    }

    [Fact]
    public void Learn_RaisesButNeverLowers_AnAbilityAlreadyKnown()
    {
        _fakes.Proficiency.Learn(_player.Id, "bash", 80);
        _fakes.Proficiency.Learn(_player.Id, "parry", 10);

        Run("learn", YamlMap(("bash", "72"), ("parry", "55")));

        _fakes.Proficiency.Known[(_player.Id, "bash")].Should().Be(80);
        _fakes.Proficiency.Known[(_player.Id, "parry")].Should().Be(55);
    }

    [Fact]
    public void Learn_SetsACap_OnlyWhenOneIsWritten()
    {
        Run("learn", YamlMap(("kick", YamlMap(("proficiency", "65"), ("cap", "100"))), ("bash", "72")));

        _fakes.Proficiency.Known[(_player.Id, "kick")].Should().Be(65);
        _fakes.Proficiency.Caps.Should().ContainKey((_player.Id, "kick")).WhoseValue.Should().Be(100);
        _fakes.Proficiency.Caps.Should().NotContainKey((_player.Id, "bash"));
    }

    [Fact]
    public void Class_Effect_SetsTheClass()
    {
        Run("class", "fighter");

        _player.GetProperty<string>(CommonProperties.Class).Should().Be("fighter");
    }

    [Fact]
    public void Tell_SendsLinesWithTelnetLineEndings()
    {
        Run("tell", new List<object> { "First line.", "Second line." });

        _fakes.Messenger.Sent.Should().ContainSingle()
            .Which.Should().Be((_player.Id, "First line.\r\nSecond line.\r\n"));
    }

    [Fact]
    public void Tell_NormalizesBareNewlinesInsideABlock()
    {
        Run("tell", "One\nTwo");

        _fakes.Messenger.Sent.Should().ContainSingle().Which.Text.Should().Be("One\r\nTwo\r\n");
    }

    [Fact]
    public void Validate_FlagsBadArguments()
    {
        var engine = _fakes.BuildEngine();

        engine.ValidateChecks(Block("level", "five")).Should().ContainSingle();
        engine.ValidateEffects([Block("gold", "lots")]).Should().ContainSingle();
        engine.ValidateEffects([Block("learn", YamlMap(("bash", "seventy")))]).Should().ContainSingle();
        engine.ValidateEffects([Block("give_item", null)]).Should().ContainSingle();
    }

    [Fact]
    public void TwoItems_ThatFitAloneButNotTogether_AreRefusedWhole()
    {
        var fakes = new RuleFakes();
        var engine = fakes.BuildEngine();
        var player = new Entity("player", "Alice");
        fakes.Items.Room = 1;
        var effects = new[]
        {
            new Dictionary<string, object?> { ["give_item"] = "village:hoop" },
            new Dictionary<string, object?> { ["give_item"] = "village:anvil" },
        };

        engine.TryRun(new RuleContext(player, "village"), effects, out var refusal).Should().BeFalse();

        refusal.Should().Be(BuiltinRules.PackTooHeavy);
        fakes.Items.Grants.Should().BeEmpty();
    }
}
