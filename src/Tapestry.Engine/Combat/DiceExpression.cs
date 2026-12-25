namespace Tapestry.Engine.Combat;

/// <summary>
/// Dice notation taken apart: <c>2d4+1</c> is two four-sided dice and one more. The
/// range and average are of the roll alone, before anything an attacker adds.
/// </summary>
public readonly record struct DiceExpression(int Count, int Sides, int Modifier)
{
    public int Minimum => Count + Modifier;

    // A die with no sides still rolls a one in DiceRoller.Roll, so it counts as one here.
    public int Maximum => Count * Math.Max(Sides, 1) + Modifier;

    public double Average => (Minimum + Maximum) / 2.0;
}
