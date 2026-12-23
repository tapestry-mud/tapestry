using Tapestry.Engine;
using Tapestry.Engine.Abilities;
using Tapestry.Engine.Classes;
using Tapestry.Engine.Progression;
using Tapestry.Engine.Rules;
using Tapestry.Scripting.Modules;

namespace Tapestry.Scripting.Services;

/// <summary>
/// The one way a class is assigned, whether a script calls classes.setClass or a quest
/// grants it: set the class, tell the client, and teach the class path up to the player's level.
/// </summary>
public sealed class ClassAssigner : IClassAssigner
{
    private readonly ClassRegistry _classes;
    private readonly ProficiencyManager _proficiency;
    private readonly IGmcpModuleAdapter _gmcp;

    public ClassAssigner(ClassRegistry classes, ProficiencyManager proficiency, IGmcpModuleAdapter gmcp)
    {
        _classes = classes;
        _proficiency = proficiency;
        _gmcp = gmcp;
    }

    public bool Exists(string classId) => _classes.Has(classId);

    public bool SetClass(Entity player, string classId)
    {
        var def = _classes.Get(classId);
        if (def == null)
        {
            return false;
        }

        player.SetProperty(CommonProperties.Class, classId);

        _gmcp.Send(player.Id, "Response.Char.Class", new
        {
            class_id = classId,
            class_name = def.Name,
            track = def.Track
        });

        var levelMap = player.GetProperty<Dictionary<string, int>>(ProgressionProperties.Level);
        var level = levelMap != null && levelMap.TryGetValue(def.Track, out var lvl) ? lvl : 0;
        if (level < 1)
        {
            level = 1;
        }

        foreach (var entry in def.Path)
        {
            // Never knock down a skill the player already practiced.
            if (entry.Level <= level && _proficiency.GetProficiency(player.Id, entry.AbilityId) == null)
            {
                _proficiency.Learn(player.Id, entry.AbilityId, 1);
            }
        }
        return true;
    }
}
