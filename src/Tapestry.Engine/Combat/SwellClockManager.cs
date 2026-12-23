using Tapestry.Engine.Stats;
using Tapestry.Shared;

namespace Tapestry.Engine.Combat;

/// <summary>
/// The per-fight swell clock. Advanced every tick by SwellClockPulse. Reads all timing/content/
/// magnitude dials off the boss entity's properties, so a "tier" is data, not code. A swell boss is
/// any in-combat entity with a non-empty <c>swell_window</c> dial. Resolve (Task 5) is the one mutator.
/// </summary>
public class SwellClockManager
{
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly CombatManager _combat;
    private readonly WindowValidatorRegistry _validators;
    private readonly VitalsService _vitalsService;
    private readonly Random _random;
    private readonly Dictionary<Guid, SwellState> _fights = new();

    public SwellClockManager(
        World world,
        EventBus eventBus,
        CombatManager combat,
        WindowValidatorRegistry validators,
        VitalsService vitalsService,
        Random? random = null)
    {
        _world = world;
        _eventBus = eventBus;
        _combat = combat;
        _validators = validators;
        _vitalsService = vitalsService;
        _random = random ?? new Random();
    }

    public void AdvanceAll(long tick)
    {
        foreach (var boss in _combat.GetCombatants())
        {
            if (!IsSwellBoss(boss))
            {
                continue;
            }

            var state = EnsureFight(boss, tick);
            if (state == null)
            {
                continue;
            }

            Advance(boss, state, tick);
        }

        // Drop fights whose boss left combat or died. Publish "combat.swell.abandoned" so a
        // server-side listener can release the prompt hold even when the fight never reaches
        // Resolve (the boss killed by something outside the swell, or the player disengaging).
        var stale = _fights.Keys
            .Where(id => _world.GetEntity(id) is not { } e || !_combat.IsInCombat(id) || e.Stats.Hp <= 0)
            .ToList();
        foreach (var id in stale)
        {
            Abandon(id);
        }
    }

    private void Abandon(Guid bossId)
    {
        if (!_fights.Remove(bossId, out var fight)) { return; }
        _eventBus.Publish(new GameEvent
        {
            Type = "combat.swell.abandoned",
            SourceEntityId = bossId,
            Data = new Dictionary<string, object?> { ["targetId"] = fight.PlayerId.ToString() }
        });
    }

    private Guid? LiveTarget(Entity boss)
    {
        if (boss.Stats.Hp <= 0 || boss.LocationRoomId == null) { return null; }
        var id = _combat.GetPrimaryTarget(boss.Id);
        return id is Guid target && _world.GetEntity(target) is { } player
            && player.Stats.Hp > 0 && player.LocationRoomId == boss.LocationRoomId
            ? target : null;
    }

    private static bool IsSwellBoss(Entity e)
    {
        return !string.IsNullOrEmpty(e.GetProperty<string>("swell_window"));
    }

    private SwellState? EnsureFight(Entity boss, long tick)
    {
        var playerId = LiveTarget(boss);
        if (_fights.TryGetValue(boss.Id, out var existing))
        {
            if (existing.PlayerId == playerId) { return existing; }
            // Never pass another player's deadline, counter or prompt hold
            // to their replacement. Start the new target at baseline.
            Abandon(boss.Id);
        }

        if (playerId == null)
        {
            return null;
        }

        var state = new SwellState
        {
            Phase = SwellPhase.Baseline,
            PlayerId = playerId.Value,
            // A one-beat encounter opens straight away. There is no fight to pace.
            PhaseEndsAtTick = EncounterRules.For(boss).Continuous ? tick + NextBaselineGap(boss) : tick
        };
        _fights[boss.Id] = state;
        return state;
    }

    private long NextBaselineGap(Entity boss)
    {
        var gap = boss.GetProperty<int>("swell_baseline_gap_ticks");
        var jitter = boss.GetProperty<int>("swell_jitter_ticks");
        if (jitter > 0)
        {
            gap += _random.Next(-jitter, jitter + 1);
        }
        return Math.Max(1, gap);
    }

    private void Advance(Entity boss, SwellState state, long tick)
    {
        switch (state.Phase)
        {
            case SwellPhase.Baseline:
                if (tick >= state.PhaseEndsAtTick)
                {
                    EnterTelegraph(boss, state, tick);
                }
                break;
            case SwellPhase.Telegraph:
                if (tick >= state.PhaseEndsAtTick)
                {
                    // A premature commitment spends this beat. Resolve on the
                    // original impact tick without advertising a second chance.
                    if (state.CommittedVerb != null) { Resolve(boss, state, tick); }
                    else { EnterWindow(boss, state, tick); }
                }
                else if (state.Mode == "stretch" && tick >= state.DecelNextTick)
                {
                    EmitDecelBeat(boss, state, tick);
                }
                break;
            case SwellPhase.Window:
                if (state.CommittedVerb != null || tick >= state.PhaseEndsAtTick)
                {
                    Resolve(boss, state, tick);
                }
                break;
            case SwellPhase.Resolve:
                break;
        }
    }

    private void EnterTelegraph(Entity boss, SwellState state, long tick)
    {
        var pickLine2 = _random.Next(2) == 1;
        var prefix = pickLine2 ? "swell_line2" : "swell_line1";
        state.AttackLine = boss.GetProperty<string>($"{prefix}_id") ?? "";
        state.RequiredCounter = boss.GetProperty<string>($"{prefix}_counter") ?? "";
        state.Tell = boss.GetProperty<string>("swell_tell") ?? "full";
        state.Mode = boss.GetProperty<string>("swell_mode") ?? "stretch";
        state.CommittedVerb = null;
        state.ExtraWindowTicks = 0;
        state.Phase = SwellPhase.Telegraph;
        state.PhaseEndsAtTick = tick + Math.Max(1, boss.GetProperty<int>("swell_telegraph_ticks"));

        // Beat 0 carries the tell-valve wind-up (the identity read: full/shape/hidden).
        var text = ComposeTelegraph(boss, state, prefix);
        Publish("combat.swell.telegraph", boss, state, text, firstBeat: true);

        // Stretch: schedule the first decelerating cadence beat. Later beats wait longer (DecelGap),
        // so the wind-up decelerates across the telegraph budget - the playtest-winning feel, driven
        // by the per-tick clock. The auto-attack stays gated; the deceleration lives in these lines.
        state.DecelIdx = 0;
        state.DecelNextTick = tick + DecelGap(0);
    }

    private void EmitDecelBeat(Entity boss, SwellState state, long tick)
    {
        state.DecelIdx++;
        Publish("combat.swell.telegraph", boss, state, StretchCadenceLine(state.DecelIdx));
        state.DecelNextTick = tick + DecelGap(state.DecelIdx);
    }

    // Growing gaps so the wind-up decelerates (mirrors the spike's decelGap). Ticks, 100ms each.
    private static long DecelGap(int idx)
    {
        long[] gaps = { 2, 3, 4, 5, 6 };
        return idx < gaps.Length ? gaps[idx] : gaps[^1];
    }

    // Generic deceleration texture (the tempo feel, not boss identity - identity is the tell-valve
    // beat 0). Strict 7-bit ASCII, no em dashes.
    private static string StretchCadenceLine(int idx)
    {
        string[] lines =
        {
            "...the blow draws back, impossibly slow...",
            "...you read the arc of it...",
            "...time pulls like taffy...",
            "...the strike hangs at its apex...",
            "...and begins to fall..."
        };
        return idx - 1 < lines.Length ? lines[idx - 1] : "...still falling...";
    }

    private static string ComposeTelegraph(Entity boss, SwellState state, string prefix)
    {
        return state.Tell switch
        {
            "full" => boss.GetProperty<string>($"{prefix}_tell_full") ?? "The enemy winds up.",
            "shape" => boss.GetProperty<string>($"{prefix}_tell_shape") ?? "The enemy winds up.",
            _ => boss.GetProperty<string>("swell_tell_hidden") ?? "The enemy gathers something you cannot make out.",
        };
    }

    private void EnterWindow(Entity boss, SwellState state, long tick)
    {
        state.Phase = SwellPhase.Window;
        state.PhaseEndsAtTick = tick + Math.Max(1, boss.GetProperty<int>("swell_window_ticks")) + state.ExtraWindowTicks;
        // All encounters cue the timing. Only full coaching supplies the answer.
        Publish("combat.swell.window", boss, state, state.Tell == "full"
            ? $"An opening! [{state.RequiredCounter}]"
            : "An opening!");
    }

    /// <summary>True when this attacker/target pair is mid-swell (Telegraph/Window/Resolve) - the auto-attack skips.</summary>
    public bool IsAutoAttackSuppressed(Guid attackerId, Guid targetId)
    {
        return IsCombatSuppressed(attackerId, targetId);
    }

    /// <summary>True when this attacker/target pair is mid-swell (Telegraph/Window/Resolve). Covers both auto-attacks and ability resolution.</summary>
    public bool IsCombatSuppressed(Guid attackerId, Guid targetId)
    {
        return IsSwellingPhase(attackerId) || IsSwellingPhase(targetId);
    }

    /// <summary>True when the actor's primary-target boss is in an active swell (Telegraph/Window/Resolve).</summary>
    public bool IsActorInActiveSwell(Guid actorId)
    {
        var bossId = _combat.GetPrimaryTarget(actorId);
        if (bossId == null)
        {
            return false;
        }
        return _fights.TryGetValue(bossId.Value, out var state) && state.Phase != SwellPhase.Baseline;
    }

    /// <summary>True when the verb matches a known counter verb (line1 or line2) for this actor's boss.</summary>
    public bool IsKnownCounterVerb(Guid actorId, string verb)
    {
        var bossId = _combat.GetPrimaryTarget(actorId);
        if (bossId == null)
        {
            return false;
        }

        var boss = _world.GetEntity(bossId.Value);
        if (boss == null)
        {
            return false;
        }

        var c1 = boss.GetProperty<string>("swell_line1_counter");
        var c2 = boss.GetProperty<string>("swell_line2_counter");
        return string.Equals(verb, c1, StringComparison.OrdinalIgnoreCase)
            || string.Equals(verb, c2, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsSwellingPhase(Guid entityId)
    {
        return _fights.TryGetValue(entityId, out var state) && state.Phase != SwellPhase.Baseline;
    }

    // Pack-controlled support can widen a single opening, never the boss's
    // base timing. The first successful intervention owns this beat.
    public bool TryExtendWindow(Guid bossId, int ticks)
    {
        if (ticks <= 0 || !_fights.TryGetValue(bossId, out var state)
            || state.Phase is not (SwellPhase.Telegraph or SwellPhase.Window)
            || state.CommittedVerb != null || state.ExtraWindowTicks != 0
            || _world.GetEntity(bossId) is not { } boss || LiveTarget(boss) != state.PlayerId)
        {
            return false;
        }
        state.ExtraWindowTicks = ticks;
        if (state.Phase == SwellPhase.Window) { state.PhaseEndsAtTick += ticks; }
        return true;
    }

    public SwellCommitResult TryCommit(Guid actorId, string verb)
    {
        var bossId = _combat.GetPrimaryTarget(actorId);
        if (bossId == null || !_fights.TryGetValue(bossId.Value, out var state))
        {
            return SwellCommitResult.NoSwellHere;
        }
        if (state.PlayerId != actorId || _world.GetEntity(bossId.Value) is not { } boss
            || LiveTarget(boss) != actorId)
        {
            return SwellCommitResult.NotTarget;
        }
        if (state.CommittedVerb != null)
        {
            return SwellCommitResult.AlreadyCommitted;
        }
        if (state.Phase == SwellPhase.Telegraph &&
            !string.IsNullOrWhiteSpace(boss.GetProperty<string>("swell_early_whiff")) &&
            IsKnownCounterVerb(actorId, verb))
        {
            state.CommittedVerb = verb;
            return SwellCommitResult.TooEarly;
        }
        if (state.Phase != SwellPhase.Window)
        {
            return SwellCommitResult.NotInWindow;
        }
        state.CommittedVerb = verb;
        return SwellCommitResult.Accepted;
    }

    private void Resolve(Entity boss, SwellState state, long tick)
    {
        var premature = state.Phase == SwellPhase.Telegraph;
        state.Phase = SwellPhase.Resolve;

        var player = _world.GetEntity(state.PlayerId);
        var validator = _validators.Get(boss.GetProperty<string>("swell_window") ?? "");

        ValidationResult result;
        if (premature)
        {
            result = new ValidationResult
            {
                Outcome = WindowOutcome.Whiffed,
                NarrationKey = "whiffed",
                Narration = boss.GetProperty<string>("swell_early_whiff")
            };
        }
        else if (validator == null || player == null)
        {
            // Defensive: a swell boss must declare a registered validator. Treat absence as a weather.
            result = new ValidationResult { Outcome = WindowOutcome.Weathered, NarrationKey = "weathered" };
        }
        else
        {
            var context = BuildContext(boss, player, state);
            result = validator(context);
        }

        // Deliver the final beat and release the prompt before a lethal
        // outcome can move the character to a different room.
        var narration = result.Narration
            ?? boss.GetProperty<string>($"swell_narration_{result.NarrationKey}")
            ?? DefaultNarration(result.Outcome);
        Publish("combat.swell.resolve", boss, state, narration);
        var rules = EncounterRules.For(boss);

        // A harmless encounter uses the real timing and validator, but its outcome touches
        // no HP: no death, no corpse, no combat XP.
        if (rules.Lethal)
        {
            ApplyOutcome(boss, player, result.Outcome);
        }

        if (!rules.Continuous)
        {
            // One beat and it is over, whichever way it went.
            _fights.Remove(boss.Id);
            _combat.RemoveFromCombat(state.PlayerId, boss.Id);
            _eventBus.Publish(new GameEvent
            {
                Type = "combat.drill.finished",
                SourceEntityId = state.PlayerId,
                TargetEntityId = boss.Id,
                RoomId = boss.LocationRoomId,
                Data = new Dictionary<string, object?>
                {
                    ["success"] = result.Outcome == WindowOutcome.Countered,
                    ["templateId"] = boss.GetProperty<string>(CommonProperties.TemplateId),
                }
            });
            return;
        }

        // Back to Baseline; schedule the next swell.
        state.Phase = SwellPhase.Baseline;
        state.CommittedVerb = null;
        state.PhaseEndsAtTick = tick + NextBaselineGap(boss);
    }

    private CombatContext BuildContext(Entity boss, Entity player, SwellState state)
    {
        var (playerTier, _) = HealthTier.Get(player.Stats.Hp, player.Stats.MaxHp);
        var (bossTier, _) = HealthTier.Get(boss.Stats.Hp, boss.Stats.MaxHp);
        return new CombatContext
        {
            Actor = new ActorView(player.Id, playerTier),
            Target = new ActorView(boss.Id, bossTier),
            Phase = "swell",
            Swell = new SwellView(state.AttackLine, state.RequiredCounter, state.Tell, true),
            Command = new CommandView(state.CommittedVerb ?? "", boss.Id.ToString())
        };
    }

    private void ApplyOutcome(Entity boss, Entity? player, WindowOutcome outcome)
    {
        switch (outcome)
        {
            case WindowOutcome.Countered:
                ApplyDamage(boss, Pct(boss.Stats.MaxHp, boss.GetProperty<int>("swell_chunk_pct")), killer: player);
                break;
            case WindowOutcome.Whiffed:
                if (player != null)
                {
                    ApplyDamage(player, Pct(player.Stats.MaxHp, boss.GetProperty<int>("swell_whiff_pct")), killer: boss);
                }
                break;
            case WindowOutcome.Weathered:
                if (player != null)
                {
                    ApplyDamage(player, Pct(player.Stats.MaxHp, boss.GetProperty<int>("swell_weather_pct")), killer: boss);
                }
                break;
        }
    }

    private static int Pct(int max, int pct)
    {
        return Math.Max(0, max * pct / 100);
    }

    private void ApplyDamage(Entity victim, int amount, Entity? killer)
    {
        _vitalsService.Apply(victim, VitalKind.Hp, -amount, "combat.swell");
        if (victim.Stats.Hp <= 0)
        {
            _eventBus.Publish(new GameEvent
            {
                Type = "entity.vital.depleted",
                SourceEntityId = victim.Id,
                RoomId = victim.LocationRoomId,
                SourceEntityName = victim.Name,
                Data = new Dictionary<string, object?>
                {
                    ["vital"] = "hp",
                    ["killerId"] = killer?.Id.ToString()
                }
            });
        }
    }

    private static string DefaultNarration(WindowOutcome outcome)
    {
        return outcome switch
        {
            WindowOutcome.Countered => "You counter the blow.",
            WindowOutcome.Whiffed => "Your counter misses and the blow lands.",
            _ => "The blow lands.",
        };
    }

    private void Publish(string type, Entity boss, SwellState state, string text, bool firstBeat = false)
    {
        _eventBus.Publish(new GameEvent
        {
            Type = type,
            SourceEntityId = boss.Id,
            RoomId = boss.LocationRoomId,
            Data = new Dictionary<string, object?>
            {
                ["targetId"] = state.PlayerId.ToString(),
                ["firstBeat"] = firstBeat,
                ["counter"] = type == "combat.swell.window" && state.Tell == "full" ? state.RequiredCounter : null,
                ["text"] = text
            }
        });
    }
}
