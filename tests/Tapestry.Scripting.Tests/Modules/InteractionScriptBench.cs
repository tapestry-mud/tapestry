using Microsoft.Extensions.DependencyInjection;
using Tapestry.Engine;
using Tapestry.Engine.Interactions;
using Tapestry.Engine.Registration;
using Tapestry.Shared;

namespace Tapestry.Scripting.Tests.Modules;

/// <summary>The real engine and script runtime, one room, one player on a fake wire.</summary>
internal sealed class InteractionScriptBench
{
    public ServiceProvider Provider { get; }
    public JintRuntime Runtime { get; }
    public World World { get; }
    public EventBus Bus { get; }
    public CommandRouter Router { get; }
    public RegistrationPolicy Policy { get; }
    public Room Graves { get; } = new("village:graves", "The Graves", "Quiet.");
    public Room Orchard { get; } = new("village:orchard", "The Orchard", "Green.");
    public Entity Player { get; } = new(EntityTypes.Player, "Alice");
    public FakeConnection Wire { get; } = new();
    public List<GameEvent> Succeeded { get; } = new();

    public InteractionScriptBench()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTapestryEngine();
        services.AddTapestryScripting();
        Provider = services.BuildServiceProvider();
        Runtime = Provider.GetRequiredService<JintRuntime>();
        Runtime.Initialize();
        World = Provider.GetRequiredService<World>();
        Bus = Provider.GetRequiredService<EventBus>();
        Router = Provider.GetRequiredService<CommandRouter>();
        Policy = Provider.GetRequiredService<RegistrationPolicy>();
        Provider.GetRequiredService<InteractionService>().Start();

        World.AddRoom(Graves);
        World.AddRoom(Orchard);
        World.TrackEntity(Player);
        Graves.AddEntity(Player);
        Provider.GetRequiredService<SessionManager>().Add(new PlayerSession(Wire, Player));
        Bus.Subscribe("command.succeeded", Succeeded.Add);
    }

    public string Heard => string.Concat(Wire.SentText);

    public Entity Put(Room room, string type, string templateId, string name, params string[] keywords)
    {
        var entity = new Entity(type, name);
        entity.SetProperty(CommonProperties.TemplateId, templateId);
        foreach (var keyword in keywords)
        {
            entity.AddKeyword(keyword);
        }
        World.TrackEntity(entity);
        room.AddEntity(entity);
        return entity;
    }

    /// <summary>Loads pack script, then seals, as a boot does.</summary>
    public void Load(string script, string pack = "village")
    {
        EsmTest.Load(Runtime, pack, script);
    }

    public void Seal()
    {
        Policy.Resolve();
    }

    public void Type(string input)
    {
        foreach (var context in Router.ParseInput(Player.Id, input))
        {
            Router.Route(context);
        }
    }

    /// <summary>What the script pushed onto globalThis.ran, joined with commas.</summary>
    public string Ran => EsmTest.Eval(Runtime, "(globalThis.ran || []).join(',')")?.ToString() ?? "";
}
