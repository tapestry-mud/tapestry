using Tapestry.Contracts;
using Tapestry.Engine.Interactions;

namespace Tapestry.Server.Modules;

/// <summary>Starts the interaction layer listening for commands that report success.</summary>
public class InteractionStartupModule : IGameModule
{
    private readonly InteractionService _interactions;

    public string Name => "InteractionStartup";

    public InteractionStartupModule(InteractionService interactions)
    {
        _interactions = interactions;
    }

    public void Configure()
    {
        _interactions.Start();
    }
}
