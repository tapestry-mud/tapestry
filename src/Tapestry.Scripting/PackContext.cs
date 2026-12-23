namespace Tapestry.Scripting;

public class PackContext
{
    public string CurrentPackDir { get; set; } = "";
    public string CurrentPackNamespace { get; set; } = "";

    /// <summary>Namespaces of the loaded packs that asked for lenient validation.</summary>
    public HashSet<string> LenientPacks { get; } = new(StringComparer.Ordinal);
}
