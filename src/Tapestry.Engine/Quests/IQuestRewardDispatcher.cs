namespace Tapestry.Engine.Quests;

public interface IQuestRewardDispatcher
{
    /// <param name="packNamespace">Pack that authored the quest, for bare ids in its rewards.</param>
    void Dispatch(Entity player, QuestReward? rewards, string? packNamespace = null);
}
