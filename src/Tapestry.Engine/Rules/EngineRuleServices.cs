namespace Tapestry.Engine.Rules;

/// <summary>Sends rule text straight to a connected player's session.</summary>
public sealed class SessionRuleMessenger : IRuleMessenger
{
    private readonly SessionManager _sessions;

    public SessionRuleMessenger(SessionManager sessions)
    {
        _sessions = sessions;
    }

    public void Tell(Guid entityId, string text)
    {
        _sessions.SendToPlayer(entityId, text);
    }
}

/// <summary>
/// Stand-in used when the scripting layer is not loaded: sets the class and nothing else.
/// The real assigner also announces the class and teaches its path abilities.
/// </summary>
internal sealed class PropertyClassAssigner : IClassAssigner
{
    public bool Exists(string classId) => true;

    public bool SetClass(Entity player, string classId)
    {
        player.SetProperty(CommonProperties.Class, classId);
        return true;
    }
}
