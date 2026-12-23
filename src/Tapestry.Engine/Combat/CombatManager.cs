// src/Tapestry.Engine/Combat/CombatManager.cs
using Tapestry.Engine;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Alignment;
using Tapestry.Engine.Effects;
using Tapestry.Engine.Heartbeat;
using Tapestry.Engine.Stats;
using Tapestry.Shared;

namespace Tapestry.Engine.Combat;

public class CombatManager
{
    private readonly World _world;
    private readonly EventBus _eventBus;
    private readonly VitalsService _vitalsService;
    private readonly List<ICombatPhase> _phases;
    private readonly Random _random;
    private readonly AbilityRegistry? _abilityRegistry;
    private readonly ProficiencyManager? _proficiencyManager;
    private readonly SessionManager? _sessionManager;
    private readonly EffectManager? _effectManager;
    private readonly AlignmentManager? _alignmentManager;
    private readonly Dictionary<Guid, List<Guid>> _combatLists = new();
    private readonly Dictionary<Guid, long> _fleeCooldowns = new();
    private readonly Tapestry.Data.CombatSection _combatConfig;

    public CombatManager(World world, EventBus eventBus, VitalsService vitalsService, List<ICombatPhase>? phases = null,
        Random? random = null, AbilityRegistry? abilityRegistry = null,
        ProficiencyManager? proficiencyManager = null, SessionManager? sessionManager = null,
        EffectManager? effectManager = null, AlignmentManager? alignmentManager = null,
        Tapestry.Data.ServerConfig? config = null)
    {
        _world = world;
        _eventBus = eventBus;
        _vitalsService = vitalsService;
        _combatConfig = config?.Combat ?? new Tapestry.Data.CombatSection();
        _random = random ?? new Random();
        _abilityRegistry = abilityRegistry;
        _proficiencyManager = proficiencyManager;
        _sessionManager = sessionManager;
        _effectManager = effectManager;
        _alignmentManager = alignmentManager;

        if (phases != null)
        {
            _phases = phases.OrderBy(p => p.Priority).ToList();
        }
        else
        {
            _phases = new List<ICombatPhase>
            {
                new ResolveAutoAttacksPhase(),
                new ResolveStatusEffectsPhase(),
                new CheckWimpyPhase()
            }.OrderBy(p => p.Priority).ToList();
        }
    }

    /// <summary>
    /// A one-at-a-time encounter takes a player who is not fighting, against a mob that is free.
    /// </summary>
    public bool CanStartExclusive(Entity attacker, Entity target) =>
        attacker.Type == EntityTypes.Player
        && attacker.LocationRoomId != null && attacker.LocationRoomId == target.LocationRoomId
        && !IsInCombat(attacker.Id) && !IsInCombat(target.Id);

    public bool Engage(Entity attacker, Entity target, long currentTick = 0)
    {
        if (target.HasTag("no_kill"))
        {
            return false;
        }

        // A mob with encounter rules of its own is never the one who starts the fight.
        if (EncounterRules.For(attacker).OneAtATime)
        {
            return false;
        }

        var rules = EncounterRules.For(target);
        if (rules.OneAtATime && !CanStartExclusive(attacker, target))
        {
            return false;
        }

        if (rules.ObeysSafeRooms && attacker.LocationRoomId != null)
        {
            var room = _world.GetRoom(attacker.LocationRoomId);
            if (room != null && room.HasTag("safe"))
            {
                return false;
            }
        }

        if (HasFleeCooldown(attacker.Id, currentTick))
        {
            return false;
        }

        if (_combatLists.TryGetValue(attacker.Id, out var attackerList) && attackerList.Contains(target.Id))
        {
            return false;
        }

        AddToCombatList(attacker.Id, target.Id);
        AddToCombatList(target.Id, attacker.Id);

        _eventBus.Publish(new GameEvent
        {
            Type = "combat.engage",
            SourceEntityId = attacker.Id,
            TargetEntityId = target.Id,
            RoomId = attacker.LocationRoomId,
            SourceEntityName = attacker.Name,
            Data = new Dictionary<string, object?>
            {
                ["attackerName"] = attacker.Name,
                ["targetName"] = target.Name
            }
        });

        return true;
    }

    public bool IsInCombat(Guid entityId)
    {
        return _combatLists.TryGetValue(entityId, out var list) && list.Count > 0;
    }

    public Guid? GetPrimaryTarget(Guid entityId)
    {
        if (_combatLists.TryGetValue(entityId, out var list) && list.Count > 0)
        {
            return list[0];
        }
        return null;
    }

    /// <summary>
    /// Moves an opponent to the front of the combat list, making them the primary target.
    /// Used by taunt, rescue, threat mechanics, etc.
    /// </summary>
    public bool SetPrimaryTarget(Guid entityId, Guid newTargetId)
    {
        if (!_combatLists.TryGetValue(entityId, out var list) || !list.Contains(newTargetId))
        {
            return false;
        }
        list.Remove(newTargetId);
        list.Insert(0, newTargetId);
        return true;
    }

    public List<Guid> GetCombatList(Guid entityId)
    {
        if (_combatLists.TryGetValue(entityId, out var list))
        {
            return new List<Guid>(list);
        }
        return new List<Guid>();
    }

    public void RemoveFromCombat(Guid entityA, Guid entityB)
    {
        RemoveFromCombatList(entityA, entityB);
        RemoveFromCombatList(entityB, entityA);

        if (!IsInCombat(entityA))
        {
            PublishCombatEnd(entityA);
        }
        if (!IsInCombat(entityB))
        {
            PublishCombatEnd(entityB);
        }
    }

    public void RemoveEntityFromAllCombat(Guid entityId)
    {
        if (!_combatLists.TryGetValue(entityId, out var list))
        {
            return;
        }

        var opponents = new List<Guid>(list);
        foreach (var opponentId in opponents)
        {
            RemoveFromCombatList(opponentId, entityId);
            if (!IsInCombat(opponentId))
            {
                PublishCombatEnd(opponentId);
            }
        }

        _combatLists.Remove(entityId);
        PublishCombatEnd(entityId);
    }

    public List<Entity> GetCombatants()
    {
        var combatants = new List<Entity>();
        foreach (var entityId in _combatLists.Keys)
        {
            if (_combatLists[entityId].Count > 0)
            {
                var entity = _world.GetEntity(entityId);
                if (entity != null)
                {
                    combatants.Add(entity);
                }
            }
        }
        return combatants;
    }

    public bool AttemptFlee(Entity entity, PulseContext context)
    {
        if (entity.HasTag("no_flee"))
        {
            context.EventBus.Publish(new GameEvent
            {
                Type = "combat.flee.prevented",
                SourceEntityId = entity.Id,
                RoomId = entity.LocationRoomId,
                SourceEntityName = entity.Name,
                Data = new Dictionary<string, object?>
                {
                    ["entityName"] = entity.Name,
                    ["reason"] = "no_flee"
                }
            });
            return false;
        }

        if (entity.LocationRoomId == null)
        {
            return false;
        }

        var room = _world.GetRoom(entity.LocationRoomId);
        if (room == null)
        {
            return false;
        }

        var exits = room.AvailableExits().ToList();
        var safeExits = exits.Where(d =>
        {
            var exit = room.GetExit(d);
            if (exit == null) { return true; }
            var target = _world.GetRoom(exit.TargetRoomId);
            return target == null || !target.HasTag(Tapestry.Engine.Tags.EngineTags.NoWander);
        }).ToList();
        var candidates = safeExits.Count > 0 ? safeExits : exits;
        if (candidates.Count == 0)
        {
            context.EventBus.Publish(new GameEvent
            {
                Type = "combat.flee.failed",
                SourceEntityId = entity.Id,
                RoomId = entity.LocationRoomId,
                SourceEntityName = entity.Name,
                Data = new Dictionary<string, object?>
                {
                    ["entityName"] = entity.Name
                }
            });
            return false;
        }

        var direction = candidates[context.Random.Next(candidates.Count)];
        var fromRoom = entity.LocationRoomId;

        RemoveEntityFromAllCombat(entity.Id);
        _world.MoveEntity(entity, direction);
        _fleeCooldowns[entity.Id] = context.CurrentTick + _combatConfig.FleeCooldownTicks;

        // Fleeing burns movement (ROM-style); the mutator clamps at zero.
        _vitalsService.Apply(entity, VitalKind.Movement, -_combatConfig.FleeMoveCost, "flee");

        context.EventBus.Publish(new GameEvent
        {
            Type = "combat.flee",
            SourceEntityId = entity.Id,
            RoomId = fromRoom,
            SourceEntityName = entity.Name,
            Data = new Dictionary<string, object?>
            {
                ["entityName"] = entity.Name,
                ["fromRoom"] = fromRoom,
                ["toRoom"] = entity.LocationRoomId,
                ["direction"] = direction.ToString().ToLower()
            }
        });

        return true;
    }

    public bool HasFleeCooldown(Guid entityId, long currentTick)
    {
        if (_fleeCooldowns.TryGetValue(entityId, out var expiresAt))
        {
            return currentTick < expiresAt;
        }
        return false;
    }

    // Single flee decision shared by CheckWimpyPhase (players + NPCs on the pulse) and
    // MobAIManager.TryFlee (mob AI tick). Reads wimpy_pct on the 0-100 scale; the legacy
    // wimpy_threshold and flee_threshold keys are retired and never consulted here.
    public bool ShouldFlee(Entity entity, long currentTick)
    {
        if (entity.Stats.Hp <= 0)
        {
            return false;
        }
        var raw = entity.GetProperty<object>(CombatProperties.WimpyPct);
        if (raw == null)
        {
            return false;
        }
        var threshold = Convert.ToInt32(raw);
        if (threshold <= 0)
        {
            return false;
        }
        if (entity.Stats.MaxHp <= 0)
        {
            return false;
        }
        var hpPercent = (int)((double)entity.Stats.Hp / entity.Stats.MaxHp * 100);
        if (hpPercent > threshold)
        {
            return false;
        }
        return !HasFleeCooldown(entity.Id, currentTick);
    }

    public void HandleEntityDeath(Guid entityId, Guid? killerId)
    {
        var victim = _world.GetEntity(entityId);

        if (killerId.HasValue)
        {
            if (_alignmentManager != null)
            {
                _alignmentManager.Shift(killerId.Value, 0, "combat.kill",
                    new Dictionary<string, object?> { ["targetId"] = entityId.ToString() });
            }

            var killer = _world.GetEntity(killerId.Value);

            _eventBus.Publish(new GameEvent
            {
                Type = "combat.kill",
                SourceEntityId = killerId,
                TargetEntityId = entityId,
                RoomId = victim?.LocationRoomId ?? killer?.LocationRoomId,
                SourceEntityName = killer?.Name,
                Data = new Dictionary<string, object?>
                {
                    ["killerName"] = killer?.Name,
                    ["victimName"] = victim?.Name
                }
            });
        }

        if (victim != null && victim.Type == EntityTypes.Npc)
        {
            var killerEntity = killerId.HasValue ? _world.GetEntity(killerId.Value) : null;
            _eventBus.Publish(new GameEvent
            {
                Type = "mob.killed",
                SourceEntityId = killerId,
                TargetEntityId = entityId,
                RoomId = victim.LocationRoomId,
                SourceEntityName = killerEntity?.Name,
                Data = new Dictionary<string, object?>
                {
                    ["templateId"] = victim.GetProperty<string>(CommonProperties.TemplateId),
                    ["mobName"] = victim.Name,
                }
            });
        }

        RemoveEntityFromAllCombat(entityId);
    }

    private void AddToCombatList(Guid entityId, Guid opponentId)
    {
        if (!_combatLists.TryGetValue(entityId, out var list))
        {
            list = new List<Guid>();
            _combatLists[entityId] = list;
        }

        if (!list.Contains(opponentId))
        {
            list.Add(opponentId);
        }
    }

    private void RemoveFromCombatList(Guid entityId, Guid opponentId)
    {
        if (_combatLists.TryGetValue(entityId, out var list))
        {
            list.Remove(opponentId);
            if (list.Count == 0)
            {
                _combatLists.Remove(entityId);
            }
        }
    }

    private void PublishCombatEnd(Guid entityId)
    {
        var entity = _world.GetEntity(entityId);
        _eventBus.Publish(new GameEvent
        {
            Type = "combat.end",
            SourceEntityId = entityId,
            RoomId = entity?.LocationRoomId,
            SourceEntityName = entity?.Name
        });
    }
}
