using Tapestry.Engine;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Combat;

namespace Tapestry.Engine.Tests.Abilities;

/// <summary>
/// "hostile" is the one answer to "is using this on someone else an attack?". A pack
/// states it. When a pack says nothing, the old guess stands in so nothing authored
/// before the field existed changes.
/// </summary>
public class AbilityHostilityTests
{
    private static AbilityDefinition Ability(
        AbilityCategory category,
        bool? hostile = null,
        string? metadataKey = null,
        bool withEffect = false,
        string? commandName = null)
    {
        return new AbilityDefinition
        {
            Id = "thing",
            Name = "Thing",
            Type = AbilityType.Active,
            Category = category,
            Hostile = hostile,
            CommandName = commandName,
            Effect = withEffect ? new AbilityEffectDefinition { EffectId = "an_effect" } : null,
            Metadata = metadataKey == null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?> { [metadataKey] = "1d4" }
        };
    }

    [Fact]
    public void WhatThePackSays_Wins()
    {
        Assert.False(Ability(AbilityCategory.Skill, hostile: false).IsHostile);
        Assert.True(Ability(AbilityCategory.Spell, hostile: true, withEffect: true).IsHostile);
        Assert.False(Ability(AbilityCategory.Spell, hostile: false, metadataKey: "damage_dice").IsHostile);
    }

    [Fact]
    public void WhenThePackSaysNothing_ASkillIsHostile()
    {
        Assert.True(Ability(AbilityCategory.Skill).IsHostile);
    }

    [Fact]
    public void WhenThePackSaysNothing_ASpellIsHostileOnlyIfItDealsDamageAndHasNoEffectBlock()
    {
        Assert.True(Ability(AbilityCategory.Spell, metadataKey: "damage_dice").IsHostile);
        Assert.False(Ability(AbilityCategory.Spell, metadataKey: "damage_dice", withEffect: true).IsHostile);
        Assert.False(Ability(AbilityCategory.Spell, metadataKey: "heal_dice").IsHostile);
        Assert.False(Ability(AbilityCategory.Spell).IsHostile);
    }
}

/// <summary>
/// Which abilities become a word a player can type, and whether typing one starts a
/// fight. A spell is cast, so it gets no word of its own.
/// </summary>
public class AbilityCommandBridgeHostilityTests
{
    private readonly World _world = new();
    private readonly AbilityRegistry _abilities = new();
    private readonly CommandRegistry _commands = new();
    private readonly ProficiencyManager _proficiency;
    private readonly CombatManager _combat;
    private readonly Entity _player;
    private readonly Entity _guard;

    public AbilityCommandBridgeHostilityTests()
    {
        _proficiency = new ProficiencyManager(_world, _abilities);
        var eventBus = new EventBus();
        _combat = new CombatManager(_world, eventBus, vitalsService: new VitalsService(eventBus));

        var room = new Room("room:1", "Test Room", "A plain room.");
        _world.AddRoom(room);
        _player = new Entity(EntityTypes.Player, "Tester") { LocationRoomId = room.Id };
        _world.TrackEntity(_player);
        room.AddEntity(_player);
        _guard = new Entity(EntityTypes.Npc, "a guard") { LocationRoomId = room.Id };
        _guard.AddKeyword("guard");
        _world.TrackEntity(_guard);
        room.AddEntity(_guard);
    }

    private void Wire(params AbilityDefinition[] definitions)
    {
        foreach (var definition in definitions)
        {
            _abilities.Register(definition);
            _proficiency.Learn(_player.Id, definition.Id, 50);
        }
        var gameLoop = new GameLoop(null!, null!, null!, null!, null!, null!, null!, null!, null!);
        new AbilityCommandBridge(_abilities, _proficiency, _commands, _world, _combat, new SessionManager(), gameLoop).WireAll();
    }

    private static AbilityDefinition Define(string id, AbilityCategory category, bool? hostile = null, string? commandName = null)
    {
        return new AbilityDefinition
        {
            Id = id, Name = id, Type = AbilityType.Active, Category = category, Hostile = hostile, CommandName = commandName
        };
    }

    private void Type(string command, params string[] args)
    {
        _commands.Resolve(command)!.ActorHandler(new ActorContext
        {
            EntityId = _player.Id,
            RoomId = _player.LocationRoomId,
            RawInput = command + " " + string.Join(' ', args),
            Command = command,
            RawArgs = args
        });
    }

    private int Queued()
    {
        return (_player.GetProperty<List<object>>(AbilityProperties.QueuedActions) ?? new List<object>()).Count;
    }

    [Fact]
    public void ASpell_GetsNoCommandOfItsOwn()
    {
        Wire(Define("fireball", AbilityCategory.Spell), Define("kick", AbilityCategory.Skill));

        Assert.Null(_commands.Resolve("fireball"));
        Assert.NotNull(_commands.Resolve("kick"));
    }

    [Fact]
    public void ASpell_WhoseAuthorNamedACommand_GetsThatCommand()
    {
        Wire(Define("lay_on_hands", AbilityCategory.Spell, hostile: false, commandName: "lay"));

        Assert.NotNull(_commands.Resolve("lay"));
    }

    [Fact]
    public void AHostileSkill_AimedAtACreature_StartsTheFight()
    {
        Wire(Define("kick", AbilityCategory.Skill));

        Type("kick", "guard");

        Assert.True(_combat.IsInCombat(_player.Id));
        Assert.Equal(1, Queued());
    }

    [Fact]
    public void ASkillThatIsNotHostile_AimedAtACreature_IsUsedAndStartsNoFight()
    {
        Wire(Define("bandage", AbilityCategory.Skill, hostile: false));

        Type("bandage", "guard");

        Assert.False(_combat.IsInCombat(_player.Id));
        Assert.Equal(1, Queued());
    }
}
