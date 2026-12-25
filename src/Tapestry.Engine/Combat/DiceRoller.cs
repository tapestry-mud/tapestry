// src/Tapestry.Engine/Combat/DiceRoller.cs
using System.Text.RegularExpressions;

namespace Tapestry.Engine.Combat;

public static partial class DiceRoller
{
    private static readonly Random DefaultRandom = new();

    [GeneratedRegex(@"^(\d+)d(\d+)([+-]\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DicePattern();

    /// <summary>
    /// Reads dice notation the way <see cref="Roll"/> does, without rolling. False for
    /// anything Roll would score as zero, so a display can never promise what combat
    /// will not deliver.
    /// </summary>
    public static bool TryParse(string? notation, out DiceExpression dice)
    {
        dice = default;
        if (notation == null)
        {
            return false;
        }

        var match = DicePattern().Match(notation.Trim());
        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, out var count)
            || !int.TryParse(match.Groups[2].Value, out var sides))
        {
            return false;
        }

        var modifier = 0;
        if (match.Groups[3].Success && !int.TryParse(match.Groups[3].Value, out modifier))
        {
            return false;
        }

        dice = new DiceExpression(count, sides, modifier);
        return true;
    }

    public static int Roll(string notation, Random? random = null)
    {
        var rng = random ?? DefaultRandom;
        if (!TryParse(notation, out var dice))
        {
            return 0;
        }

        var total = 0;
        for (var i = 0; i < dice.Count; i++)
        {
            total += rng.Next(1, dice.Sides + 1);
        }

        return total + dice.Modifier;
    }

    public static int RollD20(Random? random = null)
    {
        var rng = random ?? DefaultRandom;
        return rng.Next(1, 21);
    }
}
