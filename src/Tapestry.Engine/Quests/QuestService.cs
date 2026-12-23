using System.Collections.Generic;
using System.Linq;
using Tapestry.Engine.Rules;
using Tapestry.Engine.Text;
using Tapestry.Engine.Ui;
using Tapestry.Shared;

namespace Tapestry.Engine.Quests;

public enum AcceptQuestResult
{
    Accepted,
    AlreadyActive,
    AlreadyCompleted,
    PrereqNotMet,
    CapReached,
    NotFound,

    /// <summary>The quest is one option of a choice and a different option was taken.</summary>
    ChoiceTaken,

    /// <summary>An accept grant could not apply, such as an item that will not fit. Nothing changed.</summary>
    Refused,
}

/// <summary>Where a quest stands for one player. Only Active and Done are stored; the rest are worked out.</summary>
public enum QuestStatus
{
    Unknown,
    Locked,
    Open,
    Active,
    Done,
    Closed,
}

/// <summary>Whether a respond or act objective would fire for a player right now.</summary>
public enum TriggerReadiness
{
    /// <summary>Not in the player's current stage of an active quest.</summary>
    NotCurrent,

    /// <summary>Current, but its condition does not pass.</summary>
    Blocked,

    Ready,

    /// <summary>Current and passing, but already done once. Firing it repeats its effects.</summary>
    ReadyAgain,

    /// <summary>
    /// Already done once, and its own condition passes again: what it gave has been lost, and
    /// firing it gives that back. An objective with no condition is never this.
    /// </summary>
    ReadyToRecover,
}

public enum TriggerOutcome
{
    /// <summary>Not this player's current objective, or its condition did not pass.</summary>
    NoMatch,
    Fired,

    /// <summary>Its effects could not apply. Nothing changed.</summary>
    Refused,
}

public sealed record QuestChoiceOption(QuestDefinition Quest, QuestStatus Status);

public class QuestService
{
    private const int MaxCheckPasses = 32;

    private readonly QuestRegistry _registry;
    private readonly QuestStateRepository _stateRepo;
    private readonly EventBus _eventBus;
    private readonly QuestConfig _config;
    private readonly IQuestScriptLoader? _scriptLoader;
    private readonly IQuestRewardDispatcher _rewards;
    private readonly IQuestPersistence _persistence;
    private readonly PanelRenderer _panels;
    private readonly OutputWidthService? _widths;
    private readonly RuleEngine? _rules;
    private readonly World? _world;
    private readonly QuestChoiceRegistry? _choices;
    private readonly QuestLineRegistry? _lines;

    // Fallback for callers built without a World. With one, players are always looked up live,
    // so a quest restored from a save pays out exactly like one accepted this session.
    private readonly Dictionary<Guid, Entity> _playerCache = new();
    private readonly HashSet<(Guid PlayerId, string QuestId)> _accepting = new();

    private readonly HashSet<Guid> _checking = new();
    private readonly HashSet<Guid> _recheck = new();

    public QuestService(
        QuestRegistry registry,
        QuestStateRepository stateRepo,
        EventBus eventBus,
        QuestConfig config,
        IQuestScriptLoader? scriptLoader,
        IQuestRewardDispatcher rewards,
        IQuestPersistence persistence,
        PanelRenderer? panels = null,
        OutputWidthService? widths = null,
        RuleEngine? rules = null,
        World? world = null,
        QuestChoiceRegistry? choices = null,
        QuestLineRegistry? lines = null)
    {
        _registry = registry;
        _stateRepo = stateRepo;
        _eventBus = eventBus;
        _config = config;
        _scriptLoader = scriptLoader;
        _rewards = rewards;
        _persistence = persistence;
        _panels = panels ?? new PanelRenderer();
        _widths = widths;
        _rules = rules;
        _world = world;
        _choices = choices;
        _lines = lines;

        if (_rules != null)
        {
            RegisterQuestRules(_rules.Registry);
        }
    }

    public AcceptQuestResult AcceptQuest(Entity player, string questId, bool silent = false)
    {
        return TryAccept(player, questId, out _, silent);
    }

    /// <param name="refusal">A line for the player when the result is Refused.</param>
    /// <param name="tell">Text sent ahead of the accept grants, such as the giver's offer line.</param>
    public AcceptQuestResult TryAccept(Entity player, string questId, out string? refusal, bool silent = false, object? tell = null)
    {
        refusal = null;
        var def = _registry.Get(questId);
        if (def == null)
        {
            return AcceptQuestResult.NotFound;
        }

        // Mobs walk into rooms and say words too. Quests are for players.
        if (player.Type != EntityTypes.Player)
        {
            return AcceptQuestResult.PrereqNotMet;
        }

        var state = _stateRepo.GetOrCreate(player.Id);

        // An accept grant can finish another quest, and a finished quest offers the lines
        // again. Until this accept lands, the quest counts as already taken.
        if (state.Active.Any(q => q.QuestId == questId) || _accepting.Contains((player.Id, questId)))
        {
            return AcceptQuestResult.AlreadyActive;
        }

        if (state.Completed.Contains(questId) && !def.Repeatable)
        {
            return AcceptQuestResult.AlreadyCompleted;
        }

        if (IsClosedByChoice(state, def))
        {
            return AcceptQuestResult.ChoiceTaken;
        }

        if (!CheckPrereqs(player, def, state))
        {
            return AcceptQuestResult.PrereqNotMet;
        }

        if (IsAbandonable(def))
        {
            var abandonableActive = state.Active.Count(q =>
            {
                var d = _registry.Get(q.QuestId);
                return d == null || IsAbandonable(d);
            });
            if (abandonableActive >= _config.ActiveCap)
            {
                return AcceptQuestResult.CapReached;
            }
        }
        // Non-abandonable quests always bypass the cap -- no branch needed.

        _playerCache[player.Id] = player;
        var context = new RuleContext(player, def.PackNamespace);

        // The player started this, so a grant that cannot land refuses the whole accept.
        var effects = new List<Dictionary<string, object?>>();
        if (tell != null)
        {
            effects.Add(new Dictionary<string, object?> { ["tell"] = tell });
        }
        effects.AddRange(def.OnAccept);
        _accepting.Add((player.Id, questId));
        try
        {
            if (_rules != null && !_rules.TryRun(context, effects, out refusal))
            {
                return AcceptQuestResult.Refused;
            }
        }
        finally
        {
            _accepting.Remove((player.Id, questId));
        }

        if (def.Stages.Count == 0)
        {
            // Nothing to do but take it: accepting is finishing.
            CompleteQuest(player.Id, questId, state, null, def);
            ReevaluateChecks(player);
            return AcceptQuestResult.Accepted;
        }

        var stage = def.Stages[0];
        var active = new ActiveQuest
        {
            QuestId = questId,
            StageIndex = 0,
            Objectives = NewObjectives(stage),
        };

        state.Active.Add(active);

        string? bannerText = null;
        if (!def.Secret && !silent)
        {
            var scriptSuppresses = def.Script != null && _scriptLoader != null
                && _scriptLoader.CallOnGranted(questId, player.Id);
            if (!scriptSuppresses)
            {
                bannerText = BuildBanner(player, def, active);
            }
        }
        else if (def.Script != null && _scriptLoader != null)
        {
            _scriptLoader.CallOnGranted(questId, player.Id);
        }

        var eventData = new Dictionary<string, object?> { ["questId"] = questId };
        if (bannerText != null)
        {
            eventData["bannerText"] = bannerText;
        }

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.started",
            SourceEntityId = player.Id,
            Data = eventData,
        });

        TellStage(context, stage);
        _persistence.Save(player.Name, state);
        ReevaluateChecks(player);

        return AcceptQuestResult.Accepted;
    }

    // Packs can record a one-time story beat. Engine-watched goals still require their events.
    public bool RecordMilestone(Entity player, string questId, string objectiveId)
    {
        var active = _stateRepo.Get(player.Id)?.Active.FirstOrDefault(q => q.QuestId == questId);
        if (active == null || !active.Objectives.Any(o => o.ObjectiveId == objectiveId && !o.Complete))
        {
            return false;
        }

        var stage = _registry.Get(questId)?.Stages.ElementAtOrDefault(active.StageIndex);
        if (stage?.Objectives.Any(o => o.Id == objectiveId && o.Type == "milestone" && o.Count == 1) != true)
        {
            return false;
        }

        _playerCache[player.Id] = player;
        AdvanceObjective(player.Id, questId, objectiveId, 1);
        return true;
    }

    /// <summary>Asks what <see cref="FireTrigger"/> would do, without doing it.</summary>
    public TriggerReadiness ReadyToTrigger(Entity player, string questId, string objectiveId)
    {
        var def = _registry.Get(questId);
        var active = _stateRepo.Get(player.Id)?.Active.FirstOrDefault(q => q.QuestId == questId);
        var objective = active == null
            ? null
            : def?.Stages.ElementAtOrDefault(active.StageIndex)?.Objectives.FirstOrDefault(o => o.Id == objectiveId);
        if (def == null || objective == null)
        {
            return TriggerReadiness.NotCurrent;
        }

        _playerCache[player.Id] = player;
        if (_rules != null && !_rules.Passes(new RuleContext(player, def.PackNamespace), objective.If))
        {
            return TriggerReadiness.Blocked;
        }
        var done = active!.Objectives.FirstOrDefault(o => o.ObjectiveId == objectiveId)?.Complete == true;
        if (!done)
        {
            return TriggerReadiness.Ready;
        }
        return objective.If is { Count: > 0 } ? TriggerReadiness.ReadyToRecover : TriggerReadiness.ReadyAgain;
    }

    /// <summary>
    /// Fires a respond or act objective the player just triggered: its condition, then its
    /// effects, all or none. Keeps working after the objective is complete for as long as its
    /// stage is current, so a lost errand item can be fetched again.
    /// </summary>
    public TriggerOutcome FireTrigger(Entity player, string questId, string objectiveId, out string? refusal)
    {
        refusal = null;
        var def = _registry.Get(questId);
        var active = _stateRepo.Get(player.Id)?.Active.FirstOrDefault(q => q.QuestId == questId);
        var objective = active == null
            ? null
            : def?.Stages.ElementAtOrDefault(active.StageIndex)?.Objectives.FirstOrDefault(o => o.Id == objectiveId);
        if (def == null || objective == null)
        {
            return TriggerOutcome.NoMatch;
        }

        _playerCache[player.Id] = player;
        var context = new RuleContext(player, def.PackNamespace);
        if (_rules != null)
        {
            if (!_rules.Passes(context, objective.If))
            {
                return TriggerOutcome.NoMatch;
            }
            if (!_rules.TryRun(context, objective.Do, out refusal))
            {
                return TriggerOutcome.Refused;
            }
        }

        AdvanceObjective(player.Id, questId, objectiveId, 1);
        return TriggerOutcome.Fired;
    }

    public void AdvanceObjective(Guid playerId, string questId, string objectiveId, int amount)
    {
        var state = _stateRepo.Get(playerId);
        if (state == null)
        {
            return;
        }

        var active = state.Active.FirstOrDefault(q => q.QuestId == questId);
        if (active == null)
        {
            return;
        }

        var obj = active.Objectives.FirstOrDefault(o => o.ObjectiveId == objectiveId);
        if (obj == null || obj.Complete)
        {
            return;
        }

        obj.Current = Math.Min(obj.Current + amount, obj.Required);

        _scriptLoader?.CallOnObjectiveAdvanced(questId, playerId, objectiveId, obj.Current, obj.Required);

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.objective.advanced",
            SourceEntityId = playerId,
            Data =
            {
                ["questId"] = questId,
                ["objectiveId"] = objectiveId,
                ["current"] = obj.Current,
                ["required"] = obj.Required,
            },
        });

        if (!active.Objectives.All(o => o.Complete))
        {
            _persistence.Save(GetPlayerName(playerId), state);
            return;
        }

        var def = _registry.Get(questId)!;
        var nextStageIndex = active.StageIndex + 1;

        if (nextStageIndex < def.Stages.Count)
        {
            AdvanceStage(active, def, nextStageIndex, playerId);
            _persistence.Save(GetPlayerName(playerId), state);
        }
        else
        {
            CompleteQuest(playerId, questId, state, active, def);
        }

        var player = ResolvePlayer(playerId);
        if (player != null)
        {
            ReevaluateChecks(player);
        }
    }

    /// <param name="total">
    /// When given, the objective's progress becomes this total (it never goes down) instead
    /// of going up by one. Used where the world can be counted, such as items held.
    /// </param>
    public void AdvanceMatchingObjectives(
        Guid playerId,
        string objectiveType,
        Func<QuestObjective, bool> objectiveMatches,
        Func<QuestObjective, int>? total = null)
    {
        var state = _stateRepo.Get(playerId);
        if (state == null)
        {
            return;
        }

        foreach (var active in state.Active.ToList())
        {
            var def = _registry.Get(active.QuestId);
            var stage = def?.Stages.ElementAtOrDefault(active.StageIndex);
            if (def == null || stage == null)
            {
                continue;
            }

            foreach (var objDef in stage.Objectives)
            {
                if (objDef.Type != objectiveType)
                {
                    continue;
                }

                if (!objectiveMatches(objDef))
                {
                    continue;
                }

                var amount = 1;
                if (total != null)
                {
                    var current = active.Objectives.FirstOrDefault(o => o.ObjectiveId == objDef.Id)?.Current ?? 0;
                    amount = total(objDef) - current;
                }
                if (amount > 0)
                {
                    AdvanceObjective(playerId, active.QuestId, objDef.Id, amount);
                }
            }
        }
    }

    // A kill between the engine's first word on it (combat.kill) and its last (mob.killed).
    private sealed class OpenKill
    {
        public Guid? Killer;
        public bool PackSpoke;
        public readonly HashSet<Guid> Credited = new();
    }

    private readonly Dictionary<Guid, OpenKill> _openKills = new();

    /// <summary>Kills announced once and not yet closed. Zero between kills.</summary>
    internal int OpenKills => _openKills.Count;

    /// <summary>
    /// The engine saw who struck the killing blow. This opens the kill. Nothing is credited
    /// yet, and nothing can be credited for a mob until this has happened.
    /// </summary>
    public void NoteKiller(Guid victimId, Guid killerId)
    {
        // Only a mob that is really there opens a kill, so a stray id cannot pile up here.
        if (_world != null && _world.GetEntity(victimId)?.Type != EntityTypes.Npc)
        {
            return;
        }
        if (!_openKills.TryGetValue(victimId, out var kill))
        {
            kill = _openKills[victimId] = new OpenKill();
        }
        kill.Killer = killerId;
    }

    /// <summary>
    /// The pack that owns combat has spoken for this kill, so the killer no longer falls back
    /// in on their own. Called on every credit, and alone when the pack's rules leave nobody
    /// eligible. False when the engine has not announced a kill of this mob.
    /// </summary>
    public bool SpeakForKill(Guid victimId)
    {
        if (!_openKills.TryGetValue(victimId, out var kill))
        {
            return false;
        }
        kill.PackSpoke = true;
        return true;
    }

    /// <summary>
    /// The pack that owns combat says this player took part in the kill. A shared kill
    /// objective counts for every player it names, a personal one only for the killer. The
    /// pack says so before it pays experience, so a quest that the experience opens cannot
    /// claim the kill that opened it. Once a pack has spoken for a kill its word is final:
    /// a killer it leaves out gets nothing.
    /// </summary>
    public void CreditKill(Guid victimId, string mobTemplateId, Guid playerId)
    {
        if (SpeakForKill(victimId) && _openKills[victimId] is { } kill && kill.Credited.Add(playerId))
        {
            CountKill(playerId, mobTemplateId, isKiller: playerId == kill.Killer);
        }
    }

    /// <summary>
    /// The engine's last word on a kill. If no pack spoke for it, the killer alone is credited.
    /// A mob with no template can match no objective, but its kill is still closed.
    /// </summary>
    public void CloseKill(Guid victimId, string? mobTemplateId, Guid? killerId)
    {
        var packSpoke = _openKills.Remove(victimId, out var kill) && kill.PackSpoke;
        if (!packSpoke && killerId.HasValue && !string.IsNullOrEmpty(mobTemplateId))
        {
            CountKill(killerId.Value, mobTemplateId, isKiller: true);
        }
    }

    private void CountKill(Guid playerId, string mobTemplateId, bool isKiller)
    {
        AdvanceMatchingObjectives(
            playerId,
            "kill",
            objective => objective.Target == mobTemplateId && (isKiller || !objective.IsPersonal));
    }

    /// <summary>
    /// Completes every check objective whose block now passes. Called after anything that
    /// changes what a check can read. Never polled.
    /// </summary>
    public void ReevaluateChecks(Entity player)
    {
        if (_rules == null)
        {
            return;
        }

        // Completing a check can complete a quest, which can satisfy another check.
        // A nested call asks the outer loop for one more pass.
        if (!_checking.Add(player.Id))
        {
            _recheck.Add(player.Id);
            return;
        }

        try
        {
            _playerCache[player.Id] = player;
            for (var pass = 0; pass < MaxCheckPasses; pass++)
            {
                _recheck.Remove(player.Id);
                var advanced = false;
                var state = _stateRepo.Get(player.Id);
                if (state == null)
                {
                    return;
                }

                foreach (var active in state.Active.ToList())
                {
                    var def = _registry.Get(active.QuestId);
                    var stage = def?.Stages.ElementAtOrDefault(active.StageIndex);
                    if (def == null || stage == null)
                    {
                        continue;
                    }

                    var context = new RuleContext(player, def.PackNamespace);
                    foreach (var objective in stage.Objectives.Where(o => o.Type == "check"))
                    {
                        var progress = active.Objectives.FirstOrDefault(o => o.ObjectiveId == objective.Id);
                        if (progress == null || progress.Complete || !_rules.Passes(context, objective.If))
                        {
                            continue;
                        }
                        AdvanceObjective(player.Id, def.Id, objective.Id, progress.Required);
                        advanced = true;
                    }
                }

                if (!advanced && !_recheck.Contains(player.Id))
                {
                    return;
                }
            }
        }
        finally
        {
            _checking.Remove(player.Id);
            _recheck.Remove(player.Id);
        }
    }

    /// <summary>
    /// Offers each line's first unfinished chapter. A chapter whose prereqs are not met yet
    /// simply waits for the next call.
    /// </summary>
    public void AdvanceLines(Entity player)
    {
        if (_lines == null)
        {
            return;
        }

        var state = _stateRepo.GetOrCreate(player.Id);
        foreach (var line in _lines.All())
        {
            var next = line.Chapters.FirstOrDefault(chapter => !state.Completed.Contains(chapter));
            if (next != null && state.Active.All(q => q.QuestId != next))
            {
                TryAccept(player, next, out _);
            }
        }
    }

    public void AbandonQuest(Guid playerId, string questId)
    {
        var def = _registry.Get(questId);
        if (def == null || !IsAbandonable(def))
        {
            return;
        }

        var state = _stateRepo.Get(playerId);
        if (state == null)
        {
            return;
        }

        state.Active.RemoveAll(q => q.QuestId == questId);

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.abandoned",
            SourceEntityId = playerId,
            Data = { ["questId"] = questId },
        });

        _persistence.Save(GetPlayerName(playerId), state);
    }

    public bool IsActive(Guid playerId, string questId) =>
        _stateRepo.Get(playerId)?.Active.Any(q => q.QuestId == questId) == true;

    public bool IsCompleted(Guid playerId, string questId) =>
        _stateRepo.Get(playerId)?.Completed.Contains(questId) == true;

    public QuestState? GetState(Guid playerId) => _stateRepo.Get(playerId);

    /// <summary>A chapter of a line cannot be dropped, whatever its file says.</summary>
    /// <summary>True when the quest is a chapter of a quest line.</summary>
    public bool IsChapter(string questId) => _lines?.IsChapter(questId) == true;

    /// <summary>
    /// A chapter of a line cannot be dropped, and neither can an option of a choice: dropping
    /// one would reopen the others, and a player could collect every option's grants.
    /// </summary>
    public bool IsAbandonable(QuestDefinition def) =>
        def.Abandonable && string.IsNullOrEmpty(def.Choice) && _lines?.IsChapter(def.Id) != true;

    public QuestStatus GetStatus(Entity player, string questId)
    {
        var def = _registry.Get(questId);
        if (def == null)
        {
            return QuestStatus.Unknown;
        }

        var state = _stateRepo.GetOrCreate(player.Id);
        if (state.Active.Any(q => q.QuestId == questId))
        {
            return QuestStatus.Active;
        }
        if (state.Completed.Contains(questId) && !def.Repeatable)
        {
            return QuestStatus.Done;
        }
        if (IsClosedByChoice(state, def))
        {
            return QuestStatus.Closed;
        }
        return CheckPrereqs(player, def, state) ? QuestStatus.Open : QuestStatus.Locked;
    }

    /// <summary>Every quest that names this choice, with where it stands for the player.</summary>
    public IReadOnlyList<QuestChoiceOption> GetChoice(Entity player, string choiceId)
    {
        return _registry.All()
            .Where(q => q.Choice == choiceId)
            .Select(q => new QuestChoiceOption(q, GetStatus(player, q.Id)))
            .ToList();
    }

    /// <summary>Taken: an option is active or done. With <paramref name="doneOnly"/>, an option is done.</summary>
    public bool IsChoiceTaken(Guid playerId, string choiceId, bool doneOnly = false)
    {
        var state = _stateRepo.Get(playerId);
        if (state == null)
        {
            return false;
        }

        foreach (var option in _registry.All().Where(q => q.Choice == choiceId))
        {
            if (state.Completed.Contains(option.Id))
            {
                return true;
            }
            if (!doneOnly && state.Active.Any(q => q.QuestId == option.Id))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsClosedByChoice(QuestState state, QuestDefinition def)
    {
        if (string.IsNullOrEmpty(def.Choice))
        {
            return false;
        }

        return _registry.All().Any(other =>
            other.Id != def.Id
            && other.Choice == def.Choice
            && (state.Completed.Contains(other.Id) || state.Active.Any(q => q.QuestId == other.Id)));
    }

    private void RegisterQuestRules(RuleRegistry registry)
    {
        registry.RegisterCheck("quest", (context, argument) =>
        {
            var wanted = RuleArgs.Map(argument);
            if (wanted == null)
            {
                return false;
            }
            foreach (var (questId, state) in wanted)
            {
                var status = GetStatus(context.Player, context.Ref(questId));
                var passes = RuleArgs.Str(state) switch
                {
                    "done" => status == QuestStatus.Done,
                    "active" => status == QuestStatus.Active,
                    "open" => status == QuestStatus.Open,
                    _ => false,
                };
                if (!passes)
                {
                    return false;
                }
            }
            return true;
        }, argument => StateMapProblem("quest", argument, "done", "active", "open"), replace: true, references: MapKeys("quest"));

        registry.RegisterCheck("choice", (context, argument) =>
        {
            var wanted = RuleArgs.Map(argument);
            if (wanted == null)
            {
                return false;
            }
            foreach (var (choiceId, state) in wanted)
            {
                var word = RuleArgs.Str(state);
                if (word != "taken" && word != "done")
                {
                    return false;
                }
                if (!IsChoiceTaken(context.Player.Id, context.Ref(choiceId), doneOnly: word == "done"))
                {
                    return false;
                }
            }
            return true;
        }, argument => StateMapProblem("choice", argument, "taken", "done"), replace: true, references: MapKeys("choice"));

        registry.RegisterEffect("offer", new EffectDefinition
        {
            Apply = (context, argument, mode) =>
            {
                foreach (var questId in RuleArgs.Strings(argument))
                {
                    TryAccept(context.Player, context.Ref(questId), out _);
                }
            },
        }, argument => RuleArgs.Strings(argument).Count == 0 ? "offer needs a quest id" : null, replace: true,
            references: argument => RuleArgs.Strings(argument).Select(id => new RuleReference("quest", id)));
    }

    private static ReferenceLister MapKeys(string kind)
    {
        return argument => (RuleArgs.Map(argument)?.Keys ?? []).Select(id => new RuleReference(kind, id));
    }

    private static string? StateMapProblem(string name, object? argument, params string[] states)
    {
        var map = RuleArgs.Map(argument);
        if (map == null || map.Count == 0)
        {
            return $"{name} needs a map of id to state, such as {{ some-id: {states[0]} }}";
        }
        foreach (var (id, state) in map)
        {
            if (!states.Contains(RuleArgs.Str(state)))
            {
                return $"{name}: '{id}' must be one of {string.Join(", ", states)}";
            }
        }
        return null;
    }

    private static List<QuestObjectiveState> NewObjectives(QuestStage stage)
    {
        return stage.Objectives.Select(o => new QuestObjectiveState
        {
            ObjectiveId = o.Id,
            Current = 0,
            Required = o.Count,
        }).ToList();
    }

    private void TellStage(RuleContext context, QuestStage stage)
    {
        if (stage.Tell != null && _rules != null)
        {
            _rules.Run(context, [new Dictionary<string, object?> { ["tell"] = stage.Tell }], EffectMode.Overflow);
        }
    }

    private void AdvanceStage(ActiveQuest active, QuestDefinition def, int nextStageIndex, Guid playerId)
    {
        active.StageIndex = nextStageIndex;
        var nextStage = def.Stages[nextStageIndex];
        active.Objectives = NewObjectives(nextStage);

        _scriptLoader?.CallOnStageAdvanced(def.Id, playerId, nextStageIndex);

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.stage.advanced",
            SourceEntityId = playerId,
            Data =
            {
                ["questId"] = def.Id,
                ["stageIndex"] = nextStageIndex,
            },
        });

        var player = ResolvePlayer(playerId);
        if (player != null)
        {
            TellStage(new RuleContext(player, def.PackNamespace), nextStage);
        }
    }

    private void CompleteQuest(Guid playerId, string questId, QuestState state, ActiveQuest? active, QuestDefinition def)
    {
        if (active != null)
        {
            state.Active.Remove(active);
        }
        state.Completed.Add(questId);

        var player = ResolvePlayer(playerId);
        if (player != null)
        {
            _rewards.Dispatch(player, def.Rewards, def.PackNamespace);
        }

        _scriptLoader?.CallOnCompleted(questId, playerId);

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.completed",
            SourceEntityId = playerId,
            Data =
            {
                ["questId"] = questId,
                ["rewardXp"] = def.Rewards.TotalXp(),
                ["rewardGold"] = def.Rewards.Gold,
                ["rewardItems"] = def.Rewards.Items,
                ["rewardAbilities"] = def.Rewards.AbilityIds().ToList(),
                ["classUnlock"] = def.Rewards.Class ?? def.Rewards.ClassUnlock,
            },
        });

        _persistence.Save(GetPlayerName(playerId), state);

        if (player != null)
        {
            AdvanceLines(player);
        }
    }

    private bool CheckPrereqs(Entity player, QuestDefinition def, QuestState state)
    {
        var prereqs = def.Prereqs;
        var context = new RuleContext(player, def.PackNamespace);

        if (prereqs.MinLevel > 0)
        {
            // A bare level reads the configured default track. Without a rule engine there is
            // no configuration to read, so it falls back to the original track.
            var met = _rules != null
                ? _rules.Passes(context, new Dictionary<string, object?> { ["level"] = prereqs.MinLevel })
                : BuiltinRules.LevelOn(player, "main") >= prereqs.MinLevel;
            if (!met)
            {
                return false;
            }
        }

        if (prereqs.Level.Any(pair => BuiltinRules.LevelOn(player, pair.Key) < pair.Value))
        {
            return false;
        }

        // Class is stored via CommonProperties.Class ("class") key
        if (prereqs.Class != null)
        {
            var playerClass = player.GetProperty<string>(CommonProperties.Class);
            if (playerClass != prereqs.Class)
            {
                return false;
            }
        }

        if (prereqs.QuestsCompleted.Any(qid => !state.Completed.Contains(qid)))
        {
            return false;
        }

        if (prereqs.QuestsNotCompleted.Any(qid => state.Completed.Contains(qid)))
        {
            return false;
        }

        if (prereqs.If != null && (_rules == null || !_rules.Passes(context, prereqs.If)))
        {
            return false;
        }

        return true;
    }

    private Entity? ResolvePlayer(Guid playerId) =>
        _world?.GetEntity(playerId) ?? _playerCache.GetValueOrDefault(playerId);

    private string GetPlayerName(Guid playerId) => ResolvePlayer(playerId)?.Name ?? playerId.ToString();

    private string BuildBanner(Entity player, QuestDefinition quest, ActiveQuest active)
    {
        var effective = _widths?.Resolve(player) ?? 0;
        var width = effective > 0 ? Math.Min(80, effective) : 80;
        var stage = quest.Stages[active.StageIndex];
        var title = "New Quest: " + quest.Name;
        var kind = $"({quest.Type ?? "side"})";
        var rows = new List<Row>();

        void AddText(string text)
        {
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line)) { continue; }
                rows.Add(new TextRow { Content = " " + line, Wrap = true });
            }
        }

        if (title.Length + kind.Length + 5 <= width)
        {
            rows.Add(new TitleRow { Left = title, Right = kind });
        }
        else
        {
            AddText($"{title} {kind}");
        }
        if (!stage.Objectives.Any(o => o.Description == stage.Description))
        {
            AddText(stage.Description);
        }
        foreach (var objective in active.Objectives)
        {
            var description = stage.Objectives.FirstOrDefault(o => o.Id == objective.ObjectiveId)?.Description;
            if (string.IsNullOrWhiteSpace(description)) { description = objective.ObjectiveId; }
            AddText($"[{objective.Current}/{objective.Required}] {description}");
        }

        return "\r\n" + _panels.Render(new Panel
        {
            Width = width,
            Sections = [
                new Section { Rows = rows },
                new Section { Rows = [new FooterRow { Content = " QUESTS to track" }] }
            ]
        }) + "\r\n";
    }
}
