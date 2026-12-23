using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Combat;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Stats;

namespace Tapestry.Scripting.Tests.Modules;

/// <summary>
/// Pace against the real combat manager and the real swell clock, as the container wires them.
/// The router tests use stand-ins for both, so a wrong or missing wire would pass there.
/// </summary>
public class InteractionWiringTests
{
    private readonly InteractionScriptBench _bench = new();

    private void Register(string verb, string pace)
    {
        _bench.Load("globalThis.ran = globalThis.ran || []; tapestry.interactions.register({ verb: '" + verb
            + "', room: 'village:graves', pace: '" + pace + "', handler: function() { globalThis.ran.push('" + verb + "'); } });");
    }

    private Entity Warden()
    {
        var boss = _bench.Put(_bench.Graves, EntityTypes.Npc, "village:warden", "the swell-warden", "warden");
        boss.AddTag("npc");
        boss.Stats.BaseMaxHp = 200;
        boss.Stats.SetVital(VitalKind.Hp, 200);
        boss.SetProperty("swell_window", "telegraph-rung");
        boss.SetProperty("swell_tell", "full");
        boss.SetProperty("swell_baseline_gap_ticks", 2);
        boss.SetProperty("swell_jitter_ticks", 0);
        boss.SetProperty("swell_telegraph_ticks", 2);
        boss.SetProperty("swell_window_ticks", 4);
        boss.SetProperty("swell_line1_id", "sweep");
        boss.SetProperty("swell_line1_counter", "sidestep");
        boss.SetProperty("swell_line1_tell_full", "The warden winds up a wide SWEEP.");
        boss.SetProperty("swell_line2_id", "crush");
        boss.SetProperty("swell_line2_counter", "brace");
        boss.SetProperty("swell_line2_tell_full", "The warden rears for a CRUSH.");
        return boss;
    }

    private void Fight()
    {
        _bench.Player.AddTag("player");
        _bench.Player.Stats.BaseMaxHp = 100;
        _bench.Player.Stats.SetVital(VitalKind.Hp, 100);
        _bench.Provider.GetRequiredService<CombatManager>().Engage(_bench.Player, Warden()).Should().BeTrue();
    }

    [Fact]
    public void ACalmInteraction_IsRefused_OnceTheRealFightStarts()
    {
        Register("pick", "calm");
        _bench.Seal();

        _bench.Type("pick");
        _bench.Ran.Should().Be("pick");

        Fight();
        _bench.Type("pick");
        _bench.Ran.Should().Be("pick");
        _bench.Heard.Should().Contain(InteractionService.NotWhileFighting);
    }

    [Fact]
    public void WhileARealSwellIsOpen_ABattleInteractionIsHeld_AndAFreeOneRuns()
    {
        Register("haul", "battle");
        Register("knock", "free");
        _bench.Seal();
        Fight();
        var clock = _bench.Provider.GetRequiredService<SwellClockManager>();
        clock.AdvanceAll(0);
        clock.AdvanceAll(2);
        clock.IsActorInActiveSwell(_bench.Player.Id).Should().BeTrue("the test needs a swell to be open");

        _bench.Type("haul");
        _bench.Ran.Should().BeEmpty();
        _bench.Heard.Should().Contain(InteractionService.SwellOpen);

        _bench.Type("knock");
        _bench.Ran.Should().Be("knock");
    }
}
