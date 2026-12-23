using Tapestry.Engine;
using Tapestry.Engine.Quests;
using Tapestry.Engine.Rules;

namespace Tapestry.Engine.Tests.Rules;

/// <summary>Stand-ins for the engine services the built-in checks and effects call.</summary>
internal sealed class RuleFakes
{
    public FakeProgression Progression { get; } = new();
    public FakeCurrency Currency { get; } = new();
    public FakeProficiency Proficiency { get; } = new();
    public FakeItems Items { get; } = new();
    public FakeClasses Classes { get; } = new();
    public FakeMessenger Messenger { get; } = new();
    public RuleConfig Config { get; } = new();

    public RuleServices Services => new()
    {
        Progression = Progression,
        Currency = Currency,
        Proficiency = Proficiency,
        Items = Items,
        Classes = Classes,
        Messenger = Messenger,
        Config = Config,
    };

    /// <summary>A registry holding the built-in vocabulary, wired to these fakes.</summary>
    public RuleEngine BuildEngine()
    {
        var registry = new RuleRegistry();
        BuiltinRules.Register(registry, Services);
        return new RuleEngine(registry);
    }

    internal sealed class FakeProgression : IQuestProgressionService
    {
        public List<(Guid EntityId, int Amount, string Track, string Source)> Grants { get; } = new();

        public void GrantExperience(Guid entityId, int amount, string trackName, string source)
        {
            Grants.Add((entityId, amount, trackName, source));
        }
    }

    internal sealed class FakeCurrency : IQuestCurrencyService
    {
        public List<(Guid EntityId, int Delta, string Reason)> Adds { get; } = new();

        public int AddGold(Entity entity, int delta, string reason)
        {
            Adds.Add((entity.Id, delta, reason));
            return delta;
        }
    }

    internal sealed class FakeProficiency : IQuestProficiencyService
    {
        public Dictionary<(Guid, string), int> Known { get; } = new();
        public Dictionary<(Guid, string), int> Caps { get; } = new();

        public void Learn(Guid entityId, string abilityId, int initialProficiency = 1)
        {
            Known[(entityId, abilityId)] = initialProficiency;
        }

        public int? GetProficiency(Guid entityId, string abilityId)
        {
            return Known.TryGetValue((entityId, abilityId), out var value) ? value : null;
        }

        public void SetProficiency(Guid entityId, string abilityId, int value)
        {
            Known[(entityId, abilityId)] = value;
        }

        public void SetCap(Guid entityId, string abilityId, int capValue)
        {
            Caps[(entityId, abilityId)] = capValue;
        }
    }

    internal sealed class FakeItems : IItemGranter
    {
        public HashSet<string> Templates { get; } = new();
        public HashSet<string> TooHeavy { get; } = new();
        public List<(Guid HolderId, string TemplateId, GrantOutcome Outcome)> Grants { get; } = new();

        public bool Exists(string templateId) => Templates.Contains(templateId);

        /// <summary>How many more items the holder can take. Null means no limit.</summary>
        public int? Room { get; set; }

        public bool WouldFit(Entity holder, string templateId) => WouldFitAll(holder, [templateId]);

        public bool WouldFitAll(Entity holder, IReadOnlyList<string> templateIds) =>
            !templateIds.Any(TooHeavy.Contains) && (Room == null || templateIds.Count <= Room);

        public GrantOutcome Grant(Entity holder, string templateId, bool floorIfFull, out string itemName)
        {
            itemName = "a " + templateId;
            var outcome = !TooHeavy.Contains(templateId)
                ? GrantOutcome.Carried
                : floorIfFull ? GrantOutcome.Floor : GrantOutcome.Failed;
            Grants.Add((holder.Id, templateId, outcome));
            if (outcome == GrantOutcome.Carried)
            {
                var item = new Entity("item", itemName);
                item.SetProperty(CommonProperties.TemplateId, templateId);
                holder.AddToContents(item);
            }
            return outcome;
        }
    }

    internal sealed class FakeClasses : IClassAssigner
    {
        public HashSet<string> Known { get; } = new() { "villager", "fighter", "hunter", "scholar" };

        public bool Exists(string classId) => Known.Contains(classId);

        public bool SetClass(Entity player, string classId)
        {
            if (!Known.Contains(classId))
            {
                return false;
            }
            player.SetProperty(CommonProperties.Class, classId);
            return true;
        }
    }

    internal sealed class FakeMessenger : IRuleMessenger
    {
        public List<(Guid EntityId, string Text)> Sent { get; } = new();

        public void Tell(Guid entityId, string text)
        {
            Sent.Add((entityId, text));
        }

        public string AllText => string.Concat(Sent.Select(s => s.Text));
    }
}
