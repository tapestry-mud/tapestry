using System.Collections.Generic;
using System.Linq;
using Tapestry.Engine.Text;
using Tapestry.Engine.Ui;
using Tapestry.Engine.Progression;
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
}

public class QuestService
{
    private readonly QuestRegistry _registry;
    private readonly QuestStateRepository _stateRepo;
    private readonly EventBus _eventBus;
    private readonly QuestConfig _config;
    private readonly IQuestScriptLoader? _scriptLoader;
    private readonly IQuestRewardDispatcher _rewards;
    private readonly IQuestPersistence _persistence;
    private readonly PanelRenderer _panels;
    private readonly OutputWidthService? _widths;

    // Tracks player entities by ID so AdvanceObjective/AbandonQuest can resolve them.
    private readonly Dictionary<Guid, Entity> _playerCache = new();

    public QuestService(
        QuestRegistry registry,
        QuestStateRepository stateRepo,
        EventBus eventBus,
        QuestConfig config,
        IQuestScriptLoader? scriptLoader,
        IQuestRewardDispatcher rewards,
        IQuestPersistence persistence,
        PanelRenderer? panels = null,
        OutputWidthService? widths = null)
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
    }

    public AcceptQuestResult AcceptQuest(Entity player, string questId, bool silent = false)
    {
        var def = _registry.Get(questId);
        if (def == null)
        {
            return AcceptQuestResult.NotFound;
        }

        var state = _stateRepo.GetOrCreate(player.Id);

        if (state.Active.Any(q => q.QuestId == questId))
        {
            return AcceptQuestResult.AlreadyActive;
        }

        if (state.Completed.Contains(questId) && !def.Repeatable)
        {
            return AcceptQuestResult.AlreadyCompleted;
        }

        if (!CheckPrereqs(player, def.Prereqs, state))
        {
            return AcceptQuestResult.PrereqNotMet;
        }

        if (def.Abandonable)
        {
            var abandonableActive = state.Active.Count(q =>
            {
                var d = _registry.Get(q.QuestId);
                return d == null || d.Abandonable;
            });
            if (abandonableActive >= _config.ActiveCap)
            {
                return AcceptQuestResult.CapReached;
            }
        }
        // Non-abandonable quests always bypass the cap -- no branch needed.

        _playerCache[player.Id] = player;

        var stage = def.Stages[0];
        var active = new ActiveQuest
        {
            QuestId = questId,
            StageIndex = 0,
            Objectives = stage.Objectives.Select(o => new QuestObjectiveState
            {
                ObjectiveId = o.Id,
                Current = 0,
                Required = o.Count,
            }).ToList(),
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

        _persistence.Save(player.Name, state);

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

        // A restored quest may have been accepted in a different server session.
        _playerCache[player.Id] = player;
        AdvanceObjective(player.Id, questId, objectiveId, 1);
        return true;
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
    }

    public void AdvanceMatchingObjectives(
        Guid playerId,
        string objectiveType,
        Func<QuestObjective, bool> objectiveMatches)
    {
        var state = _stateRepo.Get(playerId);
        if (state == null)
        {
            return;
        }

        foreach (var active in state.Active.ToList())
        {
            var def = _registry.Get(active.QuestId);
            if (def == null)
            {
                continue;
            }

            var stage = def.Stages[active.StageIndex];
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

                AdvanceObjective(playerId, active.QuestId, objDef.Id, 1);
            }
        }
    }

    public void AbandonQuest(Guid playerId, string questId)
    {
        var def = _registry.Get(questId);
        if (def == null || !def.Abandonable)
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

    private void AdvanceStage(ActiveQuest active, QuestDefinition def, int nextStageIndex, Guid playerId)
    {
        active.StageIndex = nextStageIndex;
        var nextStage = def.Stages[nextStageIndex];
        active.Objectives = nextStage.Objectives.Select(o => new QuestObjectiveState
        {
            ObjectiveId = o.Id,
            Current = 0,
            Required = o.Count,
        }).ToList();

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
    }

    private void CompleteQuest(Guid playerId, string questId, QuestState state, ActiveQuest active, QuestDefinition def)
    {
        state.Active.Remove(active);
        state.Completed.Add(questId);

        var player = _playerCache.GetValueOrDefault(playerId);
        if (player != null)
        {
            _rewards.Dispatch(player, def.Rewards);
        }

        _scriptLoader?.CallOnCompleted(questId, playerId);

        _eventBus.Publish(new GameEvent
        {
            Type = "quest.completed",
            SourceEntityId = playerId,
            Data =
            {
                ["questId"] = questId,
                ["rewardXp"] = def.Rewards.Xp,
                ["rewardGold"] = def.Rewards.Gold,
                ["rewardItems"] = def.Rewards.Items,
                ["rewardAbilities"] = def.Rewards.Abilities,
                ["classUnlock"] = def.Rewards.ClassUnlock,
            },
        });

        _persistence.Save(GetPlayerName(playerId), state);
    }

    private bool CheckPrereqs(Entity player, QuestPrereqs prereqs, QuestState state)
    {
        var levelMap = player.GetProperty<Dictionary<string, int>>(ProgressionProperties.Level);
        var level = levelMap != null && levelMap.TryGetValue("main", out var lvl) ? lvl : 0;
        if (level == 0)
        {
            level = 1;
        }

        if (level < prereqs.MinLevel)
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

        return true;
    }

    private string GetPlayerName(Guid playerId) =>
        _playerCache.TryGetValue(playerId, out var entity) ? entity.Name : playerId.ToString();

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
