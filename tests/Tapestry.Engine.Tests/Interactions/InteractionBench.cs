using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Tests.Rules;
using Tapestry.Shared;

namespace Tapestry.Engine.Tests.Interactions;

/// <summary>A small world, a real router and a real interaction service, with a fake wire.</summary>
internal sealed class InteractionBench
{
    public World World { get; } = new();
    public EventBus Bus { get; } = new();
    public CommandRegistry Commands { get; } = new();
    public SessionManager Sessions { get; } = new();
    public InteractionRegistry Registry { get; } = new();
    public RuleFakes.FakeMessenger Messenger { get; } = new();
    public BadInputTracker BadInput { get; } =
        new(Microsoft.Extensions.Logging.Abstractions.NullLogger<BadInputTracker>.Instance, null);
    public InteractionService Service { get; }
    public CommandRouter Router { get; }
    public Room Graves { get; } = new("village:graves", "The Graves", "Quiet.");
    public Room Orchard { get; } = new("village:orchard", "The Orchard", "Green.");
    public Entity Player { get; } = new(EntityTypes.Player, "Alice");
    public FakeConnection Wire { get; } = new();

    /// <summary>What each interaction that ran was called, in order.</summary>
    public List<string> Ran { get; } = new();

    public InteractionBench(Func<Guid, bool>? inSwell = null, Func<Guid, bool>? inCombat = null)
    {
        World.AddRoom(Graves);
        World.AddRoom(Orchard);
        World.TrackEntity(Player);
        Graves.AddEntity(Player);
        Sessions.Add(new PlayerSession(Wire, Player));
        Service = new InteractionService(Registry, World, Bus, Messenger, new VisibilityFilter(), inSwell, inCombat);
        Service.Start();
        Router = new CommandRouter(Commands, Sessions, World, BadInput, interactions: Service);
    }

    /// <summary>Everything the player was sent, by either path.</summary>
    public string Heard => string.Concat(Wire.SentText) + Messenger.AllText;

    public Entity Put(Room room, string type, string templateId, string name, params string[] keywords)
    {
        var entity = Make(type, templateId, name, keywords);
        room.AddEntity(entity);
        return entity;
    }

    public Entity Carry(string templateId, string name, params string[] keywords)
    {
        var entity = Make(EntityTypes.Item, templateId, name, keywords);
        Player.AddToContents(entity);
        return entity;
    }

    private Entity Make(string type, string templateId, string name, string[] keywords)
    {
        var entity = new Entity(type, name);
        entity.SetProperty(CommonProperties.TemplateId, templateId);
        foreach (var keyword in keywords)
        {
            entity.AddKeyword(keyword);
        }
        World.TrackEntity(entity);
        return entity;
    }

    /// <summary>Registers an interaction that applies unless told otherwise, and records its name when it runs.</summary>
    public Interaction Add(
        string name,
        InteractionPlace place,
        string placeId,
        string? verb = null,
        string? command = null,
        Func<Entity, InteractionCheck>? check = null,
        string owner = "village",
        InteractionPace pace = InteractionPace.Free,
        bool hidden = false,
        int priority = 0)
    {
        var interaction = new Interaction
        {
            Name = name,
            Owner = owner,
            Verb = verb,
            Command = command,
            Place = place,
            PlaceId = placeId,
            Pace = pace,
            Hidden = hidden,
            Priority = priority,
            Check = (player, _) => check?.Invoke(player) ?? InteractionCheck.Live,
            Run = (_, target) => Ran.Add(target == null ? name : name + ">" + target.Name),
        };
        Registry.Register(interaction);
        return interaction;
    }

    public void Type(string input)
    {
        foreach (var context in Router.ParseInput(Player.Id, input))
        {
            Router.Route(context);
        }
    }

    public void WalkTo(Room room)
    {
        room.AddEntity(Player);
    }
}
