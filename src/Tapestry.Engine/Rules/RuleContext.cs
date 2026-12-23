namespace Tapestry.Engine.Rules;

/// <summary>
/// Who a check or effect is about, and which pack's file it was written in.
/// </summary>
public sealed class RuleContext
{
    public RuleContext(Entity player, string? packNamespace = null)
    {
        Player = player;
        PackNamespace = packNamespace;
    }

    public Entity Player { get; }

    /// <summary>Namespace of the pack that authored the block, for pack-relative ids.</summary>
    public string? PackNamespace { get; }

    /// <summary>
    /// Turns a bare id written in a pack's own file ("hoop") into the full id
    /// ("my-pack:hoop"). Ids that already carry a prefix pass through.
    /// </summary>
    public string Ref(string id)
    {
        return RuleIds.Qualify(id, PackNamespace);
    }
}

public static class RuleIds
{
    public static string Qualify(string id, string? packNamespace)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(packNamespace) || id.Contains(':'))
        {
            return id;
        }
        return packNamespace + ":" + id;
    }
}
