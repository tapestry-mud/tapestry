using Tapestry.Engine;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Combat;

namespace Tapestry.Engine.Tests;

public class AbilityCommandBridgeTests
{
    private (AbilityCommandBridge bridge, CommandRegistry commands, AbilityRegistry abilities, ProficiencyManager proficiency, World world) Build()
    {
        var world = new World();
        var abilities = new AbilityRegistry();
        var proficiency = new ProficiencyManager(world, abilities);
        var commands = new CommandRegistry();
        var sessions = new SessionManager();
        var eventBus = new EventBus();
        var combat = new CombatManager(world, eventBus, vitalsService: new VitalsService(eventBus));

        var gameLoop = new GameLoop(null!, null!, null!, null!, null!, null!, null!, null!, null!);
        var bridge = new AbilityCommandBridge(abilities, proficiency, commands, world, combat, sessions, gameLoop);
        return (bridge, commands, abilities, proficiency, world);
    }

    [Fact]
    public void WireAll_RegistersCommandForEachActiveAbility()
    {
        var (bridge, commands, abilities, _, _) = Build();
        abilities.Register(new AbilityDefinition { Id = "kick", Name = "Kick", Type = AbilityType.Active, Category = AbilityCategory.Skill });
        abilities.Register(new AbilityDefinition { Id = "bash", Name = "Bash", Type = AbilityType.Active, Category = AbilityCategory.Skill });

        bridge.WireAll();

        Assert.NotNull(commands.Resolve("kick"));
        Assert.NotNull(commands.Resolve("bash"));
    }

    [Fact]
    public void WireAll_SkipsPassiveAbilities()
    {
        var (bridge, commands, abilities, _, _) = Build();
        abilities.Register(new AbilityDefinition { Id = "dodge", Name = "Dodge", Type = AbilityType.Passive, Category = AbilityCategory.Skill });

        bridge.WireAll();

        Assert.Null(commands.Resolve("dodge"));
    }

    [Fact]
    public void WireAll_GeneratedCommand_VisibleTo_ReturnsTrueWhenProficiencyAboveZero()
    {
        var (bridge, commands, abilities, proficiency, world) = Build();
        abilities.Register(new AbilityDefinition { Id = "kick", Name = "Kick", Type = AbilityType.Active, Category = AbilityCategory.Skill });

        bridge.WireAll();

        var player = new Entity("player", "Tester");
        world.TrackEntity(player);
        var reg = commands.Resolve("kick");

        Assert.False(reg!.VisibleTo!(player));

        proficiency.Learn(player.Id, "kick", 1);
        Assert.True(reg.VisibleTo!(player));
    }

    [Fact]
    public void WireAll_GeneratedCommand_VisibleTo_ReturnsFalseAfterForget()
    {
        var (bridge, commands, abilities, proficiency, world) = Build();
        abilities.Register(new AbilityDefinition { Id = "kick", Name = "Kick", Type = AbilityType.Active, Category = AbilityCategory.Skill });

        bridge.WireAll();

        var player = new Entity("player", "Tester");
        world.TrackEntity(player);
        proficiency.Learn(player.Id, "kick", 1);

        var reg = commands.Resolve("kick");
        Assert.True(reg!.VisibleTo!(player));

        proficiency.Forget(player.Id, "kick");
        Assert.False(reg.VisibleTo!(player));
    }

    [Fact]
    public void WireAll_RegistersAbilityCommandWithMobRole()
    {
        var (bridge, commands, abilities, _, _) = Build();
        // A skill: a spell gets no command of its own (it is cast).
        var abilityId = "test:headbutt";
        abilities.Register(new AbilityDefinition
        {
            Id = abilityId, Name = "Headbutt", Type = AbilityType.Active, Category = AbilityCategory.Skill, PackName = "test"
        });

        bridge.WireAll();

        var reg = commands.Resolve("headbutt", "mob");
        Assert.NotNull(reg);
        Assert.Contains("mob", reg!.Roles);
    }

    [Fact]
    public void WireAll_GeneratedCommand_HasBattlePace()
    {
        // Move 3a: ability bridge must generate pace:battle commands so the swell clock
        // intercepts them when a swell is active.
        var (bridge, commands, abilities, _, _) = Build();
        abilities.Register(new AbilityDefinition { Id = "kick", Name = "Kick", Type = AbilityType.Active, Category = AbilityCategory.Skill });

        bridge.WireAll();

        var reg = commands.Resolve("kick");
        Assert.NotNull(reg);
        Assert.Equal(Pace.Battle, reg!.Pace);
    }

    [Fact]
    public void ResolveTarget_NamedTargetMiss_InCombat_FallsBackToPrimaryTarget()
    {
        var world = new World();
        var abilities = new AbilityRegistry();
        var proficiency = new ProficiencyManager(world, abilities);
        var commands = new CommandRegistry();
        var sessions = new SessionManager();
        var eventBus = new EventBus();
        var combat = new CombatManager(world, eventBus, vitalsService: new VitalsService(eventBus));

        abilities.Register(new AbilityDefinition
        {
            Id = "kick",
            Name = "Kick",
            Type = AbilityType.Active,
            Category = AbilityCategory.Skill
        });

        var gameLoop = new GameLoop(null!, null!, null!, null!, null!, null!, null!, null!, null!);
        var bridge = new AbilityCommandBridge(abilities, proficiency, commands, world, combat, sessions, gameLoop);
        bridge.WireAll();

        // Set up a room and place player + mob in it
        var room = new Room("room:1", "Test Room", "A plain room.");
        world.AddRoom(room);

        var player = new Entity("player", "Tester");
        player.LocationRoomId = room.Id;
        world.TrackEntity(player);
        room.AddEntity(player);

        var mob = new Entity("npc", "Orc");
        mob.LocationRoomId = room.Id;
        world.TrackEntity(mob);
        room.AddEntity(mob);

        proficiency.Learn(player.Id, "kick", 1);

        // Engage combat so player has a primary target
        combat.Engage(player, mob);
        Assert.True(combat.IsInCombat(player.Id));
        Assert.Equal(mob.Id, combat.GetPrimaryTarget(player.Id));

        // Invoke kick with a target name that doesn't match anyone in the room
        var actorCtx = new ActorContext
        {
            EntityId = player.Id,
            RawInput = "kick goblin",
            Command = "kick",
            RawArgs = ["goblin"]
        };

        var reg = commands.Resolve("kick");
        Assert.NotNull(reg);
        reg!.ActorHandler(actorCtx);

        // Verify an action was queued targeting the mob (combat fallback)
        var queue = player.GetProperty<List<object>>(AbilityProperties.QueuedActions);
        Assert.NotNull(queue);
        Assert.Single(queue);
        var action = (Dictionary<string, object?>)queue![0];
        Assert.Equal(mob.Id.ToString(), action["targetEntityId"]?.ToString());
    }
}
