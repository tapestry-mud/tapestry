using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Quests;

/// <summary>
/// Pays out a quest's rewards. A completion is never refused, so anything that
/// will not fit in the player's hands lands at their feet.
/// </summary>
public class QuestRewardDispatcher : IQuestRewardDispatcher
{
    private readonly RuleEngine _rules;

    public QuestRewardDispatcher(RuleEngine rules)
    {
        _rules = rules;
    }

    public void Dispatch(Entity player, QuestReward? rewards, string? packNamespace = null)
    {
        if (rewards == null)
        {
            return;
        }
        _rules.Run(new RuleContext(player, packNamespace), rewards.ToEffects(), EffectMode.Overflow);
    }
}
